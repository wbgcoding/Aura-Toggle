using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>Double buffered container, so resizing and repainting never flicker.</summary>
internal sealed class Layout : TableLayoutPanel
{
    public Layout()
    {
        DoubleBuffered = true;
        BackColor = Theme.Background;
    }
}

internal static class ControlVisibility
{
    /// <summary>
    /// Shows or hides a control inside a panel, and does nothing when it already is that way.
    /// <see cref="Control.Visible"/> reads false for everything in a panel that is not on screen, so
    /// setting it there passes a call to Windows each time, and on a desktop with many programs
    /// open each one costs milliseconds.
    /// </summary>
    public static void SetShown(this Control control, bool shown)
    {
        const int Style = -16;
        const int Shown = 0x10000000; // WS_VISIBLE
        if (!control.IsHandleCreated || ((GetWindowLong(control.Handle, Style) & Shown) != 0) != shown)
        {
            control.Visible = shown;

            // Inside a panel that is not on screen WinForms takes a hidden row for one that was
            // hidden all along and leaves the panel measured with it.
            control.Parent?.PerformLayout(control, nameof(Control.Visible));
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr window, int index);
}

/// <summary>Base for the flat, rounded controls in this window.</summary>
internal abstract class FlatControl : Control
{
    private bool _hovered;
    private bool _pressed;

    protected FlatControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        // BackColor is deliberately left alone so it keeps inheriting from whatever this sits
        // on. Pinning it to the window colour painted that colour into the corners outside the
        // rounded shape, which on a panel of a different shade shows up as a square halo
        // around buttons inside the popups.
        ForeColor = Theme.Text;
        _hover = new Glide(this, "highlight", Invalidate);
    }

    protected bool Hovered => _hovered;

    /// <summary>How far the highlight under the pointer has come up, 0 to 1.</summary>
    protected float HoverAmount => _hover.Value;

    private readonly Glide _hover;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hover.Dispose();
        }

        base.Dispose(disposing);
    }

    protected bool Pressed => _pressed;

    /// <summary>
    /// Called after Windows switched theme. Everything here paints straight from
    /// <see cref="Theme"/>, so the repaint is all it takes; a control that copies a palette
    /// colour into a field of its own translates it here.
    /// </summary>
    public virtual void ApplyTheme() => Invalidate();

    /// <summary>
    /// Corner rounding, written as the 96 dpi value and read back scaled for the display this is
    /// on. Every painter takes it straight to <see cref="Theme.RoundedRectangle"/>, so a raw
    /// number here left a 10 px corner on a control that had otherwise doubled.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radius
    {
        get => this.Scaled(_radius);
        set => _radius = value;
    }

    private int _radius = 10;

    /// <summary>
    /// The control's size at 96 dpi. Assigning it applies the scaled size now and again whenever
    /// the display scale changes: these controls are laid out by size rather than by measuring
    /// their own content, and WinForms will not resize them here (the forms set
    /// <see cref="ContainerControl.AutoScaleMode"/> but never
    /// <see cref="ContainerControl.AutoScaleDimensions"/>, which makes its auto-scaling inert).
    /// </summary>
    protected Size DesignSize
    {
        set
        {
            _designSize = value;
            ApplyDesignSize();
        }
    }

    /// <summary>
    /// As <see cref="DesignSize"/>, for the controls whose width belongs to the layout they sit
    /// in (docked or stretched) and only whose height is a fixed design number.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int DesignHeight
    {
        set
        {
            _designHeight = value;
            ApplyDesignSize();
        }
    }

    private Size _designSize;
    private int _designHeight;

    private void ApplyDesignSize()
    {
        if (!_designSize.IsEmpty)
        {
            Size = new Size(this.Scaled(_designSize.Width), this.Scaled(_designSize.Height));
        }
        else if (_designHeight > 0)
        {
            Height = this.Scaled(_designHeight);
        }
    }

    /// <summary>Fires when the window this sits on moves to a display with a different scale.</summary>
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        ApplyDesignSize();
        Invalidate();
    }

    /// <summary>
    /// The size was first applied before there was a window to read a dpi from, so against the
    /// scale the process started at. A window created straight onto a display at another scale
    /// never sends the change notification above, so the size is applied again once it is known.
    /// </summary>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDesignSize();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovered = true;
        _hover.To(1, Motion.Highlight);
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovered = false;
        _pressed = false;
        _hover.To(0, Motion.Highlight);
        Invalidate();
        base.OnMouseLeave(e);
    }

    /// <summary>WinForms raises Click for every mouse button; only the left one presses a button.</summary>
    protected sealed override void OnClick(EventArgs e)
    {
        if (e is not MouseEventArgs { Button: not MouseButtons.Left })
        {
            Press(e);
        }
    }

    /// <summary>What a left click, Space, Enter or a screen reader does. The base raises Click.</summary>
    protected virtual void Press(EventArgs e) => base.OnClick(e);

    protected override AccessibleObject CreateAccessibilityInstance() => new FlatAccessibleObject(this);

    /// <summary>Lets a screen reader or voice control press the control, which a custom painted
    /// one does not offer by itself.</summary>
    protected class FlatAccessibleObject : ControlAccessibleObject
    {
        public FlatAccessibleObject(FlatControl owner) : base(owner)
        {
        }

        public override void DoDefaultAction()
        {
            if (Owner is FlatControl { Enabled: true } control)
            {
                control.Press(EventArgs.Empty);
            }
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _pressed = e.Button == MouseButtons.Left;
        Focus();
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Space or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            // One click per press: a held key repeats, and each repeat would flip a switch again
            // and write the setting behind it.
            if (!_keyHeld)
            {
                _keyHeld = true;
                OnClick(EventArgs.Empty);
            }

            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            _keyHeld = false;
        }

        base.OnKeyUp(e);
    }

    private bool _keyHeld;

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        _keyHeld = false;
        Invalidate();
        base.OnLostFocus(e);
    }

    protected void DrawFocusRing(Graphics g, GraphicsPath path)
    {
        // ShowFocusCues is false until the user navigates by keyboard, so a mouse click does
        // not leave a ring behind.
        if (!Focused || !ShowFocusCues)
        {
            return;
        }

        using var pen = new Pen(Theme.Accent, this.ScaledF(2f));
        g.DrawPath(pen, path);
    }
}

/// <summary>
/// Lets a borderless window be dragged by parts of its own contents. The gesture is handed to
/// Windows rather than moved from mouse events, so it behaves like any other title bar: it
/// snaps, it keeps up with the pointer, and releasing it needs no bookkeeping here.
/// </summary>
internal static class WindowDrag
{
    private const int NonClientLeftButtonDown = 0x00A1;
    private const int HitCaption = 2;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    /// <param name="grips">
    /// The controls that act as the title bar. Child controls do not pass their mouse events on,
    /// so anything that should be draggable has to be named here.
    /// </param>
    public static void Enable(Form window, params Control[] grips)
    {
        foreach (Control grip in grips)
        {
            grip.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left || window.IsDisposed)
                {
                    return;
                }

                ReleaseCapture();
                SendMessage(window.Handle, NonClientLeftButtonDown, (IntPtr)HitCaption, IntPtr.Zero);
            };
        }
    }
}

/// <summary>
/// Brings this process's own window out in front when it is first shown. DO NOT REMOVE OR WEAKEN
/// THIS: a window opening behind Setup is an easy failure to reintroduce, and each of the two
/// mechanisms below is here because the other one is not enough on its own:
/// <list type="number">
/// <item>
/// Windows only lets the current foreground process, or one it started directly, activate a
/// window. Setup hands off through a de-elevated relaunch, so this process is neither. Attaching
/// this thread's input queue to the foreground window's for the one call is the standard way
/// around that: the same trick the taskbar relies on to switch windows for the user.
/// </item>
/// <item>
/// That trick cannot work against Setup itself: Setup runs elevated, and a process at a lower
/// integrity level is not allowed to attach to its input queue or take the foreground from it.
/// Raising the window to the top of the z-order does not need any of those rights, so that is
/// what actually puts it in front of the wizard. Set and immediately cleared, so this ends up a
/// normal window rather than one that stays on top of everything.
/// </item>
/// </list>
/// </summary>
internal static class ForegroundWindow
{
    private static readonly IntPtr TopMost = new(-1);
    private static readonly IntPtr NoTopMost = new(-2);

    private const uint NoMove = 0x0002;
    private const uint NoSize = 0x0001;
    private const uint NoActivate = 0x0010;
    private const uint ShowWindow = 0x0040;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attachId, uint attachToId, bool attach);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y,
        int width, int height, uint flags);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    public static void Claim(Form window)
    {
        IntPtr handle = window.Handle;
        if (GetForegroundWindow() == handle)
        {
            return;
        }

        uint currentThread = GetCurrentThreadId();
        uint foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        bool attached = foregroundThread != 0 && foregroundThread != currentThread &&
            AttachThreadInput(currentThread, foregroundThread, true);

        try
        {
            SetForegroundWindow(handle);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(currentThread, foregroundThread, false);
            }
        }

        if (GetForegroundWindow() == handle)
        {
            return;
        }

        // Still behind something that would not hand the foreground over: an elevated Setup is
        // exactly that case. Being visible in front is what matters here, not owning the focus.
        SetWindowPos(handle, TopMost, 0, 0, 0, 0, NoMove | NoSize | NoActivate | ShowWindow);
        SetWindowPos(handle, NoTopMost, 0, 0, 0, 0, NoMove | NoSize | NoActivate | ShowWindow);
    }
}
