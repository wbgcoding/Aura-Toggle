using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// The main switch. While the lighting is on it animates the effect that is running, so the
/// button itself is the status display.
/// </summary>
internal sealed class EffectButton : FlatControl
{
    private readonly FrameClock _frames;

    /// <summary>How far the effect has run. Counted from frame to frame, so it stands still while
    /// nothing is animated and carries on from the picture last painted.</summary>
    private double _seconds;
    private double _lastFrame;
    private readonly EffectSurface _surface = new();

    /// <summary>How far the label's shadow spreads and how far it sits below the letters, at
    /// 96 dpi, and how dark it gets at its densest.</summary>
    private const int ShadowBlurAt96 = 2;
    private const int ShadowDropAt96 = 1;
    private const float ShadowStrength = 0.75f;

    /// <summary>Gap between letters of the ON/OFF label, at 96 dpi: GDI+ has no letter-spacing
    /// of its own, so this is added by hand between characters drawn one at a time.</summary>
    private const int LetterSpacingAt96 = 4;

    private const TextFormatFlags LabelFlags =
        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

    /// <summary>The label these measurements belong to: <see cref="MeasureLabel"/>.</summary>
    private string _labelSource = "";
    private int _labelSpacing = -1;
    private string[] _labelChars = Array.Empty<string>();
    private int[] _labelWidths = Array.Empty<int>();
    private int _labelWidth;
    private int _labelHeight;

    /// <summary>The label's shadow as a finished picture, and the colour it was made for:
    /// <see cref="RenderShadow"/>. Built once per text, font and colour, so a frame costs one
    /// image draw for it instead of a text call per letter per shadow pass.</summary>
    private Bitmap? _shadowImage;
    private Color _shadowColour;
    private int _shadowPad;

    private bool _on;
    private byte _mode;
    private Color _colour = Color.White;
    private bool _busy;
    private bool _paused;
    private bool _animate = true;

    /// <summary>The bold variant of <see cref="Control.Font"/>, rebuilt only when that changes,
    /// which happens on every repaint's font lookup otherwise, 60 times a second while animating.</summary>
    private Font? _boldFont;

    // Shared rather than allocated per call: painting only ever happens on the UI thread, each
    // call sets the colour and uses the brush immediately, and this paints at up to 60 fps.
    private readonly SolidBrush _fillBrush = new(Color.Black);
    private GraphicsPath? _path;
    private Size _pathSize;
    private int _pathRadius;

    public EffectButton()
    {
        Radius = 16;
        AccessibleRole = AccessibleRole.CheckButton;

        // Otherwise the second of two quick clicks arrives as a double click and is lost.
        SetStyle(ControlStyles.StandardDoubleClick, false);
        _frames = new FrameClock(this, OnFrame);
        _fade = new Glide(this, "picture", Invalidate, 1);
        _light = new Glide(this, "light", Invalidate);
    }

    /// <summary>How far one effect has come through the one before it, and the row of pixels that was
    /// on show when it started: taken in the middle of an earlier change, that is the mixture of
    /// then, so nothing jumps.</summary>
    private readonly Glide _fade;
    private int[] _rowBefore = Array.Empty<int>();
    private int[] _row = Array.Empty<int>();

    /// <summary>How far the light has spread from the middle: 0 off, 1 on. Turned round halfway it
    /// goes back from there.</summary>
    private readonly Glide _light;

    /// <summary>The state word that is on its way out.</summary>
    private Bitmap? _wordBefore;

    /// <summary>Nothing fades in before there is a first picture to fade from.</summary>
    private bool _painted;

    /// <summary>The effect the light shows, kept while it goes out.</summary>
    private byte _litMode;
    private Color _litColour = Color.White;

    private void OnFrame()
    {
        double now = _frames.At;
        if (_lastFrame > 0)
        {
            _seconds += Math.Clamp((now - _lastFrame) / 1000, 0, 0.1);
        }

        _lastFrame = now;

        // Painted here rather than whenever the queue runs empty: a busy moment would push the
        // picture past the screen refresh it was made for.
        Invalidate();
        Update();
    }

    /// <summary>The button is a switch: a screen reader should hear "checked" while the lighting is on.</summary>
    protected override AccessibleObject CreateAccessibilityInstance() => new ButtonAccessibleObject(this);

    private sealed class ButtonAccessibleObject : FlatAccessibleObject
    {
        public ButtonAccessibleObject(EffectButton owner) : base(owner)
        {
        }

        public override AccessibleStates State =>
            base.State | (((EffectButton)Owner!)._on ? AccessibleStates.Checked : AccessibleStates.None);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Busy
    {
        get => _busy;
        set
        {
            _busy = value;
            UpdateAnimation();
        }
    }

    /// <summary>
    /// What the button is animating right now, for the layout review to report. A custom preset
    /// has no single effect of its own, so this is the one place the choice it makes (the effect
    /// most of its channels run) can be read back instead of judged from a moving picture.
    /// </summary>
    internal (byte Mode, Color Colour) Showing => (_mode, _colour);

#if REVIEW
    /// <summary>Surface tool only: the row of pixels behind every picture the button paints.</summary>
    internal static Action<int[]>? PaintedForReview { get; set; }
#endif

    /// <param name="fade">Whether another effect fades over from the one before.</param>
    public void Show(bool on, byte mode, Color colour, bool fade = true)
    {
        bool changed = _on != on;
        bool moves = _painted && Visible && Enabled && Width > 0 && Height > 0 && Motion.Allowed;
        if (on && _on && _mode != mode && !fade)
        {
            _fade.Set(1);
        }
        else if (on && _on && _mode != mode && moves)
        {
            _rowBefore = LitRow().ToArray();
            _fade.Set(0);
            _fade.To(1, Motion.Picture);
        }

        if (changed && moves)
        {
            _wordBefore?.Dispose();
            _wordBefore = _wordImage;
            _wordImage = null;
            _light.To(on ? 1 : 0, Motion.Light);
        }
        else if (changed)
        {
            _light.Set(on ? 1 : 0);
        }

        if (on)
        {
            _litMode = mode;
            _litColour = colour;
        }

        _on = on;
        _mode = mode;
        _colour = colour;
        UpdateAnimation();

        if (changed)
        {
            AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        }
    }

    /// <summary>Turns the animation off entirely, from the settings.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Animate
    {
        get => _animate;
        set
        {
            _animate = value;
            UpdateAnimation();
        }
    }

    /// <summary>Stops the animation while the window is minimised.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            UpdateAnimation();
        }
    }

    /// <summary>Stops the animation while nothing of the button can be seen: see
    /// <see cref="OcclusionWatch"/>.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Covered
    {
        get => _covered;
        set
        {
            if (_covered != value)
            {
                _covered = value;
                UpdateAnimation();
            }
        }
    }

    private bool _covered;

    /// <summary>
    /// Animating an unlit board would be a lie, and it would burn cycles for nothing. A static
    /// colour has no time component either (<see cref="EffectPainter.Render"/> fills it flat), so
    /// it needs no timer; hover, press and focus repaint through their own invalidations.
    /// </summary>
    /// <remarks>
    /// The effect's clock stops with the frames. The last frame painted is what Windows shows
    /// when the window comes back into view, and a clock that kept running would make the first
    /// new frame jump ahead of it by however long the window was hidden.
    /// </remarks>
    private void UpdateAnimation()
    {
        bool running = _on && _animate && Visible && Enabled && !_busy && !_paused && !_covered &&
            _mode != AuraState.ModeStatic;
        if (running && !_frames.Enabled)
        {
            _lastFrame = 0;
        }

        _frames.Enabled = running;
        Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        UpdateAnimation();
        base.OnVisibleChanged(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        UpdateAnimation();
        base.OnEnabledChanged(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _frames.Dispose();
            _surface.Dispose();
            _boldFont?.Dispose();
            _shadowImage?.Dispose();
            _wordImage?.Dispose();
            _fade.Dispose();
            _light.Dispose();
            _wordBefore?.Dispose();
            _fillBrush.Dispose();
            _path?.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>WinForms hands this a freshly scaled <see cref="Control.Font"/> on a display-scale
    /// change, so the bold variant built from the previous one has to go with it.</summary>
    protected override void OnFontChanged(EventArgs e)
    {
        _boldFont?.Dispose();
        _boldFont = null;

        // The cached label widths were measured with the font that just went: a display-scale
        // change would otherwise keep drawing the state word at the old size's spacing.
        _labelSpacing = -1;

        base.OnFontChanged(e);
    }

#if REVIEW
    /// <summary>Called after every paint with how long it took, for <c>-review perf</c>.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Action<double>? PaintTimedForReview { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        long started = Stopwatch.GetTimestamp();
        PaintButton(e);
        PaintTimedForReview?.Invoke(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
#else
    protected override void OnPaint(PaintEventArgs e) => PaintButton(e);
#endif

    private void PaintButton(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        PaintBody(g);
        DrawFocusRing(g, Outline(new Rectangle(0, 0, Width, Height)));
        DrawTrackedLabel(g);
        _painted = true;
    }

    /// <summary>Everything but the focus ring and the state word.</summary>
    private void PaintBody(Graphics g)
    {
        Theme.Prepare(g);
        g.Clear(BackColor);

        var bounds = new Rectangle(0, 0, Width, Height);
        GraphicsPath path = Outline(bounds);

        Color fill = !Enabled
            ? Theme.NeutralSoft
            : Theme.Blend(Theme.Neutral, Theme.Knob, 0.12 * HoverAmount);

        fill = Pressed ? Theme.Scale(fill, 0.9) : fill;

        // Blended rather than washed over: a second fill of the same path would blend into
        // its anti-aliased edge again and leave a dark rim.
        fill = _busy ? Theme.Blend(fill, BackColor, 110 / 255.0) : fill;

        float light = Enabled ? _light.Value : 0;
        if (light > 0)
        {
            Span<int> row = WashedRow();
#if REVIEW
            PaintedForReview?.Invoke(row.ToArray());
#endif
            _surface.Paint(g, path, bounds, row, light, fill);
        }
        else
        {
            _fillBrush.Color = fill;
            g.FillPath(_fillBrush, path);
        }
    }

    /// <summary>One row of the effect as it is right now, on its way from the one before it.</summary>
    private Span<int> LitRow()
    {
        if (_row.Length != Width)
        {
            _row = new int[Width];
        }

        EffectPainter.FillRow(_row, _litMode, _litColour, _seconds, _animate);
        if (_fade.Moving && _rowBefore.Length == _row.Length)
        {
            int part = (int)(_fade.Value * 256);
            for (int x = 0; x < _row.Length; x++)
            {
                _row[x] = EffectSurface.Mixed(_rowBefore[x], _row[x], part);
            }
        }

        return _row;
    }

    /// <summary>The row under a dark wash, which keeps the label readable over bright and pale
    /// effects alike, and dimmed towards the window while the button is busy.</summary>
    private Span<int> WashedRow()
    {
        Span<int> row = LitRow();
        int wash = Pressed ? 104 : (int)(74 - (22 * HoverAmount));
        int black = Color.Black.ToArgb();
        int back = BackColor.ToArgb();
        for (int x = 0; x < row.Length; x++)
        {
            row[x] = EffectSurface.Mixed(row[x], black, wash);
            if (_busy)
            {
                row[x] = EffectSurface.Mixed(row[x], back, 110);
            }
        }

        return row;
    }

    private static void DrawFaded(Graphics g, Bitmap picture, int x, int y, float opacity)
    {
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = Math.Clamp(opacity, 0, 1) });
        g.DrawImage(picture, new Rectangle(x, y, picture.Width, picture.Height),
            0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel, attributes);
    }

    /// <summary>The rounded outline, kept while the size and corner stay the same: the button
    /// paints it on every frame of an animation.</summary>
    private GraphicsPath Outline(Rectangle bounds)
    {
        int radius = Radius;
        if (_path == null || _pathSize != bounds.Size || _pathRadius != radius)
        {
            _path?.Dispose();
            _path = Theme.RoundedRectangle(bounds, radius);
            _pathSize = bounds.Size;
            _pathRadius = radius;
        }

        return _path;
    }

    /// <summary>
    /// The state word in wide upper case, drawn one letter at a time with a fixed gap between
    /// them: GDI+ has no letter-spacing to ask for. Upper case is applied here, at paint time
    /// only: <see cref="Control.Text"/> itself stays "On"/"Off" (or "An"/"Aus").
    /// </summary>
    private void DrawTrackedLabel(Graphics g)
    {
        if (Text.Length == 0)
        {
            return;
        }

        _boldFont ??= new Font(Font, FontStyle.Bold);
        int spacing = this.Scaled(LetterSpacingAt96);

        if (_labelSource != Text || _labelSpacing != spacing)
        {
            MeasureLabel(g, spacing);
        }

        // A soft shadow keeps the label legible even over the brightest frame of an effect.
        // White over an effect, whose dark wash is made for it, in every theme.
        Color colour = !Enabled ? Theme.Disabled : _on ? Color.White : Theme.Knob;
        if (_shadowImage == null || _wordImage == null || _shadowColour != colour)
        {
            RenderShadow(colour);
        }

        if (_light.Moving)
        {
            // One after the other in the same place: the old word is gone before the new one comes.
            float light = _light.Value;
            (Bitmap? off, Bitmap? on) = _on ? (_wordBefore, _wordImage) : (_wordImage, _wordBefore);
            DrawWord(g, off, 1 - (light / 0.4f));
            DrawWord(g, on, (light - 0.4f) / 0.6f);
            return;
        }

        int baseX = (Width - _labelWidth) / 2;
        int baseY = (Height - _labelHeight) / 2;
        g.DrawImageUnscaled(_shadowImage!, baseX - _shadowPad, baseY - _shadowPad);

        // The letters themselves go straight to the screen with ClearType, as sharp as any other
        // text in the window; only their shadow comes from the picture.
        int x = baseX;
        for (int i = 0; i < _labelChars.Length; i++)
        {
            TextRenderer.DrawText(g, _labelChars[i], _boldFont, new Point(x, baseY), colour, LabelFlags);
            x += _labelWidths[i] + spacing;
        }
    }

    private void DrawWord(Graphics g, Bitmap? word, float opacity)
    {
        if (word != null && opacity > 0)
        {
            DrawFaded(g, word, (Width - word.Width) / 2, (Height - word.Height) / 2, opacity);
        }
    }

    /// <summary>The letters on their shadow as one picture, for the moment the word is moving:
    /// GDI text can be neither faded nor placed on part of a pixel.</summary>
    private Bitmap? _wordImage;

    /// <summary>
    /// Draws the label's shadow into <see cref="_shadowImage"/>. GDI text ignores alpha, so the
    /// letters go white on black into a scratch bitmap first and their brightness becomes the
    /// coverage the shadow is blurred from, then dropped a pixel. Offset copies of the text in a
    /// translucent black came out as a hard dark outline instead.
    /// </summary>
    private void RenderShadow(Color colour)
    {
        int blur = Math.Max(1, this.Scaled(ShadowBlurAt96));
        int drop = this.Scaled(ShadowDropAt96);
        int pad = (blur * 2) + drop;
        int width = _labelWidth + (pad * 2);
        int height = _labelHeight + (pad * 2);

        var coverage = new float[width * height];
        using (var scratch = new Bitmap(width, height, PixelFormat.Format32bppRgb))
        {
            using (Graphics sg = Graphics.FromImage(scratch))
            {
                sg.Clear(Color.Black);

                // Grey-scale smoothing, named outright: left to the system default the outline comes
                // out jagged wherever font smoothing is off, and the blur keeps every step of it.
                sg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                int x = pad;
                for (int i = 0; i < _labelChars.Length; i++)
                {
                    TextRenderer.DrawText(sg, _labelChars[i], _boldFont, new Point(x, pad), Color.White, LabelFlags);
                    x += _labelWidths[i] + _labelSpacing;
                }
            }

            int[] pixels = ReadPixels(scratch);
            for (int i = 0; i < pixels.Length; i++)
            {
                int p = pixels[i];
                coverage[i] = (((p >> 16) & 0xFF) + ((p >> 8) & 0xFF) + (p & 0xFF)) / (3f * 255f);
            }
        }

        // Two box passes come close enough to a gaussian for a shadow.
        float[] shadow = BoxBlur(BoxBlur(coverage, width, height, blur), width, height, blur);

        // The muted label of a disabled button sits on a pale grey, where a full-strength shadow
        // reads as a smudge rather than depth.
        float strength = Enabled ? ShadowStrength : ShadowStrength * 0.35f;

        var output = new int[width * height];
        var word = new int[width * height];
        for (int py = 0; py < height; py++)
        {
            for (int px = 0; px < width; px++)
            {
                int above = py - drop;

                // Blurring thins the shadow out, so it is doubled before the cap. Black, so in
                // premultiplied form only its alpha is ever set.
                float s = above >= 0 ? Math.Min(1f, shadow[(above * width) + px] * 2f) * strength : 0f;
                output[(py * width) + px] = (int)Math.Round(s * 255) << 24;

                float c = coverage[(py * width) + px];
                word[(py * width) + px] = ((int)Math.Round((c + (s * (1 - c))) * 255) << 24) |
                    ((int)(colour.R * c) << 16) | ((int)(colour.G * c) << 8) | (int)(colour.B * c);
            }
        }

        _shadowImage?.Dispose();
        _shadowImage = Picture(output, width, height);
        _wordImage?.Dispose();
        _wordImage = Picture(word, width, height);

        _shadowColour = colour;
        _shadowPad = pad;
    }

    private static Bitmap Picture(int[] pixels, int width, int height)
    {
        var picture = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        BitmapData data = picture.LockBits(new Rectangle(0, 0, width, height),
            ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            for (int row = 0; row < height; row++)
            {
                Marshal.Copy(pixels, row * width, data.Scan0 + (row * data.Stride), width);
            }
        }
        finally
        {
            picture.UnlockBits(data);
        }

        return picture;
    }

    private static int[] ReadPixels(Bitmap bitmap)
    {
        int width = bitmap.Width;
        int height = bitmap.Height;
        var pixels = new int[width * height];
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (int row = 0; row < height; row++)
            {
                Marshal.Copy(data.Scan0 + (row * data.Stride), pixels, row * width, width);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return pixels;
    }

    /// <summary>One horizontal and one vertical box pass of <paramref name="radius"/>.</summary>
    private static float[] BoxBlur(float[] source, int width, int height, int radius)
    {
        var across = new float[source.Length];
        var result = new float[source.Length];
        float scale = 1f / ((radius * 2) + 1);

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float sum = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    sum += source[(y * width) + Math.Clamp(x + k, 0, width - 1)];
                }

                across[(y * width) + x] = sum * scale;
            }
        }

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float sum = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    sum += across[(Math.Clamp(y + k, 0, height - 1) * width) + x];
                }

                result[(y * width) + x] = sum * scale;
            }
        }

        return result;
    }

    /// <summary>
    /// Works the label out once for a given text, font and letter gap. At 60 fps the state word is
    /// the same three characters on every frame, and each one would otherwise cost a
    /// <see cref="TextRenderer.MeasureText(Graphics, string, Font, Size, TextFormatFlags)"/> (a
    /// GDI call) plus a string per character, work this cache turns into nothing.
    /// </summary>
    private void MeasureLabel(Graphics g, int spacing)
    {
        string label = Text.ToUpperInvariant();

        _labelChars = new string[label.Length];
        _labelWidths = new int[label.Length];
        _labelWidth = 0;
        _labelHeight = 0;

        for (int i = 0; i < label.Length; i++)
        {
            _labelChars[i] = label[i].ToString();
            Size measured = TextRenderer.MeasureText(g, _labelChars[i], _boldFont,
                new Size(int.MaxValue, int.MaxValue), LabelFlags);
            _labelWidths[i] = measured.Width;
            _labelWidth += measured.Width + (i > 0 ? spacing : 0);
            _labelHeight = Math.Max(_labelHeight, measured.Height);
        }

        _labelSource = Text;
        _labelSpacing = spacing;

        // The finished picture belongs to the old text, font or gap.
        _shadowImage?.Dispose();
        _shadowImage = null;
        _wordImage?.Dispose();
        _wordImage = null;
    }
}
