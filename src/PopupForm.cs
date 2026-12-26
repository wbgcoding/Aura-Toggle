using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// Shared chrome for every borderless popup: no border, no taskbar entry, manual position,
/// <see cref="Theme.Surface"/> background, double buffering, a native drop shadow
/// (<c>CS_DROPSHADOW</c>) instead of a drawn one, and DWM-rounded corners once the handle
/// exists. Each popup still owns its own <c>AutoScaleMode</c>, <c>OnDeactivate</c> and
/// <c>OnKeyDown</c>, and those differ for a reason: a caller-sized popup would double-scale
/// under Dpi mode, and a couple of popups hold content that must survive an outside click.
/// </summary>
internal abstract class PopupForm : Form
{
    /// <summary>
    /// The dpi every constructor here lays out against: the process's own, since a window without
    /// a handle has no display yet.
    /// </summary>
    private readonly int _builtAtDpi;

    protected PopupForm()
    {
        _builtAtDpi = DeviceDpi;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Surface;
        DoubleBuffered = true;
        KeyPreview = true;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            parameters.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            if (_seeThrough)
            {
                parameters.ExStyle |= 0x00080000; // WS_EX_LAYERED
            }

            return parameters;
        }
    }

    /// <summary>Whether this rolls out of its control and back into it, see <see cref="Unroll"/>.</summary>
    protected virtual bool Unrolls => true;

    /// <summary>Whether it stands above the control it opened from, for want of room below.</summary>
    internal bool OpensUpwards { get; private set; }

    /// <summary>The movement opening this, while it runs.</summary>
    private Unroll? _opening;

    /// <summary>Whether the window can be made see-through, which it is while its picture rolls out.
    /// Settled as the window is created and kept while it is open: turned into an ordinary window
    /// it loses everything painted in it, which showed as a flash. With movement off it is an
    /// ordinary one from the start.</summary>
    private bool _seeThrough;

    private bool _shownBefore;

    /// <summary>Whether any of this has been seen. Closed before that, there is nothing to roll in.</summary>
    private bool _rolledOut;

    /// <summary>
    /// Whether closing this only puts it away, to be opened again with everything in it still built.
    /// Every control is a window of its own, and on a desktop with many programs open Windows takes
    /// milliseconds for each: built anew, a panel of two dozen took up to a second to open.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Kept { get; set; }

    /// <summary>Raised once this is gone from the screen, closed for good or put away.</summary>
    public event EventHandler? Departed;

    /// <summary>
    /// Raised as this starts to be seen: with its first moving picture, or as it is shown when it does
    /// not move. Getting there holds the program up, so whatever moves along starts here.
    /// </summary>
    public event EventHandler? Arriving;

    /// <summary>Whether the user has this open right now. One put away still exists.</summary>
    public bool IsOpen => !IsDisposed && Visible && !_leaving;

    protected virtual void OnDeparted(EventArgs e) => Departed?.Invoke(this, e);

    /// <summary>
    /// Creates the windows of this and of everything in it ahead of the first opening, one with each
    /// step, so that whoever runs it can let the main window breathe in between.
    /// </summary>
    internal IEnumerable<Control> BuildAhead(Form owner)
    {
        // On the display it will open on, which decides the scale it is built at.
        Owner = owner;
        Location = owner.Location;
        if (!IsHandleCreated)
        {
            CreateHandle();
        }

        yield return this;
        foreach (Control built in BuildInside(this))
        {
            yield return built;
        }
    }

    /// <summary>Creates the windows of everything in a control that has none yet, one with each step.</summary>
    internal static IEnumerable<Control> BuildInside(Control outer)
    {
        foreach (Control inner in Inside(outer))
        {
            if (outer.IsDisposed)
            {
                yield break;
            }

            if (!inner.IsHandleCreated)
            {
                _ = inner.Handle;
                yield return inner;
            }
        }
    }

    private static IEnumerable<Control> Inside(Control outer)
    {
        for (int i = 0; i < outer.Controls.Count; i++)
        {
            Control inner = outer.Controls[i];
            yield return inner;
            foreach (Control deeper in Inside(inner))
            {
                yield return deeper;
            }
        }
    }

    protected override void CreateHandle()
    {
        _seeThrough = Unrolls && Motion.Allowed;
        base.CreateHandle();
    }

    protected override void SetVisibleCore(bool value)
    {
        bool arrives = value && !_shownBefore && !IsDisposed;
        bool rollsOut = arrives;
        if (rollsOut)
        {
            _shownBefore = true;
            _shownAt = Environment.TickCount64;
            if (!IsHandleCreated)
            {
                CreateHandle();
            }
            else
            {
                // The theme may have changed since it was built.
                Theme.OutlinePopup(Handle);
                if (_seeThrough != (Unrolls && Motion.Allowed))
                {
                    _seeThrough = !_seeThrough;
                    UpdateStyles();
                }
            }

            rollsOut = _seeThrough;
            if (rollsOut)
            {
                // Not quite clear: at zero, clicks would go through to the window below.
                _whole = false;
                SetOpacity(1);
            }
        }

        if (value && IsHandleCreated && Owner is { IsHandleCreated: true } home)
        {
            StandInFrontOf(home);
        }

#if REVIEW
        OpeningMarks.Mark("built");
#endif
        base.SetVisibleCore(value);
#if REVIEW
        OpeningMarks.Mark("shown");
#endif

        if (rollsOut && IsHandleCreated && !_rollOutDue)
        {
            // Posted: activated and, on a display at another scale, fitted by the time it runs.
            _rollOutDue = true;
            BeginInvoke(RollOut);
        }
        else if (arrives && !rollsOut)
        {
            Arriving?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Keeps this above a window that is always on top. Windows hands that on by itself only to a
    /// popup created for its owner: one created before it was given its owner, as the settings
    /// panel is, opened behind the window.
    /// </summary>
    private void StandInFrontOf(Form home)
    {
        if (Unroll.TopMostOf(home.Handle) != 0 && Unroll.TopMostOf(Handle) == 0)
        {
            const uint OrderOnly = 0x0001 | 0x0002 | 0x0010; // SWP_NOSIZE|NOMOVE|NOACTIVATE
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, OrderOnly); // HWND_TOPMOST
        }
    }

    private bool _rollOutDue;

    private void RollOut()
    {
        _rollOutDue = false;
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (Visible && !_leaving)
        {
            _rolledOut = true;
            _opening = Unroll.Open(this);
            if (_opening != null)
            {
                // Its controls would now paint one by one behind the picture, and hold it up doing so.
                const uint TakeAsPainted = 0x0008 | 0x0020 | 0x0080; // RDW_VALIDATE|NOERASE|ALLCHILDREN
                RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, TakeAsPainted);
            }
        }

        if (_opening == null)
        {
            Appear(1);
        }

        if (IsOpen)
        {
            Arriving?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether everything in this has been painted since it was opened.</summary>
    private bool _whole = true;

    /// <summary>
    /// Shows this behind the picture that rolled out, from 0 not at all to 1 fully: painted while
    /// nobody can see it yet, so that it is complete from the first moment it shows.
    /// </summary>
    internal void Appear(float share)
    {
        if (!_seeThrough || !IsHandleCreated || IsDisposed)
        {
            return;
        }

        if (!_whole)
        {
#if REVIEW
            OpeningMarks.Mark("rolled out");
#endif
            const uint InvalidateEraseAllNow = 0x0001 | 0x0004 | 0x0080 | 0x0100; // RDW_INVALIDATE|ERASE|ALLCHILDREN|UPDATENOW
            RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, InvalidateEraseAllNow);
            _whole = true;
#if REVIEW
            OpeningMarks.Mark("whole");
#endif
        }

        SetOpacity((byte)Math.Clamp((int)(share * 255), 1, 255));
    }

    private long _shownAt;

    /// <summary>
    /// Whether this opened so recently that losing the focus is not the user dismissing it: another
    /// program coming to the front by itself, or the second half of a double click on
    /// <see cref="Opener"/>. A press anywhere else dismisses it as always.
    /// </summary>
    protected bool StaysJustOpened => JustOpened && (MouseButtons == MouseButtons.None || PointerOnOpener);

    private bool JustOpened => Environment.TickCount64 - _shownAt < SystemInformation.DoubleClickTime;

    /// <summary>The control this opened from, where a quick second press belongs to the first.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Control? Opener { private get; set; }

    private bool PointerOnOpener => Opener is { IsDisposed: false, IsHandleCreated: true } opener
        && opener.RectangleToScreen(opener.ClientRectangle).Contains(MousePosition);

    /// <summary>Set once this is on its way out, so nothing starts to open it any more.</summary>
    private bool _leaving;

    /// <summary>Shows this whole at once: whoever is already using it must see what it does.</summary>
    private void EndRollOut()
    {
        _opening?.Finish();
        _opening = null;
    }

    private void SetOpacity(byte opacity)
    {
        if (_seeThrough && IsHandleCreated)
        {
            SetLayeredWindowAttributes(Handle, 0, opacity, 2); // LWA_ALPHA
#if REVIEW
            WholeForReview = opacity == 255;
#endif
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        EndRollOut();
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        // The picture shows the size it started with.
        EndRollOut();
        base.OnSizeChanged(e);
    }

    protected override void WndProc(ref Message m)
    {
        // A button pressed on this (WM_LBUTTONDOWN, WM_RBUTTONDOWN) or on a control in it
        // (WM_PARENTNOTIFY).
        if (m.Msg is 0x0201 or 0x0204 || (m.Msg == 0x0210 && (m.WParam.ToInt64() & 0xFFFF) is 0x0201 or 0x0204))
        {
            EndRollOut();
        }

        // WM_ACTIVATE losing the activation: when it went to another program, the main window
        // has to drop the active caption it kept while this was open: see CaptionKeeper.
        if (m.Msg == 0x0006 && (m.WParam.ToInt64() & 0xFFFF) == 0)
        {
            CaptionKeeper.Recheck();
        }

        base.WndProc(ref m);

#if REVIEW
        // With AURA_TRACE naming a file: every show, move, resize and scale change of a popup,
        // the only way to see a panel that opens at one size and jumps to another.
        if (m.Msg is 0x0002 or 0x0005 or 0x0018 or 0x0047 or 0x02E0
            && Environment.GetEnvironmentVariable("AURA_TRACE") is { Length: > 0 } trace)
        {
            try
            {
                File.AppendAllText(trace, $"{DateTime.Now:HH:mm:ss.fff} {GetType().Name} msg=0x{m.Msg:X4} "
                    + $"bounds={Bounds} visible={Visible} dpi={DeviceDpi} from={Caller()}{Environment.NewLine}");
            }
            catch (Exception ex) when (AuraFiles.IsExpected(ex))
            {
                // Not worth disturbing the popup for.
            }
        }

        // The innermost frames of this program's own code that led to the message.
        static string Caller() => string.Join(" < ", new System.Diagnostics.StackTrace().GetFrames()
            .Select(frame => frame.GetMethod())
            .Where(method => method?.DeclaringType?.Namespace == "AuraToggle" && method.Name is not ("WndProc" or "Caller"))
            .Take(4)
            .Select(method => $"{method!.DeclaringType!.Name}.{method.Name}"));
#endif
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.RoundWindowCorners(Handle);
        Theme.OutlinePopup(Handle);
        Theme.NoOpenCloseAnimation(Handle);
        SetOpacity(255);

        // Opened on a display at another scale than the one the process started on: the window is
        // created at that display's dpi straight away, so no WM_DPICHANGED ever arrives, yet every
        // size the constructor computed belongs to the start scale. That left the rename field half
        // covered by its own buttons on a 150 % second monitor beside a 100 % main one. Posted, so
        // the children have their handles and their rescaled fonts by the time it runs.
        if (DeviceDpi != _builtAtDpi)
        {
            BeginInvoke(() =>
            {
                if (!IsDisposed)
                {
                    OnOpenedAtOtherScale();
                }
            });
        }
    }

    /// <summary>
    /// Hands the focus back to the window this opened from before going away. Left to Windows,
    /// a popup closed while it had the focus (Escape, a picked row) passes it to whichever window
    /// comes next on the desktop, and that is not always this tool's.
    /// </summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);

        if (e.Cancel)
        {
            return;
        }

        // Only asked along with the window this belongs to, which may yet stay: into the notification
        // area, or because a shutdown was called off. It says itself what becomes of its popups.
        if (e.CloseReason == CloseReason.FormOwnerClosing)
        {
            return;
        }

        // A list still open on this would be left without the control it belongs to.
        foreach (PopupForm inner in OwnedForms.OfType<PopupForm>().Where(form => form.IsOpen))
        {
            inner.Close();
        }

        bool putAway = Kept && e.CloseReason == CloseReason.UserClosing && Owner is { IsDisposed: false };
        if (putAway && !_shownBefore)
        {
            e.Cancel = true;
            return;
        }

        // Before the focus moves on: the picture is of the popup as it was used.
        _leaving = true;
        if (_rolledOut && Visible && Motion.Allowed && e.CloseReason == CloseReason.UserClosing
            && Owner is { IsDisposed: false, Visible: true } home)
        {
            Unroll.Close(this, home, _opening);
        }

        if (ActiveForm == this && Owner is { IsDisposed: false, Visible: true } owner)
        {
            owner.Activate();
        }

        // Off the screen at once. Left to WinForms the window stays up while it disposes the
        // controls inside it one by one, and the rows visibly collapse: the panel shrinking
        // for a moment before it went.
        HideAtOnce();
        _opening?.Dispose();
        _opening = null;

        if (putAway)
        {
            e.Cancel = true;
            PutAway();
        }
    }

    /// <summary>Takes the window off the screen without WinForms hearing of it.</summary>
    internal void HideAtOnce()
    {
        if (IsHandleCreated)
        {
            const uint HideNoActivate = 0x0080 | 0x0010 | 0x0001 | 0x0002 | 0x0004; // SWP_HIDEWINDOW|NOACTIVATE|NOSIZE|NOMOVE|NOZORDER
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, HideNoActivate);
            Trace("hidden for close");
        }
    }

    /// <summary>Back to how it was before it was opened, ready for the next time.</summary>
    private void PutAway()
    {
        Visible = false;
        ActiveControl = null;
        _shownBefore = false;
        _rolledOut = false;
        _leaving = false;

        // A ring drawn for the keyboard this time does not belong to a click next time.
        const int ChangeUiState = 0x0127;
        const int HideFocusAndKeys = (0x3 << 16) | 1; // UISF_HIDEFOCUS|UISF_HIDEACCEL, UIS_SET
        SendMessage(Handle, ChangeUiState, new IntPtr(HideFocusAndKeys), IntPtr.Zero);
        OnDeparted(EventArgs.Empty);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);

        // One that was put away left already.
        if (_shownBefore)
        {
            OnDeparted(EventArgs.Empty);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RedrawWindow(IntPtr window, IntPtr area, IntPtr region, uint flags);

    private bool _rearranging;

    /// <summary>
    /// Shows, hides and moves rows as one change on screen. Every row is a window of its own that
    /// Windows moves by copying its old pixels, so without this a row switched on or off left
    /// doubled labels and buttons on the panel until each of them had painted itself again.
    /// </summary>
    /// <param name="change">Changes the rows and fits the window to them.</param>
    protected void Rearrange(Action change)
    {
        if (_rearranging || !IsHandleCreated || !Visible)
        {
            change();
            return;
        }

        const int SetRedraw = 0x000B;
        const uint InvalidateEraseAllNow = 0x0001 | 0x0004 | 0x0080 | 0x0100; // RDW_INVALIDATE|ERASE|ALLCHILDREN|UPDATENOW

        _rearranging = true;
        SendMessage(Handle, SetRedraw, IntPtr.Zero, IntPtr.Zero);
        try
        {
            change();
        }
        finally
        {
            _rearranging = false;
            SendMessage(Handle, SetRedraw, new IntPtr(1), IntPtr.Zero);
            RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, InvalidateEraseAllNow);
        }
    }

    protected override void Dispose(bool disposing)
    {
        Trace("dispose");
        if (disposing)
        {
            _opening?.Dispose();
            _opening = null;
        }

        base.Dispose(disposing);
    }

    [System.Diagnostics.Conditional("REVIEW")]
    private void Trace(string what)
    {
#if REVIEW
        if (Environment.GetEnvironmentVariable("AURA_TRACE") is { Length: > 0 } trace)
        {
            try
            {
                File.AppendAllText(trace, $"{DateTime.Now:HH:mm:ss.fff} {GetType().Name} {what} visible={IsHandleCreated && IsWindowVisible(Handle)}{Environment.NewLine}");
            }
            catch (Exception ex) when (AuraFiles.IsExpected(ex))
            {
                // Not worth disturbing the popup for.
            }
        }
#endif
    }

#if REVIEW
    /// <summary>Surface tool only: whether the opening is over and this can be seen in full.</summary>
    internal bool WholeForReview { get; private set; } = true;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);
#endif

    /// <summary>
    /// Closes this once the switch that took the focus away from it has finished. Closed straight
    /// from <c>OnDeactivate</c>, the popup went away in the middle of Windows handing the focus to
    /// the window that was clicked, and Windows then gave it to another program instead: a click
    /// back on the main window to dismiss a list left the whole tool inactive, title bar greyed.
    /// </summary>
    protected void CloseAfterDeactivate()
    {
        if (!IsHandleCreated || IsDisposed)
        {
            return;
        }

        BeginInvoke(() =>
        {
            // Activated again in the meantime (a click straight back into it): stays open.
            if (!IsOpen || ActiveForm == this)
            {
                return;
            }

            if (StaysJustOpened)
            {
                Activate();
                return;
            }

            Close();
        });
    }

    /// <summary>
    /// Runs once when this opened on a display whose scale differs from the one its constructor
    /// measured against. A popup that places its controls by hand lays itself out again here, the
    /// same way it does for a move to another display.
    /// </summary>
    protected virtual void OnOpenedAtOtherScale()
    {
    }

    /// <summary>
    /// Puts the window where it was asked for, but never off the screen it opens on.
    /// </summary>
    /// <param name="flipAbove">
    /// The height of the control this drops from, plus the gap below it. A list that would run
    /// past the bottom edge opens upward instead: above that control, not over it. Zero for a
    /// panel that only has to stay on screen.
    /// </param>
    /// <param name="horizontalMargin">
    /// The breathing room kept clear of the left/right screen edge, defaulting to the usual
    /// <c>Scaled(4)</c>. A panel anchored to a control that already keeps its own distance from
    /// whatever it hangs off (the settings panel under the gear) passes 0 here: that distance is
    /// baked into <paramref name="at"/> already, and stacking this margin on top of it would only
    /// push the panel further from the control than intended.
    /// </param>
    /// <param name="screen">
    /// The monitor to clamp against, when the caller already knows it more reliably than a lookup
    /// from <paramref name="at"/> could: see <see cref="AuraToggle.SettingsPopup.Open"/> for why:
    /// <paramref name="at"/> is often shifted left by this window's own width before it gets here,
    /// and on a monitor placed to the left of the one the anchor control is actually on, that
    /// shift alone can walk the point onto the wrong monitor and clamp against its bounds instead.
    /// </param>
    protected void Place(Point at, int flipAbove = 0, int? horizontalMargin = null, Rectangle? screen = null)
    {
        Rectangle bounds = screen ?? Screen.FromPoint(at).WorkingArea;
        OpensUpwards = flipAbove > 0 && at.Y + Height > bounds.Bottom;
        int y = OpensUpwards ? at.Y - Height - flipAbove : at.Y;

        Location = OnScreen(new Point(at.X, y), bounds, horizontalMargin);
    }

    /// <summary>
    /// Pulls the window back onto its screen after it has grown. Every panel here sizes itself to
    /// its contents, and contents arrive after it was placed (a hotkey row switched on, an effect
    /// that brings colour chips with it), so the position it was given is no longer the one it
    /// needs. Without this the buttons at the bottom end up under the taskbar.
    /// </summary>
    protected void KeepOnScreen(int? horizontalMargin = null)
    {
        if (IsHandleCreated && Visible)
        {
            Location = OnScreen(Location, Screen.FromControl(this).WorkingArea, horizontalMargin);
        }
    }

    private Point OnScreen(Point at, Rectangle screen, int? horizontalMargin = null)
    {
        int marginX = horizontalMargin ?? this.Scaled(4);
        int marginY = this.Scaled(4);

        return new Point(
            Math.Max(screen.Left + marginX, Math.Min(at.X, screen.Right - Width - marginX)),
            Math.Max(screen.Top + marginY, Math.Min(at.Y, screen.Bottom - Height - marginY)));
    }
}
