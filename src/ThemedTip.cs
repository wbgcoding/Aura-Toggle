using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// The dark tooltip. The system one shows its window before its owner draw runs, so every dark
/// tooltip opened with a short white flash; this one is painted while the compositor still keeps
/// it hidden and only then uncovered. <see cref="SetToolTip"/> gives a control a hover tip,
/// <see cref="Show"/> and <see cref="Hide"/> place one by hand.
/// </summary>
internal sealed class ThemedTip : IDisposable
{
    private readonly Dictionary<Control, string> _texts = new();
    private readonly HashSet<Form> _forms = new();
    private readonly System.Windows.Forms.Timer _delay = new() { Interval = SystemInformation.MouseHoverTime };
    private readonly System.Windows.Forms.Timer _expire = new();
    private TipWindow? _window;
    private Control? _hovered;
    private bool _disposed;

    public ThemedTip()
    {
        _delay.Tick += (_, _) =>
        {
            _delay.Stop();
            if (_hovered is { IsDisposed: false, Visible: true } control && _texts.TryGetValue(control, out string? text) && text.Length > 0)
            {
                Point at = control.PointToClient(Cursor.Position);
                Show(text, control, at.X + control.Scaled(12), at.Y + control.Scaled(20), 5000);
            }
        };
        _expire.Tick += (_, _) =>
        {
            _expire.Stop();
            if (_window is { IsDisposed: false })
            {
                _window.HideTip();
            }
        };
    }

    /// <summary>An empty text switches the tip off again.</summary>
    public void SetToolTip(Control control, string text)
    {
        if (!_texts.ContainsKey(control))
        {
            control.MouseEnter += OnEnter;
            control.MouseLeave += OnLeave;
            control.MouseDown += OnLeave;
        }

        _texts[control] = text;
    }

    public void Show(string text, Control owner, int x, int y, int durationMs)
    {
        if (_disposed || owner.IsDisposed)
        {
            return;
        }

        // A list that closes on a click disposes its tips, yet a mouse move already queued for it
        // still arrives; that one is dropped above. A tip window closed any other way is disposed
        // with it, so a fresh one replaces it rather than taking the app down.
        if (_window is null || _window.IsDisposed)
        {
            _window = new TipWindow();
        }

        // Topmost and without an owner of its own, the tip would float over another app after
        // Alt+Tab or a minimise until it expired; it goes with the window it belongs to.
        if (owner.FindForm() is Form form && _forms.Add(form))
        {
            form.Deactivate += OnFormLeft;
            form.VisibleChanged += OnFormLeft;
            form.FormClosed += OnFormLeft;
        }

        _window.ShowAt(text, owner, owner.PointToScreen(new Point(x, y)));
        _expire.Stop();
        _expire.Interval = durationMs;
        _expire.Start();
    }

    public void Hide(Control owner)
    {
        _expire.Stop();
        if (_window is { IsDisposed: false })
        {
            _window.HideTip();
        }
    }

#if REVIEW
    /// <summary>Surface tool only: whether the tip window is on screen right now.</summary>
    internal bool ShowingForReview => _window is { IsDisposed: false, IsHandleCreated: true } window &&
        IsWindowVisible(window.Handle);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);
#endif

    private void OnFormLeft(object? sender, EventArgs e)
    {
        _delay.Stop();
        _hovered = null;
        _expire.Stop();
        if (_window is { IsDisposed: false })
        {
            _window.HideTip();
        }
    }

    private void OnEnter(object? sender, EventArgs e)
    {
        _hovered = sender as Control;
        _delay.Stop();
        _delay.Start();
    }

    private void OnLeave(object? sender, EventArgs e)
    {
        _delay.Stop();
        _hovered = null;
        Hide((Control)sender!);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (Control control in _texts.Keys)
        {
            control.MouseEnter -= OnEnter;
            control.MouseLeave -= OnLeave;
            control.MouseDown -= OnLeave;
        }

        foreach (Form form in _forms)
        {
            form.Deactivate -= OnFormLeft;
            form.VisibleChanged -= OnFormLeft;
            form.FormClosed -= OnFormLeft;
        }

        _delay.Dispose();
        _expire.Dispose();
        _window?.Dispose();
    }

    private sealed class TipWindow : Form
    {
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoActivate = 0x08000000;
        private const int CsDropShadow = 0x00020000;
        private const int WmNcHitTest = 0x0084;
        private const int WmDpiChanged = 0x02E0;
        private const int HtTransparent = -1;
        private static readonly IntPtr TopMostZ = new(-1);
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private const uint SwpHideWindow = 0x0080;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y,
            int width, int height, uint flags);

        private string _text = "";
        private Control? _owner;
        private bool _shown;

        public TipWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Surface;
            DoubleBuffered = true;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= WsExToolWindow | WsExNoActivate;
                parameters.ClassStyle |= CsDropShadow;
                return parameters;
            }
        }

        public void ShowAt(string text, Control owner, Point screen)
        {
            _text = text;
            _owner = owner;
            Font = owner.Font;
            BackColor = Theme.Surface;

            Size measured = TextRenderer.MeasureText(text, Font, Size.Empty, TextFormatFlags.NoPrefix);
            var size = new Size(measured.Width + owner.Scaled(12), measured.Height + owner.Scaled(8));
            Rectangle area = Screen.FromPoint(screen).WorkingArea;
            var bounds = new Rectangle(
                Math.Max(area.Left, Math.Min(screen.X, area.Right - size.Width)),
                Math.Max(area.Top, Math.Min(screen.Y, area.Bottom - size.Height)),
                size.Width, size.Height);

            IntPtr handle = Handle;
            // Cloaked only on the way in: one already showing is dark already, and cloaking it again
            // for every row the pointer crosses made it drop out for a frame each time.
            bool appearing = !_shown;
            if (appearing)
            {
                Theme.Cloak(handle, true);
            }

            // Shown, placed and raised natively, never through Show or TopMost: WinForms raises a
            // topmost form without SWP_NOACTIVATE, the tip took the activation, the list behind
            // it closed on losing it and disposed this window halfway through showing it.
            SetWindowPos(handle, TopMostZ, bounds.X, bounds.Y, bounds.Width, bounds.Height,
                SwpNoActivate | SwpShowWindow);
            _shown = true;
            if (IsDisposed)
            {
                return;
            }

            Invalidate();
            Update();
            if (appearing)
            {
                Theme.Cloak(handle, false);
            }
        }

        public void HideTip()
        {
            _shown = false;
            if (IsHandleCreated)
            {
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpHideWindow);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            using var fill = new SolidBrush(Theme.Surface);
            e.Graphics.FillRectangle(fill, ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Theme.PaintToolTip(new DrawToolTipEventArgs(e.Graphics, this, _owner ?? this, ClientRectangle,
                _text, Theme.Surface, Theme.Text, Font));
        }

        protected override void WndProc(ref Message m)
        {
            // The pointer passes through to the list underneath, as with the system tooltip, so
            // the tip never takes the hover away from the row it describes.
            if (m.Msg == WmNcHitTest)
            {
                m.Result = HtTransparent;
                return;
            }

            // ShowAt measures with the owner's font and places the window itself. Left to
            // WinForms, crossing onto a display at another scale rescaled the font after that
            // measurement and painted text too large for its box.
            if (m.Msg == WmDpiChanged)
            {
                m.Result = IntPtr.Zero;
                return;
            }

            base.WndProc(ref m);
        }
    }
}
