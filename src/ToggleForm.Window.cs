using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>Size, scale, place, theme and closing of the window.</summary>
internal sealed partial class ToggleForm
{
    /// <summary>
    /// Dragged onto a display with a different scale. WinForms rescales the controls' own bounds,
    /// but not the widths this window measured for the display it was on before, and not the
    /// metrics inside a custom paint, which read the current dpi and so only need a repaint. The
    /// popups are windows of their own and get told separately.
    /// </summary>
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        // Measured for the display it came from.
        EndRowMovement();

        base.OnDpiChanged(e);
        QueueSettle();
    }

    /// <summary>
    /// Re-measures once the current round of messages is through. Queued rather than run on the
    /// spot: WinForms is still working through its own rescale while it raises these, and
    /// measuring against controls it has not finished with gives the old display's sizes back.
    /// </summary>
    private void QueueSettle()
    {
        // One dpi change raises this from the window and from each list; a settle still waiting
        // covers them all.
        if (!IsHandleCreated || IsDisposed || _settleQueued)
        {
            return;
        }

        _settleQueued = true;
        BeginInvoke(() =>
        {
            _settleQueued = false;
            SettleAfterDpiChange(1);
        });
    }

    private bool _settleQueued;

    /// <summary>
    /// Re-applies every dpi-dependent measurement, then checks whether anything is short of
    /// room, the effect list's own text included, instead of trusting that one pass was enough. Runs while the window is still being dragged, on
    /// purpose (see <see cref="_userMoving"/>) so the layout catches up to the new monitor
    /// immediately instead of only once the mouse button comes back up.
    /// </summary>
    private void SettleAfterDpiChange(int attempt)
    {
        if (IsDisposed)
        {
            return;
        }

        ApplyScaledMetrics();

        if (_devices.Count > 0)
        {
            SetUpChannelSelector(); // already ends with FitEffectList()
        }
        else
        {
            FitEffectList();
        }

        Render();

        // "Nothing overflows" is only worth believing once the controls agree with the window
        // about which display they are on. Until they do, every width here (the room measured
        // and the room needed alike) comes from the same stale dpi, so they always match and the
        // check always passes, which is exactly how the layout could be left wrong.
        bool settled = _effects.DeviceDpi == DeviceDpi && _channel.DeviceDpi == DeviceDpi;
        bool clipped = RightOverflow().Any(measured => measured.Overflow > 0);

        if ((settled && !clipped) || attempt >= MaxDpiSettleAttempts)
        {
            BuildPopupsAhead();
            return;
        }

        var retry = new System.Windows.Forms.Timer { Interval = 200 };
        retry.Tick += (_, _) =>
        {
            retry.Stop();
            retry.Dispose();
            SettleAfterDpiChange(attempt + 1);
        };
        retry.Start();
    }

    /// <summary>The client width at the 96 dpi baseline, last measured while the window was Normal.</summary>
    private int _lastWidth96;

    private void OnResize(object? sender, EventArgs e)
    {
        if (WindowState == FormWindowState.Normal && ClientSize.Width > 0)
        {
            _lastWidth96 = ClientSize.Width * 96 / DeviceDpi;
        }

        if (WindowState == FormWindowState.Minimized)
        {
            EndRowMovement();
            HideToTray();
        }
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing && _settings.MinimiseOnClose)
        {
            e.Cancel = true;
            EndRowMovement();
            HideToTray();
            ClosePopups();
            return;
        }

        SaveWindowPosition();

        // What follows can take a while. When Windows is shutting down the window may yet stay.
        if (e.CloseReason == CloseReason.UserClosing)
        {
            foreach (PopupForm popup in OwnedForms.OfType<PopupForm>())
            {
                popup.HideAtOnce();
            }
        }

        if (_identifyCts != null)
        {
            // Program.Identify's restore pass (putting every channel of that controller back to
            // its own record) runs on a thread-pool thread that would otherwise die with the
            // process before it finishes, leaving the identified channel stuck lit.
            CancelIdentify();
            Settle(_identifyTask);
        }

        // A preview that nothing has written down is still on the board: either from a preset
        // editor that is still open (its own PreviewEnded fires only once this window is already
        // tearing down, and the restore behind it is an async continuation that never gets to run)
        // or from one closed a moment ago, whose restore is that very continuation. Either way the
        // board ends up on a look no file describes, and the next start shows a window that
        // disagrees with it. Handled here, on the same margin as the identify pass.
        bool previewOpen = _builtEditor is { IsOpen: true };

        if (previewOpen || _previewRunning || _pendingPreview != null)
        {
            _pendingPreview = null;

            // Whatever is on the controller right now first, then the switch behind it: two
            // overlapping DiscoverAll sweeps time each other out.
            Settle(_previewTask);
            Settle(_runTask);
            Settle(Task.Run(Program.RestoreFromRecords));
        }
        else
        {
            // A switch may still be on its way to the controller; letting it finish is what keeps
            // state.json and the board describing the same thing.
            Settle(_runTask);
        }
    }

    /// <summary>Closes what is open over the window, which goes to the notification area without it.</summary>
    private void ClosePopups()
    {
        foreach (PopupForm popup in OwnedForms.OfType<PopupForm>().Where(form => form.IsOpen))
        {
            popup.Close();
        }
    }

    /// <summary>Only once it is certain: a shutdown another program calls off leaves the window, and
    /// with it the icon and the hotkey, as they were.</summary>
    private void OnFormClosed(object? sender, FormClosedEventArgs e)
    {
        HotKey.Unregister(Handle);
        _tray.Visible = false;
        _tray.ContextMenuStrip?.Dispose();
        _tray.Dispose();
        _trayClickTimer.Dispose();
        _busyTimer.Stop();
        _busyTimer.Dispose();
        _dimTimer.Dispose();
        _revealTimer?.Stop();
        _revealTimer?.Dispose();
        _occlusion?.Dispose();
        StopDiscoveryRetry();
        StopReassert();
        StopBuildingAhead();
        Icon?.Dispose();
        _iconOff?.Dispose();
        _iconOnTray?.Dispose();
    }

    /// <summary>
    /// Gives one last hardware task the moment it needs to finish while the window closes. A full
    /// restore on a board with many channels costs two passes of two 8 ms-gapped writes each, and
    /// a single write can itself block for up to <c>Hid.WriteTimeoutMs</c> (3000 ms) on a stuck
    /// controller, so the wait has to outlast that one write, not just the usual run.
    /// </summary>
    private static void Settle(Task? task)
    {
        try
        {
            task?.Wait(3500);
        }
        catch (AggregateException)
        {
            // A cancelled or failed run has nothing left worth doing here; the window is going.
        }
    }

    /// <summary>
    /// Review build only, and only with <c>AURA_TRACE</c> naming a file: every message that can
    /// make the window repaint or move, plus each Render and resize, one timestamped line apiece:
    /// how a flash that happens "sometimes, when another window opens" is caught on the VM.
    /// </summary>
    [System.Diagnostics.Conditional("REVIEW")]
    private static void Trace(string line)
    {
        if (Environment.GetEnvironmentVariable("AURA_TRACE") is { Length: > 0 } file)
        {
            try
            {
                File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
            catch (Exception ex) when (AuraFiles.IsExpected(ex))
            {
                // A trace line that cannot be written is not worth disturbing the window for.
            }
        }
    }

    protected override void WndProc(ref Message m)
    {
#if REVIEW
        if (m.Msg is 0x0005 or 0x0006 or 0x000F or 0x0014 or 0x0015 or 0x001A or 0x001C or 0x0046
            or 0x0047 or 0x007E or 0x0086 or 0x02E0 or 0x031A or 0x0018 or 0x0021)
        {
            Trace($"msg 0x{m.Msg:X4} w={m.WParam} l={m.LParam} bounds={Bounds} visible={Visible} opacity={Opacity}");
            if (m.Msg is 0x0046 or 0x0047)
            {
                Trace($"  flags=0x{Marshal.ReadInt32(m.LParam, WindowPosFlagsOffset):X4} " +
                      $"foreign={(InSendMessageEx(IntPtr.Zero) & IsmexSend) != 0}");
            }
        }
#endif

        if (m.Msg == WindowPosChanging)
        {
            DropForeignFrameRefresh(m.LParam);
        }

        // A second start of the tool posts this, instead of opening another window.
        if (m.Msg == Program.ShowWindowMessage && !IsDisposed)
        {
            RestoreFromTray();
        }

        // Windows announces a light or dark switch by broadcasting this to every window. The work
        // is deferred to the message loop rather than done here, so it happens after WinForms has
        // finished reacting to the same broadcast.
        if (m.Msg == SettingChange && !IsDisposed &&
            Marshal.PtrToStringUni(m.LParam) == "ImmersiveColorSet")
        {
            BeginInvoke(FollowSystemTheme);

            // Plenty of programs send the same broadcast as they open or close, with the theme
            // untouched. Such an empty one goes no further, and the frame refresh Windows sends
            // after it is dropped: see DropForeignFrameRefresh. FollowSystemTheme above still
            // looks again once the message loop is back, in case the setting lands late.
            Theme.Forget();
            if (Theme.Palette.SequenceEqual(_palette))
            {
                Trace("theme broadcast ignored, theme unchanged");
                _themeEchoUntil = Environment.TickCount64 + ThemeEchoMs;
                return;
            }
        }

        // A contrast theme switched on, off or for another one changes the system colours.
        if (m.Msg == SystemColourChange && !IsDisposed)
        {
            BeginInvoke(FollowSystemTheme);
        }

        // Always the whole board, regardless of what is selected in the window: the hotkey is a
        // blunt "make it dark" switch, not a stand-in for the channel selector.
        if (HotKey.IsHotKeyMessage(m.Msg, m.WParam) && !IsDisposed)
        {
            _ = Run(() => Program.Switch(!BoardIsOn()), quiet: true);
        }

        // The window is being dragged or resized by hand. Repositioning it while it is still
        // following the mouse would only fight the user, so KeepOnScreen holds off on that until
        // the drag ends, but a WM_DPICHANGED that arrives mid-drag already names the new
        // monitor and scale, so SettleAfterDpiChange does not wait for it; only the position is
        // held back. WM_EXITSIZEMOVE still queues one more settle, for whatever a child control's
        // own dpi query answered too late to catch while dragging (see SettleAfterDpiChange).
        if (m.Msg == EnterSizeMove)
        {
            _userMoving = true;
        }
        else if (m.Msg == ExitSizeMove)
        {
            _userMoving = false;
            QueueSettle();
        }

        base.WndProc(ref m);
    }

    /// <summary>
    /// Re-colours the window, its panels and the notification area menu after Windows switched
    /// theme, instead of leaving it half dark until the next start.
    /// </summary>
    private void FollowSystemTheme()
    {
        Theme.Forget();
        Color[] before = _palette;
        if (before.SequenceEqual(Theme.Palette))
        {
            // Something else about the colour scheme changed: the accent colour, say.
            return;
        }

        _palette = Theme.Palette;
        Theme.Retint(this, before);

        // An error shown without an owner is not among this window's owned forms.
        foreach (ErrorDialog dialog in Application.OpenForms.OfType<ErrorDialog>().Where(d => d.Owner == null).ToList())
        {
            Theme.Retint(dialog, before);
            if (dialog.IsHandleCreated)
            {
                Theme.TintTitleBar(dialog.Handle);
            }
        }

        // Asked for from this thread, so DropForeignFrameRefresh lets it through: should the
        // broadcast have arrived before the setting changed, the refresh Windows sent with it was
        // dropped as an echo, and the frame would otherwise keep the old theme.
        _themeEchoUntil = 0;
        if (IsHandleCreated)
        {
            Theme.TintTitleBar(Handle);
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | (uint)SwpFrameChanged);
        }

        if (_tray.ContextMenuStrip is ContextMenuStrip menu)
        {
            // Not part of the window's own control tree, and it paints from a colour table that is
            // read per item, so it only needs its own two colours moved over.
            menu.BackColor = Theme.Surface;
            menu.ForeColor = Theme.Text;
            _trayEffects.DropDown.BackColor = Theme.Surface;
            _trayEffects.DropDown.ForeColor = Theme.Text;
        }

        Render();
    }

    /// <summary>
    /// Called from every path that ends the window being visible (minimising, closing to tray,
    /// and the real close below) so the position sticks regardless of which one the user takes.
    /// <see cref="RestoreBounds"/> rather than <see cref="Control.Location"/> once minimised: the
    /// live location while minimised is an off-screen placeholder Windows uses for the animation,
    /// not where the window actually sat.
    /// </summary>
    private void SaveWindowPosition()
    {
        Point location = WindowState == FormWindowState.Normal ? Location : RestoreBounds.Location;

        // Normalised to the 96 dpi baseline everything else here is written in, or a window
        // remembered from a 150 % display would come back too wide on a 100 % one.
        // A minimised window reports a client width of 0, so the width is only measured while the
        // window is Normal and the last good one is saved otherwise.
        if (WindowState == FormWindowState.Normal && ClientSize.Width > 0)
        {
            _lastWidth96 = ClientSize.Width * 96 / DeviceDpi;
        }

        int? width96 = _lastWidth96 > 0 ? _lastWidth96 : null;

        // Reloaded and merged under the same lock every other settings writer uses, rather than
        // saving this object's own possibly-stale copy of Settings: an open settings popup saves
        // independently, and it landing between this method's read and write would otherwise be
        // overwritten right back out.
        using IDisposable guard = AuraFiles.Lock();
        AuraSettings stored = AuraSettings.Load();
        _settings = stored with { WindowX = location.X, WindowY = location.Y, WindowWidth = width96 ?? stored.WindowWidth };
        _settings.Save();
    }

    /// <summary>The newest preview waiting for the controller to be free, or null.</summary>
    private Action? _pendingPreview;

    private bool _previewRunning;

    /// <summary>The preview currently on its way to the controller, for a closing window to wait
    /// out before it hands the board back itself.</summary>
    private Task? _previewTask;

    /// <summary>
    /// Room for the chips and the brightness slider is only reserved for what is actually
    /// visible: the firmware colours some effects itself, so the chips never apply to those,
    /// and a single channel sharing a controller-wide firmware effect has no brightness of its
    /// own to show either. The height is measured rather than hardcoded: at a larger display
    /// scale, or in German, the rows grow and a fixed number would eat into the button until it
    /// collapsed.
    /// </summary>
    private void ResizeToContent(bool showColour, bool showBrightness)
    {
        // Kept in step with what the row actually needs now: see _topRowHeight's own comment for
        // why this can't just be a RowStyle.AutoSize on _layout instead.
        _topRowHeight.Height = _topRow.PreferredSize.Height;

        int wanted = Padding.Vertical
            + _topRow.PreferredSize.Height
            + _toggle.Margin.Vertical + this.Scaled(ToggleHeight);

        // Measured once: the property behind it walks every entry in the effect list.
        int width = WantedWidth;

        if (_noticeRow.Visible)
        {
            // The reason wraps to the room the window has; it never decides the width itself.
            _noticeText.MaximumSize = new Size(Math.Max(0, width - Padding.Horizontal), 0);
            wanted += _noticeRow.PreferredSize.Height + _noticeRow.Margin.Vertical;
        }

        var size = new Size(width, wanted);
        bool sameRoom = size == _sizeWithoutRows;
        bool changes = _colourSlot.Wanted != showColour || _brightnessSlot.Wanted != showBrightness;
        _sizeWithoutRows = size;
        _colourSlot.Wanted = showColour;
        _brightnessSlot.Wanted = showBrightness;

        if (changes || !sameRoom || !_rows.Moving)
        {
            _curtain.Aim(showColour, showBrightness, _colourSlot.FullHeight, _brightnessSlot.FullHeight);

            // The reason for a missing controller stands below the rows and would have to travel too.
            if (changes && Visible && Opacity > 0 && WindowState == FormWindowState.Normal && !_noticeRow.Visible && Motion.Allowed)
            {
                LayOutForMovement();
                _rows.Restart(Motion.Rows);
            }
            else
            {
                _rows.Set(1);
            }
        }

        Trace($"ResizeToContent {width}x{wanted} -> {ClientSize}");

        // The panels inside the window keep the width they had before a display-scale change:
        // WinForms rescales their bounds itself, and the client size set above does not re-run the
        // dock pass for them afterwards. The effect list is then a few pixels narrower than the
        // width this window was just sized for and ellipsises its own longest entry, cutting it off on
        // the right after a move to the other monitor with nothing actually sticking out of the
        // window, which is why overflow checks miss it. One layout pass here brings both up
        // to date.
        PerformLayout();
    }

    /// <summary>What the window needs with neither the chips nor the brightness row.</summary>
    private Size _sizeWithoutRows;

    private readonly Curtain _curtain = new();

    /// <summary>Whether the rows are laid out for a movement: both at full size, the window's edge
    /// free to pass over them.</summary>
    private bool _laidOutForMovement;

    /// <summary>The working area to stay in while the window grows, taken once: asking Windows for its
    /// displays at every step costs more than the step.</summary>
    private Rectangle? _roomForRows;

    private void LayOutForMovement()
    {
        if (!_laidOutForMovement)
        {
            _layout.SuspendLayout();
            _laidOutForMovement = true;
            _occlusion?.Hold(true);
        }

        _roomForRows = !_userMoving && OnlyScreen() is { } screen ? screen.WorkingArea : null;
        _layout.Dock = DockStyle.None;
        _layout.Bounds = new Rectangle(Padding.Left, Padding.Top, _sizeWithoutRows.Width - Padding.Horizontal,
            _sizeWithoutRows.Height - Padding.Vertical + _colourSlot.FullHeight + _brightnessSlot.FullHeight);
        _colourSlot.Take(room: true);
        _brightnessSlot.Take(room: true);
        _layout.ResumeLayout(true);
        _layout.SuspendLayout();
    }

    /// <summary>Takes the rows to where they are going at once, the window being about to disappear.</summary>
    private void EndRowMovement()
    {
        if (_rows.Moving)
        {
            _rows.Set(1);
        }
    }

    /// <summary>Takes the window's edge, and the brightness row where it travels, to where the
    /// movement has got to.</summary>
    private void FitRows()
    {
        _curtain.MoveTo(_rows.Value);
        if (!_rows.Moving)
        {
            SettleRows();
            return;
        }

        _brightnessSlot.Top = _colourSlot.Top + _curtain.Top;

        var frame = Size - ClientSize;
        var size = new Size(_sizeWithoutRows.Width + frame.Width, _sizeWithoutRows.Height + _curtain.Height + frame.Height);
        Point at = _roomForRows is { } room && !_userMoving ? Within(room, size) : Location;
        SetBounds(at.X, at.Y, size.Width, size.Height);

        // What came to light is painted with the edge rather than when the queue runs empty.
        const uint PaintWhatIsDue = 0x0080 | 0x0100; // RDW_ALLCHILDREN|UPDATENOW
        RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, PaintWhatIsDue);
    }

    /// <summary>
    /// Hands the rows back to the ordinary layout: each has its height or is gone, and nothing in the
    /// window moves by it.
    /// </summary>
    private void SettleRows()
    {
        if (!_laidOutForMovement)
        {
            _layout.SuspendLayout();
        }

        try
        {
            _colourSlot.Take(_colourSlot.Wanted);
            _brightnessSlot.Take(_brightnessSlot.Wanted);
            var wanted = new Size(_sizeWithoutRows.Width, _sizeWithoutRows.Height + _curtain.Height);
            if (ClientSize != wanted)
            {
                ClientSize = wanted;
                KeepOnScreen();
            }

            _layout.Dock = DockStyle.Fill;
        }
        finally
        {
            _layout.ResumeLayout(true);
        }

        if (_laidOutForMovement)
        {
            _laidOutForMovement = false;
            _occlusion?.Hold(false);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RedrawWindow(IntPtr window, IntPtr area, IntPtr region, uint flags);

    /// <summary>
    /// How far each visible top-row/colour-strip control's right edge sits past the content box,
    /// in pixels; zero or negative once it fits. Measured, never corrected: a window that grows
    /// itself out of a bad measurement keeps the extra width when the measurement was only wrong
    /// because a display-scale change was still in flight, which is how a trip to the second
    /// monitor and back left the window permanently wider. The check drives the settle in
    /// <see cref="SettleAfterDpiChange"/>, which re-measures instead, and the layout report the
    /// review build prints.
    /// </summary>
    private IEnumerable<(string Name, int Right, int Overflow)> RightOverflow()
    {
        foreach ((string name, Control control) in new (string, Control)[]
                 { ("effects", _effects), ("channel", _channel), ("gear", _gear), ("colours", _colours) })
        {
            if (!(ReferenceEquals(control, _channel) ? _channelShown : control.Visible))
            {
                continue;
            }

            Point atForm = control.Parent!.PointToClient(PointToScreen(Point.Empty));
            int right = control.Right - atForm.X;
            yield return (name, right, right - (ClientSize.Width - Padding.Right));
        }

        // The other way to be short of room: everything sits inside the window, but the effect
        // list was handed less room than its longest entry needs and cuts the text off itself.
        // Reported in the same pixels-too-few units so one check covers both, and only while the
        // window can still grow at all: at the maximum width a shortened entry is the intended
        // result (see WantedWidth), not a fault.
        int missing = _effects.PreferredWidthForItems(includeHints: false) - _effects.Width;
        if (_effects.Visible && missing > 0 && ClientSize.Width < this.Scaled(MaxWidth))
        {
            yield return ("effects room", _effects.Right, missing);
        }
    }

    /// <summary>
    /// Pulls the window back into the working area after it has grown. It is centred at its
    /// starting size, before the channel selector has widened it, so it grows to the right from
    /// a position chosen for a narrower window: on a small screen at a high display scale that
    /// pushed its right-hand edge, gear and all, off the side.
    /// </summary>
    /// <remarks>
    /// A window lying across two displays is left exactly where it is. Pulling it onto the display
    /// it happens to overlap most would put it fully on the other monitor, which changes the display
    /// scale, which re-measures and pulls it back: the window would ping-pong between the two for
    /// as long as it took to land, and every measurement in between would be taken mid-flight.
    /// </remarks>
    private void KeepOnScreen()
    {
        if (!IsHandleCreated || !Visible || WindowState != FormWindowState.Normal || _userMoving)
        {
            return;
        }

        if (OnlyScreen() is { } screen)
        {
            Location = Within(screen.WorkingArea, Size);
        }
    }

    /// <summary>The display the window is on, or null while it lies across two.</summary>
    private Screen? OnlyScreen()
    {
        List<Screen> touched = Screen.AllScreens.Where(display => display.Bounds.IntersectsWith(Bounds)).ToList();
        return touched.Count > 1 ? null : Screen.FromControl(this);
    }

    /// <summary>The place nearest to the window's own where it lies in the area whole.</summary>
    private Point Within(Rectangle area, Size size) => new(
        Math.Max(area.Left, Math.Min(Location.X, area.Right - size.Width)),
        Math.Max(area.Top, Math.Min(Location.Y, area.Bottom - size.Height)));

    /// <summary>
    /// Sizes every fixed distance for the display the window is on. Computed from the constants
    /// each time rather than by scaling whatever is there now, so calling it again after a
    /// display change lands on the same numbers instead of compounding them.
    /// </summary>
    private void ApplyScaledMetrics()
    {
        Padding = new Padding(this.Scaled(PadX), this.Scaled(PadTop), this.Scaled(PadX), this.Scaled(PadBottom));

        int gap = this.Scaled(RowGap);
        _effects.Margin = new Padding(0, 0, gap, 0);
        _channel.Margin = new Padding(0, 0, gap, 0);

        _gear.Size = new Size(this.Scaled(GearSize), this.Scaled(GearSize));
        _gear.Margin = new Padding(0, this.Scaled(GearDrop), 0, 0);

        _toggle.Margin = new Padding(0, this.Scaled(ToggleGap), 0, 0);
        _colours.Margin = new Padding(0, this.Scaled(ColourGap), 0, 0);
        _brightnessRow.Margin = new Padding(0, this.Scaled(BrightnessGap), 0, 0);
        _noticeRow.Margin = new Padding(0, this.Scaled(NoticeGap), 0, 0);
        _retry.Margin = new Padding(0, this.Scaled(RetryGap), 0, 0);

        int inset = this.Scaled(LabelInset);
        _brightnessLabel.Margin = new Padding(inset, 0, 0, inset);
        _brightnessValue.Margin = new Padding(0, 0, inset, inset);
    }

    /// <summary>
    /// Wide enough for the top row to show its longest entry. A fixed width fits English but not
    /// German: with the channel selector shown, the effect list had barely 196 px left and cut off
    /// both "Lauflicht mit Ausblenden" and any preset name past about twenty characters. Capped, because a preset may be named up to forty characters and
    /// a window that grows to match would be absurd: past the cap the list ellipsises again.
    /// </summary>
    private int WantedWidth
    {
        get
        {
            // A hint row is never shown closed (it cannot be picked), so it must not drive how
            // wide the window becomes; the popup that opens still measures it via FitEffectList.
            int row = _effects.PreferredWidthForItems(includeHints: false) + _effects.Margin.Horizontal
                + _gear.Width + _gear.Margin.Horizontal;

            if (_channelShown)
            {
                row += _channel.Width + _channel.Margin.Horizontal;
            }

            return Math.Clamp(row + Padding.Horizontal, this.Scaled(MinWidth), this.Scaled(MaxWidth));
        }
    }
}
