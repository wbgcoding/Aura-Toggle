using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>Sending a change to the controllers one after the other, and what the window shows meanwhile.</summary>
internal sealed partial class ToggleForm
{
    /// <summary>
    /// Runs a preview on the controller, latest wins. A switch takes a few hundred ms, and the
    /// editor can easily produce another one in that time: dropping those (which is what
    /// <see cref="Run"/> does while busy) would leave the board showing an edit or two ago, so
    /// the newest one is held instead and run as soon as the previous finishes.
    /// </summary>
    /// <remarks>
    /// Waits out <see cref="_busy"/> before touching the controller, and holds it itself while
    /// the preview runs. Without that, a preview and a switch from <see cref="Run"/> could open
    /// two concurrent <see cref="AuraDevice.DiscoverAll"/> sweeps: each one's handshake times
    /// out waiting for the other's reply, which is the same failure <see cref="OnShown"/>
    /// already locks the first discovery against.
    /// </remarks>
    private async void QueuePreview(Action preview)
    {
        _pendingPreview = preview;

        if (_previewRunning)
        {
            return;
        }

        _previewRunning = true;
        try
        {
            while (_pendingPreview is Action next && !IsDisposed)
            {
                _pendingPreview = null;

                while (_busy && !IsDisposed)
                {
                    await Task.Delay(50);
                }

                if (IsDisposed)
                {
                    break;
                }

                SetBusy(true, quiet: true);
                try
                {
                    _previewTask = Task.Run(next);
                    await _previewTask;
                }
                catch (Exception ex)
                {
                    // The preview is a convenience, not the change itself: a controller that
                    // went away mid-edit is reported when Save actually tries to apply it.
                    // Anything else is a bug, and this runs as async void: uncaught, it would
                    // leave the loop with _previewRunning stuck and take the process with it
                    // instead of reaching the same dialog a failed switch gets.
                    if (ex is AuraNotFoundException or IOException)
                    {
                        AuraLog.Error("Preview", ex);
                    }
                    else if (!IsDisposed && Visible)
                    {
                        ShowError(ex, "Preview");
                    }
                    else
                    {
                        AuraLog.Error("Preview", ex);
                    }
                }
                finally
                {
                    if (!IsDisposed)
                    {
                        SetBusy(false);
                    }
                }
            }
        }
        finally
        {
            _previewRunning = false;
        }
    }

    /// <summary>The queued requests waiting in <see cref="Run"/>, oldest first.</summary>
    private readonly Queue<object> _waitingRuns = new();

    /// <summary>
    /// Runs one switching action on a worker thread. Talking to the controller takes a moment,
    /// and doing it here instead of on the UI thread keeps the window painting and responsive.
    /// </summary>
    /// <param name="queue">
    /// Waits the running action out instead of dropping this one. Only for callers where losing
    /// the call would leave something half done: saving a preset has already written it to disk,
    /// so the apply that follows has to happen even when the editor's own live preview still
    /// holds the controller, and the editor is a window of its own, so <see cref="SetBusy"/>
    /// never disabled its Save button in the first place.
    /// </param>
    /// <param name="quiet">Holds the controller without the busy grey-out, see <see cref="SetBusy"/>:
    /// for a request whose result is already on show.</param>
    private async Task Run(Func<AuraState> action, bool queue = false, bool quiet = false)
    {
        // Between two queued requests the controller is free for a moment, but not for a newer one.
        if (_busy || _waitingRuns.Count > 0)
        {
            // A quiet hold shows nothing, so a click that lands during it has nothing telling
            // the user it was refused. It is parked instead and runs once the hold ends; only
            // the latest one is kept, so a few quick clicks end on the last of them rather than
            // on whichever happened to get its turn first.
            if (!queue && (_busyQuiet || !_busy))
            {
                _afterQuiet = (action, quiet);
                _clickAfterQuiet = false;
                _parkedAfterEffect = _pendingEffect != null;
                return;
            }

            if (!queue)
            {
                // Dropped, but the control that asked for it (a slider, a picked chip) is already
                // showing the value that was refused: painted again from the real state.
                Render();
                return;
            }

            // In the order they came: two colours picked in a row must not end on the first one.
            var turn = new object();
            _waitingRuns.Enqueue(turn);
            while ((_busy || _waitingRuns.Peek() != turn) && !IsDisposed)
            {
                await Task.Delay(50);
            }

            _waitingRuns.TryDequeue(out _);

            if (IsDisposed)
            {
                return;
            }
        }

        SetBusy(true, quiet);
        try
        {
            // Kept, so closing the window mid-switch can wait it out rather than leave the
            // controller half written and state.json describing the other half.
#if REVIEW
            action = ReviewSwitch ?? action;
#endif
            _runTask = Task.Run(action);
            _state = await _runTask;
        }
        catch (Exception ex)
        {
            // AuraNotFoundException/IOException are expected hardware/IO conditions; anything
            // else is a bug, but this task is started fire-and-forget (WndProc, the hotkey, the
            // toggle click): left uncaught, it would simply vanish instead of reaching
            // Application.ThreadException. Both get the same treatment either way.
            if (IsDisposed)
            {
                // Nothing left to show or update: the window is already gone.
            }
            else if (Visible)
            {
                ShowError(ex, "Switch");
            }
            else
            {
                AuraLog.Error("Switch", ex);
                // Same rule as the dialog: only the curated messages are fit to show, the rest is a bug.
                string balloon = ex is AuraNotFoundException or IOException ? ex.Message : Strings.ErrorUnexpected;
                _tray.ShowBalloonTip(4000, Strings.WindowTitle, balloon, ToolTipIcon.Warning);
            }
        }
        finally
        {
            _switchingTo = null;
            if (!IsDisposed)
            {
                // With a newer request waiting, its result is what the controls already show;
                // painting this one in between would jump them back for a moment.
                bool newer = _afterQuiet != null || _waitingRuns.Count > 0;
                if (!newer && _pendingEffect == null)
                {
                    _shownEffect = null;
                }

#if REVIEW
                long settling = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                SetBusy(false);
                if (!newer)
                {
                    Render();
                }
#if REVIEW
                ReviewRenderMs?.Invoke(System.Diagnostics.Stopwatch.GetElapsedTime(settling).TotalMilliseconds);
#endif
            }
        }
    }

    /// <summary>
    /// A typical brightness commit holds <see cref="_busy"/> for under 200 ms; greying out for that
    /// long reads as a flash, not feedback, so the
    /// visible part of being busy waits <see cref="BusyFlashDelayMs"/> before it shows at all, and
    /// never shows for anything that finishes inside that delay.
    /// </summary>
    private const int BusyFlashDelayMs = 180;

    /// <param name="quiet">
    /// Holds the controller without any visible busy state, and with every control left live:
    /// a request made meanwhile is parked by <see cref="Run"/> rather than refused. For the preset
    /// editor's live preview and the rename highlight: the preview runs once per change made in the
    /// editor, often longer than the delay above on a board with several channels, so every edit
    /// dimmed the big button and greyed the window out and back in.
    /// </param>
    private void SetBusy(bool busy, bool quiet = false)
    {
        // Dropping a request that arrives while one is already in flight must not wait for the
        // delay below: only the *visible* grey-out does.
        bool endsQuietHold = !busy && _busyQuiet;
        _busy = busy;
        _busyQuiet = busy && quiet;

        if (endsQuietHold)
        {
            ReleaseParked();
        }

        if (busy && quiet)
        {
            _busyTimer.Stop();
            return;
        }

        if (busy)
        {
            _busyTimer.Stop();
            _busyTimer.Start();
            return;
        }

        _busyTimer.Stop();
        ApplyBusyVisuals(busy: false);

        if (_pendingEffect != null && !IsDisposed)
        {
            BeginInvoke(ApplyPendingEffect);
        }
    }

    /// <summary>
    /// Runs whatever was parked during a quiet hold: posted, so the caller finishes first. A preview
    /// that takes the controller again before it gets there parks it once more. Requests made before
    /// it go first; the last of them comes through here again.
    /// </summary>
    private void ReleaseParked()
    {
        if (IsDisposed || _waitingRuns.Count > 0 || (_parkedAfterEffect && _pendingEffect != null))
        {
            return;
        }

        if (_afterQuiet is { } parked)
        {
            _afterQuiet = null;

            // As quiet as it was asked for: a run that greys the controls out would take the
            // slider away from a user already dragging it again.
            BeginInvoke(() => _ = Run(parked.Action, quiet: parked.Quiet));
        }
        else if (_clickAfterQuiet)
        {
            _clickAfterQuiet = false;
            BeginInvoke(() => OnToggleClick(this, EventArgs.Empty));
        }
    }

    /// <summary>
    /// Fires <see cref="BusyFlashDelayMs"/> after a busy operation starts. A <see cref="SetBusy"/>
    /// call with <c>false</c> stops this timer before it ever ticks for anything that finished
    /// inside the delay, so nothing here runs for those: <see cref="_busy"/> is the source of
    /// truth this checks, not the timer having been started.
    /// </summary>
    private void OnBusyTimerTick(object? sender, EventArgs e)
    {
        _busyTimer.Stop();

        if (_busy)
        {
            ApplyBusyVisuals(busy: true);
        }
    }

    /// <summary>
    /// Nothing that talks to the controller comes back on while there is no controller to talk
    /// to. Releasing it must not re-enable all of it unconditionally: a global hotkey press on a
    /// machine with no board would leave the effect list, chips and slider live behind a
    /// greyed-out button, each click raising another error.
    /// </summary>
    private void ApplyBusyVisuals(bool busy)
    {
        bool ready = !busy && _devices.Count > 0;

        _toggle.Busy = busy;
        _toggle.Enabled = ready;
        _effects.Enabled = ready;
        _channel.Enabled = ready;
        _colours.Enabled = ready;
        _brightness.Enabled = ready;
        _retry.Enabled = !busy && !_retrying;

        // Requests that arrive while a switch is in flight are dropped, so the tray entry says
        // so instead of looking like it did nothing.
        _trayLighting.Enabled = ready;
        _trayEffects.Enabled = ready;
        UseWaitCursor = busy;
    }
}
