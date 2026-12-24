using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>Round colour chips for the effects that run in a colour of your choosing.</summary>
internal sealed class ColourStrip : FlatControl
{
    private static readonly Color[] Palette =
    {
        Color.FromArgb(255, 255, 255),
        Color.FromArgb(255, 56, 56),
        Color.FromArgb(255, 146, 30),
        Color.FromArgb(255, 214, 40),
        Color.FromArgb(60, 210, 96),
        Color.FromArgb(40, 208, 208),
        Color.FromArgb(64, 124, 255),
        Color.FromArgb(198, 76, 236),
        Color.FromArgb(255, 40, 150),
    };

    private const int ChipAt96 = 24;

    /// <summary>How long after the picker closed a press on its chip still counts as closing it.</summary>
    private const int ReopenGuardMs = 250;
    private const int GapAt96 = 9;
    private const int InsetAt96 = 4;

    // The chips are laid out from the current dpi; the strip's own size comes from DesignSize.
    private int Chip => this.Scaled(ChipAt96);

    private int Gap => this.Scaled(GapAt96);

    private int Inset => this.Scaled(InsetAt96);

    private int _hoveredChip = -1;

    /// <summary>Which chip the keyboard is on, so the strip is not a dead tab stop.</summary>
    private int _focusedChip;

    public ColourStrip()
    {
        DesignSize = new Size(
            ((Palette.Length + 1) * (ChipAt96 + GapAt96)) - GapAt96 + (InsetAt96 * 2),
            ChipAt96 + (InsetAt96 * 2));
        AccessibleName = Strings.ColourAccessibleName;
        _ring = new Glide(this, "ring", Invalidate);
    }

    /// <summary>Where the ring around the chosen chip is on its way to another one, in chips.</summary>
    private readonly Glide _ring;

    private int ActiveChip
    {
        get
        {
            int index = Array.FindIndex(Palette, entry => Same(entry, Colour));
            return index >= 0 ? index : Palette.Length;
        }
    }

    /// <summary>Takes a colour the user picked, with the ring travelling to its chip.</summary>
    private void Take(Color colour)
    {
        if (!_ring.Moving)
        {
            _ring.Set(ActiveChip);
        }

        Colour = colour;
        _ring.To(ActiveChip, Motion.Move);
        Invalidate();
        ColourPicked?.Invoke(this, EventArgs.Empty);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _ring.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Left or Keys.Right or Keys.Home or Keys.End || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int last = Palette.Length; // the free-choice chip sits after the palette
        int moved = e.KeyCode switch
        {
            Keys.Left => _focusedChip - 1,
            Keys.Right => _focusedChip + 1,
            Keys.Home => 0,
            Keys.End => last,
            _ => _focusedChip,
        };

        if (moved != _focusedChip && moved >= 0 && moved <= last)
        {
            _focusedChip = moved;
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.Focus, _focusedChip);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        // Start on the chip that is actually selected, not always on the first one.
        int selected = Array.FindIndex(Palette, entry => Same(entry, Colour));
        _focusedChip = selected >= 0 ? selected : Palette.Length;
        base.OnGotFocus(e);
        AccessibilityNotifyClients(AccessibleEvents.Focus, _focusedChip);
    }

    public event EventHandler? ColourPicked;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Colour { get; set; } = Color.White;

    private Rectangle ChipAt(int index) => new(Inset + (index * (Chip + Gap)), Inset, Chip, Chip);

    /// <summary>What a screen reader calls each chip, in <see cref="Palette"/> order, the free
    /// choice last.</summary>
    private static readonly Func<string>[] ChipNames =
    {
        () => Strings.ColourWhite, () => Strings.ColourRed, () => Strings.ColourOrange,
        () => Strings.ColourYellow, () => Strings.ColourGreen, () => Strings.ColourCyan,
        () => Strings.ColourBlue, () => Strings.ColourPurple, () => Strings.ColourPink,
        () => Strings.ColourCustom,
    };

    internal static string ChipName(int index) => ChipNames[index]();

    protected override AccessibleObject CreateAccessibilityInstance() => new StripAccessibleObject(this);

    /// <summary>The strip as a list whose items are the chips, so moving along it with the arrow
    /// keys is announced chip by chip.</summary>
    private sealed class StripAccessibleObject : ControlAccessibleObject
    {
        private readonly ColourStrip _strip;

        public StripAccessibleObject(ColourStrip owner) : base(owner) => _strip = owner;

        public override AccessibleRole Role => AccessibleRole.List;

        public override int GetChildCount() => Palette.Length + 1;

        public override AccessibleObject? GetChild(int index) =>
            index >= 0 && index <= Palette.Length ? new ChipAccessibleObject(_strip, index, this) : null;

        public override AccessibleObject? GetFocused() =>
            _strip.Focused ? GetChild(_strip._focusedChip) : null;
    }

    private sealed class ChipAccessibleObject : AccessibleObject
    {
        private readonly ColourStrip _strip;
        private readonly int _index;
        private readonly AccessibleObject _parent;

        public ChipAccessibleObject(ColourStrip strip, int index, AccessibleObject parent)
        {
            _strip = strip;
            _index = index;
            _parent = parent;
        }

        public override string Name => ChipName(_index);

        public override AccessibleRole Role => AccessibleRole.ListItem;

        public override AccessibleObject Parent => _parent;

        public override Rectangle Bounds => _strip.RectangleToScreen(_strip.ChipAt(_index));

        public override AccessibleStates State
        {
            get
            {
                AccessibleStates state = AccessibleStates.Focusable | AccessibleStates.Selectable;
                if (_strip.Focused && _index == _strip._focusedChip)
                {
                    state |= AccessibleStates.Focused;
                }

                if (_index < Palette.Length && Same(Palette[_index], _strip.Colour))
                {
                    state |= AccessibleStates.Selected;
                }

                return state;
            }
        }

        public override void DoDefaultAction() => _strip.Choose(_index);
    }

    private int IndexAt(Point point)
    {
        for (int i = 0; i <= Palette.Length; i++)
        {
            if (Rectangle.Inflate(ChipAt(i), Inset / 2, Inset / 2).Contains(point))
            {
                return i;
            }
        }

        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int hovered = IndexAt(e.Location);
        if (hovered != _hoveredChip)
        {
            _hoveredChip = hovered;
            Cursor = hovered >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoveredChip = -1;
        Cursor = Cursors.Default;
        base.OnMouseLeave(e);
    }

    /// <summary>The colour picker this strip opened, while it is up.</summary>
    private ColourPickerPopup? _picker;

    /// <summary>When the picker last closed, <see cref="Environment.TickCount64"/>.</summary>
    private long _pickerClosedAt;

    /// <summary>
    /// The picker was up when the mouse went down on its chip, or had closed a moment before:
    /// pressing the chip takes the focus from the picker, and the picker closes on that: before
    /// or after the press itself is handled, depending on how Windows orders the two. Either way
    /// a second click on that chip means "close it", not "open another".
    /// </summary>
    private bool _closeOnClick;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _closeOnClick = IndexAt(e.Location) == Palette.Length &&
            (_picker is { IsDisposed: false } || Environment.TickCount64 - _pickerClosedAt < ReopenGuardMs);
        base.OnMouseDown(e);
    }

    /// <summary>A press that was dragged off and released elsewhere never clicks; the next one
    /// must not inherit it.</summary>
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _closeOnClick = false;
    }

    protected override void Press(EventArgs e)
    {
        base.Press(e);

        if (_closeOnClick)
        {
            _closeOnClick = false;
            _picker?.Close();
            return;
        }

        // The pointer picks the chip under it, the keyboard the one it stands on.
        Choose(e is MouseEventArgs mouse ? IndexAt(mouse.Location) : _focusedChip);
    }

#if REVIEW
    /// <summary>Surface tool only: the colour picker, as a click on the custom chip opens it.</summary>
    internal void OpenPickerForReview() => Choose(Palette.Length);

    /// <summary>Surface tool only: where the free-choice chip sits on screen.</summary>
    internal Rectangle CustomChipOnScreenForReview => RectangleToScreen(ChipAt(Palette.Length));
#endif

    /// <summary>Picks one chip, whether the mouse or the keyboard got there.</summary>
    private void Choose(int index)
    {
        if (index < 0 || index > Palette.Length)
        {
            return;
        }

        if (index < Palette.Length)
        {
            Take(Palette[index]);
            return;
        }

        _picker?.Close();
        var box = ChipAt(index);
        var popup = new ColourPickerPopup(Colour);
        popup.ColourChanged += (_, colour) => Take(colour);
        popup.FormClosed += (_, _) =>
        {
            if (_picker == popup)
            {
                _picker = null;
                _pickerClosedAt = Environment.TickCount64;
            }

            popup.Dispose();
        };
        _picker = popup;
        popup.Open(PointToScreen(new Point(box.X, box.Bottom + this.Scaled(6))), FindForm());
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.Prepare(g);
        g.Clear(BackColor);

        bool custom = !Array.Exists(Palette, entry => Same(entry, Colour));
        bool travelling = _ring.Moving;

        if (travelling)
        {
            // Under the chips, so it passes behind the ones on its way.
            RectangleF ringBox = ChipAt(0);
            ringBox.Offset(_ring.Value * (Chip + Gap), 0);
            using var ring = new Pen(Theme.Accent, this.ScaledF(2f));
            g.DrawEllipse(ring, RectangleF.Inflate(ringBox, this.Scaled(3), this.Scaled(3)));
        }

        for (int i = 0; i <= Palette.Length; i++)
        {
            Rectangle box = ChipAt(i);
            bool isCustomChip = i == Palette.Length;
            bool active = isCustomChip ? custom : Same(Palette[i], Colour);

            bool keyboard = Focused && ShowFocusCues && i == _focusedChip;

            if (i == _hoveredChip || (active && !travelling) || keyboard)
            {
                float width = this.ScaledF(keyboard && !active ? 1.6f : 2f);
                using var ring = new Pen(
                    active || keyboard ? Theme.Accent : Color.FromArgb(120, Theme.Accent), width);
                g.DrawEllipse(ring, Rectangle.Inflate(box, this.Scaled(3), this.Scaled(3)));
            }

            if (isCustomChip)
            {
                PaintCustomChip(g, box, custom ? Colour : Color.Empty);
            }
            else
            {
                using var brush = new SolidBrush(Palette[i]);
                g.FillEllipse(brush, box);
            }

            // Pale chips need a firmer outline, otherwise white vanishes on a light window.
            Color chip = isCustomChip ? Colour : Palette[i];
            double luminance = EffectPainter.Luminance(chip);
            using var outline = new Pen(Color.FromArgb(luminance > 0.75 ? 120 : 52, 0, 0, 0));
            g.DrawEllipse(outline, box);
        }
    }

    /// <summary>The free choice chip: a spectrum, or the picked colour once one is set.</summary>
    private static void PaintCustomChip(Graphics g, Rectangle box, Color picked)
    {
        if (picked != Color.Empty)
        {
            using var solid = new SolidBrush(picked);
            g.FillEllipse(solid, box);
            return;
        }

        using var brush = new LinearGradientBrush(box, Color.Red, Color.Red, LinearGradientMode.ForwardDiagonal)
        {
            InterpolationColors = new ColorBlend
            {
                Colors = new[]
                {
                    Color.FromArgb(255, 0, 0), Color.FromArgb(255, 220, 0), Color.FromArgb(0, 220, 90),
                    Color.FromArgb(0, 190, 255), Color.FromArgb(90, 80, 255), Color.FromArgb(230, 60, 220),
                },
                Positions = new[] { 0f, 0.2f, 0.4f, 0.6f, 0.8f, 1f },
            },
        };

        g.FillEllipse(brush, box);
    }

    private static bool Same(Color a, Color b) => a.R == b.R && a.G == b.G && a.B == b.B;
}

/// <summary>
/// A small, themed colour picker: a hue strip, a saturation/value square and a hex field.
/// Opens where <see cref="ColourStrip"/>'s custom chip is clicked.
/// </summary>
internal sealed class ColourPickerPopup : PopupForm
{
    private const int Pad = 14;
    private const int SvSize = 168;
    private const int HueHeight = 16;
    private const int Gap = 10;
    private const int SwatchSize = 30;

    // The hue strip is the same for every instance and every hue, so it is built once.
    private static readonly Bitmap HueStripBitmap = BuildHueStrip();

    private readonly TextField _hex;

    // Computed rather than stored: WinForms scales the window itself for the display it opens on,
    // and these are painted inside it: held as fixed 96 dpi rectangles they would leave the picker in
    // the top left corner of a window twice their size.
    private Rectangle SvRect => new(this.Scaled(Pad), this.Scaled(Pad), this.Scaled(SvSize), this.Scaled(SvSize));

    private Rectangle HueRect => new(
        this.Scaled(Pad), this.Scaled(Pad + SvSize + Gap), this.Scaled(SvSize), this.Scaled(HueHeight));

    private double _hue;
    private double _saturation;
    private double _value;

    /// <summary>Set once the popup is going away, so a last-moment Leave cannot apply anything.</summary>
    private bool _closing;
    private Bitmap? _svBitmap;
    private byte[]? _svBuffer;
    private bool _draggingSv;
    private bool _draggingHue;

    public ColourPickerPopup(Color initial)
    {
        (_hue, _saturation, _value) = Theme.ToHsv(initial);

        ForeColor = Theme.Text;
        Font = Theme.Ui;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        // The project's own field rather than a bare TextBox: the system border and the system
        // font were the one thing in this window that did not look like the rest of it, and in
        // dark mode that border reads as a light box around a dark field.
        _hex = new TextField
        {
            MaxLength = 7,
            Text = Hex(Current),
            AccessibleName = Strings.ColourHexAccessibleName,
        };
        _hex.Accepted += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                ApplyHex();
                e.SuppressKeyPress = true;
            }
        };
        _hex.Committed += (_, _) => ApplyHex();
        Controls.Add(_hex);
        _shake = new Glide(this, "refusal", PlaceHex, 1);

        Reflow();
        RebuildSvBitmap();
    }

    /// <summary>Sizes the window and places the hex field: both scale with the display, unlike
    /// <see cref="SvRect"/>/<see cref="HueRect"/>'s painted geometry only.</summary>
    private readonly Glide? _shake;

    /// <summary>Beside the swatch, two pixels above it, so the taller field ends up centred on it.
    /// While the field refuses a colour code it swings to the sides, less and less.</summary>
    private void PlaceHex()
    {
        double part = _shake is { Moving: true } ? _shake.Value : 1;
        int swing = (int)Math.Round(this.Scaled(5) * Math.Sin(part * Math.PI * 4) * (1 - part));
        _hex.Location = new Point(this.Scaled(Pad + SwatchSize + 10) + swing,
            this.Scaled(Pad + SvSize + Gap + HueHeight + Gap - 2));
    }

    private void Reflow()
    {
        ClientSize = new Size(
            this.Scaled(Pad + SvSize + Pad),
            this.Scaled(Pad + SvSize + Gap + HueHeight + Gap + SwatchSize + Pad));

        PlaceHex();
        _hex.Width = this.Scaled(SvSize - SwatchSize - 10);

        KeepOnScreen();
    }

    /// <summary>Dragged onto a display with a different scale: the size and the hex field's
    /// position were both computed for the one it came from.</summary>
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        BeginInvoke(() =>
        {
            if (!IsDisposed)
            {
                Reflow();
                Invalidate();
            }
        });
    }

    protected override void OnOpenedAtOtherScale()
    {
        Reflow();
        Invalidate();
    }

    public event EventHandler<Color>? ColourChanged;

    public Color Current => Theme.FromHsv(_hue, _saturation, _value);

    /// <summary>Opens at a screen position. Not modal: a click anywhere else closes it.</summary>
    public void Open(Point at, IWin32Window? owner)
    {
        Place(at, this.Scaled(6));

        if (owner == null)
        {
            Show();
        }
        else
        {
            Show(owner);
        }

        Activate();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        CloseAfterDeactivate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // The hex field applies its content when it loses focus, and closing does exactly that,
        // which would push the colour the user had just cancelled with Escape.
        _closing = true;
        base.OnFormClosing(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            Close();
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    private static Bitmap BuildHueStrip()
    {
        var bitmap = new Bitmap(SvSize, HueHeight, PixelFormat.Format24bppRgb);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, SvSize, HueHeight), ImageLockMode.WriteOnly,
            PixelFormat.Format24bppRgb);
        try
        {
            byte[] buffer = new byte[data.Stride * HueHeight];
            for (int x = 0; x < SvSize; x++)
            {
                Color c = Theme.FromHsv(x * 360.0 / SvSize, 1, 1);
                for (int y = 0; y < HueHeight; y++)
                {
                    int i = (y * data.Stride) + (x * 3);
                    buffer[i] = c.B;
                    buffer[i + 1] = c.G;
                    buffer[i + 2] = c.R;
                }
            }

            Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return bitmap;
    }

    /// <summary>
    /// Repainted whenever the hue changes, which is once per mouse-move for the whole length of a
    /// hue drag, so the bitmap and its row buffer are allocated once for the life of the popup
    /// and rewritten in place. Building a fresh 168x168 bitmap plus an 85 KB array per mouse-move
    /// is what made dragging the strip stutter. Raw pixel writes rather than SetPixel for the
    /// same reason.
    /// </summary>
    private void RebuildSvBitmap()
    {
        Bitmap bitmap = _svBitmap ??= new Bitmap(SvSize, SvSize, PixelFormat.Format24bppRgb);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, SvSize, SvSize), ImageLockMode.WriteOnly,
            PixelFormat.Format24bppRgb);
        try
        {
            byte[] buffer = _svBuffer ??= new byte[data.Stride * SvSize];
            for (int y = 0; y < SvSize; y++)
            {
                double v = 1.0 - (y / (double)(SvSize - 1));
                int rowOffset = y * data.Stride;
                for (int x = 0; x < SvSize; x++)
                {
                    double s = x / (double)(SvSize - 1);
                    Color c = Theme.FromHsv(_hue, s, v);
                    int i = rowOffset + (x * 3);
                    buffer[i] = c.B;
                    buffer[i + 1] = c.G;
                    buffer[i + 2] = c.R;
                }
            }

            Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private void ApplyHex()
    {
        if (_closing)
        {
            return;
        }

        if (Theme.TryParseHex(_hex.Text, out Color colour))
        {
            // Leaving the field untouched, or typing the colour already shown, changes nothing:
            // raising it anyway would send the same colour to the controller again.
            Color shown = Current;
            if (colour.R == shown.R && colour.G == shown.G && colour.B == shown.B)
            {
                _hex.Text = Hex(shown);
                return;
            }

            (_hue, _saturation, _value) = Theme.ToHsv(colour);
            RebuildSvBitmap();
            Invalidate();
            ColourChanged?.Invoke(this, colour);
        }
        else
        {
            _hex.Text = Hex(Current);
            _shake?.Set(0);
            _shake?.To(1, Motion.Refuse);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        bool left = e.Button == MouseButtons.Left;

        if (left && SvRect.Contains(e.Location))
        {
            _draggingSv = true;
            UpdateFromSv(e.Location);
        }
        else if (left && HueRect.Contains(e.Location))
        {
            _draggingHue = true;
            UpdateFromHue(e.Location);
        }

        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_draggingSv)
        {
            UpdateFromSv(e.Location);
        }
        else if (_draggingHue)
        {
            UpdateFromHue(e.Location);
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        EndDrag();
        base.OnMouseUp(e);
    }

    /// <summary>A drag also ends when the window loses the mouse without a button release;
    /// otherwise a later hover would keep changing the colour.</summary>
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        EndDrag();
        base.OnMouseCaptureChanged(e);
    }

    private void EndDrag()
    {
        if (!_draggingSv && !_draggingHue)
        {
            return;
        }

        _draggingSv = false;
        _draggingHue = false;

        // Escape in the middle of a drag closes the picker, which cancels the colour.
        if (!_closing)
        {
            ColourChanged?.Invoke(this, Current);
        }
    }

    private void UpdateFromSv(Point at)
    {
        _saturation = Math.Clamp((at.X - SvRect.X) / (double)(SvRect.Width - 1), 0, 1);
        _value = 1.0 - Math.Clamp((at.Y - SvRect.Y) / (double)(SvRect.Height - 1), 0, 1);
        _hex.Text = Hex(Current);
        Invalidate();
    }

    private void UpdateFromHue(Point at)
    {
        _hue = Math.Clamp((at.X - HueRect.X) / (double)(HueRect.Width - 1), 0, 1) * 360.0;
        RebuildSvBitmap();
        _hex.Text = Hex(Current);
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _svBitmap?.Dispose();
            _shake?.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.Prepare(g);
        g.Clear(Theme.Surface);

        if (_svBitmap != null)
        {
            g.DrawImage(_svBitmap, SvRect);
        }

        var svMarker = new Point(
            SvRect.X + (int)(_saturation * (SvRect.Width - 1)),
            SvRect.Y + (int)((1 - _value) * (SvRect.Height - 1)));
        PaintRing(g, svMarker, this.Scaled(6), Current, this);

        g.DrawImage(HueStripBitmap, HueRect);
        int hueX = HueRect.X + (int)(_hue / 360.0 * (HueRect.Width - 1));
        int hueOverhang = this.Scaled(2);
        int outlineOffset = this.Scaled(1);
        using (var huePen = new Pen(Color.White, this.ScaledF(2f)))
        {
            g.DrawLine(huePen, hueX, HueRect.Y - hueOverhang, hueX, HueRect.Bottom + hueOverhang);
        }
        using (var hueOutline = new Pen(Color.FromArgb(90, 0, 0, 0), this.ScaledF(1f)))
        {
            g.DrawLine(hueOutline, hueX - outlineOffset, HueRect.Y - hueOverhang, hueX - outlineOffset, HueRect.Bottom + hueOverhang);
            g.DrawLine(hueOutline, hueX + outlineOffset, HueRect.Y - hueOverhang, hueX + outlineOffset, HueRect.Bottom + hueOverhang);
        }

        var swatch = new Rectangle(this.Scaled(Pad), HueRect.Bottom + this.Scaled(Gap),
            this.Scaled(SwatchSize), this.Scaled(SwatchSize));
        using (GraphicsPath swatchPath = Theme.RoundedRectangle(swatch, this.Scaled(6)))
        using (var swatchBrush = new SolidBrush(Current))
        {
            g.FillPath(swatchBrush, swatchPath);
            using var outline = new Pen(Theme.Border);
            g.DrawPath(outline, swatchPath);
        }
    }

    private static void PaintRing(Graphics g, Point at, int radius, Color fill, Control control)
    {
        var box = new Rectangle(at.X - radius, at.Y - radius, radius * 2, radius * 2);
        using (var brush = new SolidBrush(fill))
        {
            g.FillEllipse(brush, box);
        }

        int outlineGrow = Math.Max(1, control.Scaled(1));
        using var white = new Pen(Color.White, control.ScaledF(2f));
        g.DrawEllipse(white, box);
        using var black = new Pen(Color.FromArgb(140, 0, 0, 0), control.ScaledF(1f));
        g.DrawEllipse(black, Rectangle.Inflate(box, outlineGrow, outlineGrow));
    }
}
