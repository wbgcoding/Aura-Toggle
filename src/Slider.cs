using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// A slim slider. Used for the brightness the effect colour is scaled to before it is sent:
/// the controller has no brightness of its own.
/// </summary>
internal sealed class Slider : FlatControl
{
    private const int TrackHeightAt96 = 6;
    private const int KnobAt96 = 16;

    /// <summary>Room beside the knob at either end of the track: its hover outline and its focus
    /// ring reach past it and were cut off at the edge of the control.</summary>
    private const int KnobRoomAt96 = 4;

    // The control's own height grows with the display; what is painted inside it does not, unless
    // it is taken from the current dpi like this.
    private int TrackHeight => this.Scaled(TrackHeightAt96);

    private int Knob => this.Scaled(KnobAt96);

    private readonly EffectSurface _surface = new();
    private readonly System.Windows.Forms.Timer _commit = new() { Interval = 250 };

    private int _value = 100;
    private bool _dragging;

    /// <summary>The value the drag started from, so a click that lands back on it commits nothing.</summary>
    private int _pressedAt;

    public Slider()
    {
        DesignHeight = 24;
        AccessibleRole = AccessibleRole.Slider;

        // Arrow keys would otherwise fire one switch at the controller per keypress, and
        // ToggleForm drops every request that arrives while the previous one is still running,
        // so the value the user stopped on could be the one that never got sent.
        _commit.Tick += (_, _) =>
        {
            _commit.Stop();
            ValueCommitted?.Invoke(this, EventArgs.Empty);
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _commit.Dispose();
            _surface.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>Raised while the knob moves, for a live read-out.</summary>
    public event EventHandler? ValueChanged;

    /// <summary>
    /// Raised once the knob is let go. Applying only here keeps a drag from firing a switch
    /// at the controller for every mouse move.
    /// </summary>
    public event EventHandler? ValueCommitted;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Minimum { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum { get; set; } = 100;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            int clamped = Math.Clamp(value, Minimum, Maximum);
            if (clamped == _value)
            {
                return;
            }

            _value = clamped;
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>A bare custom control has no value to read out; this one is a percentage.</summary>
    protected override AccessibleObject CreateAccessibilityInstance() => new SliderAccessibleObject(this);

    private sealed class SliderAccessibleObject : ControlAccessibleObject
    {
        public SliderAccessibleObject(Slider owner) : base(owner)
        {
        }

        public override string? Value
        {
            get => string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.BrightnessValue, ((Slider)Owner!).Value);
            set { }
        }
    }

    /// <summary>True while the user is still at it: a drag, or keys and wheel not yet settled.</summary>
    internal bool Adjusting => _dragging || _commit.Enabled;

    private Rectangle TrackRect
    {
        get
        {
            int inset = (Knob / 2) + this.Scaled(KnobRoomAt96);
            return new Rectangle(inset, (Height - TrackHeight) / 2, Math.Max(1, Width - (inset * 2)), TrackHeight);
        }
    }

    private float KnobCentre
    {
        get
        {
            Rectangle track = TrackRect;
            double span = Math.Max(1, Maximum - Minimum);
            return track.X + (float)((_value - Minimum) / span * track.Width);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _dragging = true;
            _pressedAt = _value;
            SetFromPoint(e.X);
        }

        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
        {
            SetFromPoint(e.X);
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        EndDrag();
        base.OnMouseUp(e);
    }

    /// <summary>A drag also ends when the slider loses the mouse without a button release, as
    /// when it is disabled mid-drag; otherwise a later hover would keep moving it.</summary>
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        EndDrag();
        base.OnMouseCaptureChanged(e);
    }

    private void EndDrag()
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;

        // A drag that ends where it started (or a plain click on the knob) has nothing to
        // send, and every commit costs a full pass over the controller.
        if (_value != _pressedAt)
        {
            ValueCommitted?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End
            or Keys.PageUp or Keys.PageDown || base.IsInputKey(keyData);

    /// <summary>Wheel movement not yet worth a whole notch: precision touchpads report small deltas.</summary>
    private int _wheelRemainder;

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int before = _value;
        _wheelRemainder += e.Delta;
        int notches = _wheelRemainder / 120;
        _wheelRemainder -= notches * 120;
        Value = _value + (notches * 5);

        if (_value != before)
        {
            Debounce();
        }

        // Otherwise Windows hands the turn on to a scrolling panel around the slider as well.
        if (e is HandledMouseEventArgs handled)
        {
            handled.Handled = true;
        }

        base.OnMouseWheel(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int before = _value;
        Value = e.KeyCode switch
        {
            Keys.Left or Keys.Down => _value - 5,
            Keys.Right or Keys.Up => _value + 5,
            Keys.PageDown => _value - 20,
            Keys.PageUp => _value + 20,
            Keys.Home => Minimum,
            Keys.End => Maximum,
            _ => _value,
        };

        if (_value != before)
        {
            Debounce();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

#if REVIEW
    /// <summary>Surface tool only: a key press, as the keyboard gives it.</summary>
    internal void PressKeyForReview(Keys key) => OnKeyDown(new KeyEventArgs(key));
#endif

    /// <summary>Waits for the keys or the wheel to settle before touching the hardware.</summary>
    private void Debounce()
    {
        _commit.Stop();
        _commit.Start();
    }

    private void SetFromPoint(int x)
    {
        Rectangle track = TrackRect;
        double fraction = Math.Clamp((x - track.X) / (double)track.Width, 0, 1);
        Value = Minimum + (int)Math.Round(fraction * (Maximum - Minimum));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.Prepare(g);
        g.Clear(BackColor);

        Rectangle track = TrackRect;
        float centre = KnobCentre;

        // Track and filled part go into one buffer and are masked through the track shape once.
        // Filling the progress path straight over the track blended into the same rounded left
        // cap a second time and left it smudged.
        _surface.Paint(g, track, TrackHeight / 2f, buffer =>
        {
            using (var rest = new SolidBrush(Theme.NeutralSoft))
            {
                buffer.FillRectangle(rest, 0, 0, track.Width, track.Height);
            }

            using var done = new SolidBrush(Enabled ? Theme.Accent : Theme.Neutral);
            buffer.FillRectangle(done, 0, 0, Math.Max(1, centre - track.X), track.Height);
        });

        var knob = new RectangleF(centre - (Knob / 2f), (Height - Knob) / 2f, Knob, Knob);
        using (var brush = new SolidBrush(Theme.Knob))
        {
            g.FillEllipse(brush, knob);
        }

        using (var outline = new Pen(_dragging ? Theme.Accent : Theme.Blend(Theme.Border, Theme.Accent, HoverAmount), this.ScaledF(1.4f)))
        {
            g.DrawEllipse(outline, knob);
        }

        if (Focused && ShowFocusCues)
        {
            float ringGrow = this.ScaledF(2f);
            using var ring = new Pen(Theme.Accent, ringGrow);
            g.DrawEllipse(ring, RectangleF.Inflate(knob, ringGrow, ringGrow));
        }

        base.OnPaint(e);
    }
}
