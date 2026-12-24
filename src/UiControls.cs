using System;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// A themed single line input: the rounded frame is painted here and a borderless
/// <see cref="TextBox"/> sits inside it, so a text field matches the drop downs instead of
/// showing the flat grey system border.
/// </summary>
internal sealed class TextField : FlatControl
{
    private const int SidePadding = 11;

    // Built in the field initialiser, not in the constructor body: setting Height below raises
    // OnSizeChanged, which lays the box out, and that ran before the assignment.
    private readonly TextBox _box = new()
    {
        BorderStyle = BorderStyle.None,
        ForeColor = Theme.Text,
        Font = Theme.Input,
    };

    public TextField()
    {
        Radius = 9;

        _box.GotFocus += (_, _) => Invalidate();
        _box.LostFocus += (_, _) =>
        {
            Invalidate();
            Committed?.Invoke(this, EventArgs.Empty);
        };

        // Typing changes the inner box, not this control, so without passing the event on a host
        // watching TextChanged never hears a keystroke: the preset editor's Create button would stay
        // greyed out however much was typed into it.
        _box.TextChanged += (_, _) => OnTextChanged(EventArgs.Empty);
        _box.KeyDown += (_, e) => Accepted?.Invoke(this, e);
        ThemedMenu.AttachTo(_box);
        Controls.Add(_box);

        DesignHeight = 34;
    }

    /// <summary>The caret sits in the inner box, so that is where a screen reader looks for the name.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public new string? AccessibleName
    {
        get => _box.AccessibleName;
        set => _box.AccessibleName = base.AccessibleName = value;
    }

    /// <summary>Key presses inside the field, so a host can act on Enter.</summary>
    public event KeyEventHandler? Accepted;

    /// <summary>
    /// The caret has left the field, for a host that applies what was typed on the way out rather
    /// than only on Enter.
    /// </summary>
    public event EventHandler? Committed;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [AllowNull]
    public override string Text
    {
        get => _box.Text;
        set => _box.Text = value ?? "";
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PlaceholderText
    {
        get => _box.PlaceholderText;
        set => _box.PlaceholderText = value;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int MaxLength
    {
        get => _box.MaxLength;
        set => _box.MaxLength = value;
    }

    /// <summary>Puts the caret in the field; clicking the frame does the same.</summary>
    public void FocusInput()
    {
        _box.Focus();
        _box.SelectAll();
    }

    protected override void OnBackColorChanged(EventArgs e)
    {
        // The inner box has to match the frame it is painted into, in either theme.
        _box.BackColor = Theme.Surface;
        base.OnBackColorChanged(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _box.BackColor = Theme.Surface;
        LayOutBox();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        LayOutBox();
        base.OnSizeChanged(e);
    }

    private void LayOutBox()
    {
        // Both the inset and the vertical breathing room are 96 dpi numbers: the inner box
        // measures itself from the font, which grows, so leaving these flat clipped the text at
        // its own caret height on a scaled display.
        int inset = this.Scaled(SidePadding);
        int height = Math.Min(_box.PreferredHeight, Math.Max(1, Height - this.Scaled(6)));
        int width = Math.Max(1, Width - (inset * 2));
        bool wider = width > _box.Width;
        _box.SetBounds(inset, Math.Max(0, (Height - height) / 2), width, height);

        // A box that just got wider keeps the scroll offset it needed while it was narrow, which
        // hid the start of a name that now fits whole: the rename field selects all its text
        // before a popup opened on a scaled display has grown it to size.
        if (wider && _box.IsHandleCreated)
        {
            int start = _box.SelectionStart;
            int length = _box.SelectionLength;
            _box.Select(0, 0);
            _box.ScrollToCaret();
            _box.Select(start, length);
        }
    }

    protected override void Press(EventArgs e)
    {
        FocusInput();
        base.Press(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.Prepare(g);
        g.Clear(BackColor);

        var bounds = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using GraphicsPath path = Theme.RoundedRectangle(bounds, Radius);

        using var fill = new SolidBrush(Theme.Surface);
        g.FillPath(fill, path);

        using var border = new Pen(_box.Focused ? Theme.Accent : Theme.Blend(Theme.TextMuted, Theme.Text, HoverAmount));
        g.DrawPath(border, path);
    }
}

/// <summary>Small square button carrying the settings gear.</summary>
internal sealed class GlyphButton : FlatControl
{
    public GlyphButton()
    {
        Radius = 8;
        DesignSize = new Size(30, 30);
        AccessibleRole = AccessibleRole.PushButton;
        // Every press opens or closes the panel; as a double click the second of two quick ones would be lost.
        SetStyle(ControlStyles.StandardDoubleClick, false);
        _turn = new Glide(this, "turn", Invalidate);
    }

    /// <summary>How far the gear is turned, in degrees.</summary>
    private readonly Glide _turn;

    private bool _turned;

    /// <summary>Two teeth on while the panel behind the gear is open, where it looks the same as at
    /// rest.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Turned
    {
        set
        {
            _turned = value;
            _turn.To(value ? 90 : 0, Motion.Gear);
        }
    }

    /// <summary>It gives a little under the finger and turns the rest of the way on release.</summary>
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (Pressed && !_turned)
        {
            _turn.To(16, Motion.Highlight);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _turn.To(_turned ? 90 : 0, Motion.Gear);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _turn.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.Prepare(g);
        g.Clear(BackColor);

        var bounds = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using GraphicsPath path = Theme.RoundedRectangle(bounds, Radius);

        // No fill in any state: the gear keeps the focus after a click, so a hover/focus fill
        // stayed behind once the panel closed and came and went with whatever took the focus
        // next. Hover and press show in the gear's own ink; keyboard focus keeps its ring.
        DrawFocusRing(g, path);

        var centre = new PointF(Width / 2f, Height / 2f);
        using GraphicsPath gear = EffectPainter.GearPath(centre, Math.Min(Width, Height) * 0.32f);
        if (_turn.Value % 90 != 0)
        {
            using var turned = new Matrix();
            turned.RotateAt(_turn.Value, centre);
            gear.Transform(turned);
        }

        using var ink = new SolidBrush(Pressed ? Theme.TextMuted : Theme.Blend(Theme.TextMuted, Theme.Text, HoverAmount));
        g.FillPath(ink, gear);
    }
}

/// <summary>A small on/off switch for the settings popup.</summary>
internal sealed class ToggleSwitch : FlatControl
{
    private bool _checked;

    public ToggleSwitch()
    {
        DesignSize = new Size(38, 22);
        AccessibleRole = AccessibleRole.CheckButton;

        // Otherwise the second of two quick clicks arrives as a double click and is lost.
        SetStyle(ControlStyles.StandardDoubleClick, false);
        _knob = new Glide(this, "knob", Invalidate);
    }

    /// <summary>Where the knob is: 0 off, 1 on.</summary>
    private readonly Glide _knob;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _knob.Dispose();
        }

        base.Dispose(disposing);
    }

    public event EventHandler? CheckedChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value)
            {
                return;
            }

            _checked = value;
            _knob.To(value ? 1 : 0, Motion.Move);
            Invalidate();
        }
    }

    /// <summary>Reports the on/off state, which a bare custom control does not expose.</summary>
    protected override AccessibleObject CreateAccessibilityInstance() => new SwitchAccessibleObject(this);

    private sealed class SwitchAccessibleObject : FlatAccessibleObject
    {
        public SwitchAccessibleObject(ToggleSwitch owner) : base(owner)
        {
        }

        public override AccessibleStates State =>
            base.State | (((ToggleSwitch)Owner!).Checked ? AccessibleStates.Checked : AccessibleStates.None);
    }

    protected override void Press(EventArgs e)
    {
        _checked = !_checked;
        _knob.To(_checked ? 1 : 0, Motion.Move);
        Invalidate();
        AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        CheckedChanged?.Invoke(this, EventArgs.Empty);
        base.Press(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.Prepare(g);
        g.Clear(BackColor);

        var bounds = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using GraphicsPath path = Theme.RoundedRectangle(bounds, Height / 2f);

        float at = _knob.Value;
        Color track = Theme.Blend(Theme.Neutral, Theme.Accent, at);
        using (var brush = new SolidBrush(Theme.Blend(track, Theme.Knob, 0.12 * HoverAmount)))
        {
            g.FillPath(brush, path);
        }

        DrawFocusRing(g, path);

        float inset = this.Scaled(3);
        float knob = Height - (inset * 2);
        using var knobBrush = new SolidBrush(Theme.Knob);

        // The knob stretches while it travels and is round again where it stops.
        float length = _knob.Moving ? knob * (1 + (0.35f * MathF.Sin(MathF.PI * at))) : knob;
        float x = inset + (at * (Width - length - (inset * 2)));
        using GraphicsPath knobPath = Theme.RoundedRectangle(new RectangleF(x, inset, length, knob), knob / 2f);
        g.FillPath(knobBrush, knobPath);
    }
}

/// <summary>A plain flat button with a text label, for actions that are not the primary switch.</summary>
internal sealed class PillButton : FlatControl
{
    public PillButton()
    {
        Radius = 9;
        ForeColor = Theme.Accent;
        AccessibleRole = AccessibleRole.PushButton;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Fill { get; set; } = Theme.AccentSoft;

    /// <summary>Solid accent fill with a contrasting label: the one action a panel leads with.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Primary
    {
        get => _primary;
        set
        {
            _primary = value;
            Fill = value ? Theme.Accent : Theme.AccentSoft;
            ForeColor = value ? Theme.OnAccent : Theme.Accent;
            Invalidate();
        }
    }

    private bool _primary;

    /// <summary>
    /// The fill is derived rather than read on every repaint, so it is the one thing that has to
    /// be moved over to the new theme by hand. The label follows from the palette translation.
    /// </summary>
    public override void ApplyTheme()
    {
        Fill = Theme.Retint(Fill);
        base.ApplyTheme();
    }

    private int? _fitPadding;

    /// <summary>
    /// Wide enough for its own label plus padding, so a longer translation is never clipped:
    /// the button has no ellipsis and no auto-size of its own.
    /// </summary>
    public void FitToText(int padding = 22)
    {
        // Measured and assigned outright rather than only grown: a button whose label is later
        // swapped for a shorter one (the preset editor's Create/Replace/Save button as its name
        // field is typed into) has to be able to shrink back, not just stay at its widest ever.
        // The padding is scaled because the measured text already is.
        _fitPadding = padding;
        Width = Theme.MeasuredWidth(Text, Font) + (this.Scaled(padding) * 2);
    }

    /// <summary>
    /// A button sized to its label keeps that size until something asks again, so a move to a
    /// display at another scale would leave it as wide as the text was.
    /// </summary>
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);

        if (_fitPadding is int padding)
        {
            FitToText(padding);
        }
    }

    /// <summary>The same for a window created straight onto a display at another scale, which
    /// sends no change notification at all.</summary>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        if (_fitPadding is int padding)
        {
            FitToText(padding);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.Prepare(g);
        g.Clear(BackColor);

        var bounds = new Rectangle(0, 0, Width, Height);
        using GraphicsPath path = Theme.RoundedRectangle(bounds, Radius);

        Color fill = !Enabled ? Theme.NeutralSoft : Theme.Blend(Fill, Theme.Contrast ? Theme.Background : Color.White, 0.12 * HoverAmount);
        using (var brush = new SolidBrush(Pressed ? Theme.Scale(fill, 0.92) : fill))
        {
            g.FillPath(brush, path);
        }

        DrawFocusRing(g, path);

        TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? ForeColor : Theme.Disabled,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

/// <summary>
/// Arms a <see cref="PillButton"/> on the first click, swapping it to a confirmation label for a
/// few seconds before a second click fires the real action: no separate confirmation dialog.
/// Settings' Reset and the preset editor's Delete share this one copy of the timer and text swap.
/// </summary>
internal sealed class ArmedButton : IDisposable
{
    private readonly PillButton _button;
    private string _idleText;
    private string _armedText;
    private readonly int? _fitPadding;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 3000 };
    private bool _armed;

    /// <param name="button">
    /// Already carrying its idle label and its own styling (fill, foreground, size): this only
    /// adds the arm/confirm behaviour on top.
    /// </param>
    /// <param name="fitPadding">
    /// Re-measures the button to whichever label is now showing, for a button sized to its own
    /// text rather than docked to fill a row; omit it for a docked button, which needs no refit.
    /// </param>
    public ArmedButton(PillButton button, string idleText, string armedText, int? fitPadding = null)
    {
        _button = button;
        _idleText = idleText;
        _armedText = armedText;
        _fitPadding = fitPadding;

        // Matches the idle-label width a caller that passes fitPadding would otherwise have to
        // fit itself right after construction.
        Refit();

        _button.Click += (_, _) => OnClick();
        _timer.Tick += (_, _) => Disarm();
    }

    /// <summary>Fired on the second click while still armed: the confirmed action itself.</summary>
    public event EventHandler? Confirmed;

    private void OnClick()
    {
        if (!_armed)
        {
            _armed = true;
            _button.Text = _armedText;
            Refit();
            _timer.Start();
            return;
        }

        Disarm();
        Confirmed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Back to the idle label: the timer expiring, a confirmed click, or a caller
    /// closing out from under it (a language switch, the popup itself closing) all take this
    /// path, so the button is never found already armed the next time it is seen.</summary>
    public void Disarm()
    {
        _armed = false;
        _button.Text = _idleText;
        Refit();
        _timer.Stop();
    }

    /// <summary>
    /// A language switch changes both labels out from under an already-constructed button: the
    /// idle and armed text passed to the constructor stop applying, so a caller that needs new
    /// wording after a switch has to give it here rather than only calling <see cref="Disarm"/>,
    /// which would just repaint the stale text it already holds.
    /// </summary>
    public void Relabel(string idleText, string armedText)
    {
        _idleText = idleText;
        _armedText = armedText;
        Disarm();
    }

    private void Refit()
    {
        if (_fitPadding is int padding)
        {
            _button.FitToText(padding);
        }
    }

    public void Dispose() => _timer.Dispose();
}

/// <summary>Small round × button, used as a panel's discard/close control.</summary>
internal sealed class DeleteButton : FlatControl
{
    public DeleteButton()
    {
        Radius = 6;
        DesignSize = new Size(22, 22);
        AccessibleRole = AccessibleRole.PushButton;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.Prepare(g);
        g.Clear(BackColor);

        var bounds = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using GraphicsPath path = Theme.RoundedRectangle(bounds, Radius);

        if (HoverAmount > 0)
        {
            Color fill = Theme.Blend(BackColor, Theme.NeutralSoft, HoverAmount);
            using var brush = new SolidBrush(Pressed ? Theme.Scale(fill, 0.92) : fill);
            g.FillPath(brush, path);
        }

        DrawFocusRing(g, path);

        using var pen = new Pen(Theme.Blend(Theme.TextMuted, Theme.Text, HoverAmount), this.ScaledF(1.5f))
            { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float m = Width * 0.28f;
        g.DrawLine(pen, m, m, Width - m, Height - m);
        g.DrawLine(pen, Width - m, m, m, Height - m);
    }
}

/// <summary>
/// Icon button for exporting or importing a custom preset as a <c>.json</c> file: a labelled
/// tray arrow rather than a text button, so the pair fits next to the name field instead of a
/// row of its own. The direction alone tells them apart, same as every other icon-only control
/// here, so callers are expected to give each one a tooltip and an <see cref="Control.AccessibleName"/>.
/// </summary>
internal sealed class TransferButton : FlatControl
{
    public TransferButton()
    {
        Radius = 6;
        DesignSize = new Size(26, 26);
        AccessibleRole = AccessibleRole.PushButton;
    }

    /// <summary>True for import: an arrow pointing up, out of the tray (a file coming into the
    /// app). False for export: an arrow pointing down, into the tray (the preset going out).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Import { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.Prepare(g);
        g.Clear(BackColor);

        var bounds = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using GraphicsPath path = Theme.RoundedRectangle(bounds, Radius);

        if (HoverAmount > 0)
        {
            Color fill = Theme.Blend(BackColor, Theme.NeutralSoft, HoverAmount);
            using var brush = new SolidBrush(Pressed ? Theme.Scale(fill, 0.92) : fill);
            g.FillPath(brush, path);
        }

        DrawFocusRing(g, path);

        using var pen = new Pen(Theme.Blend(Theme.TextMuted, Theme.Text, HoverAmount), this.ScaledF(1.5f))
            { StartCap = LineCap.Round, EndCap = LineCap.Round };

        float cx = Width / 2f;
        float shaftTop = Height * 0.22f;
        float shaftBottom = Height * 0.58f;
        float head = Width * 0.15f;
        float trayY = Height * 0.74f;
        float trayHalf = Width * 0.24f;

        (float from, float to) = Import ? (shaftBottom, shaftTop) : (shaftTop, shaftBottom);
        g.DrawLine(pen, cx, from, cx, to);
        g.DrawLine(pen, cx - head, to + (Import ? head : -head), cx, to);
        g.DrawLine(pen, cx + head, to + (Import ? head : -head), cx, to);

        g.DrawLine(pen, cx - trayHalf, trayY, cx + trayHalf, trayY);
    }
}
