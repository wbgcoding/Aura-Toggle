using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace AuraToggle;

/// <summary>
/// Draws what an effect looks like. The same code paints the animated toggle button and the
/// small icons in the effect list, so a list entry always previews the real thing.
/// </summary>
internal static class EffectPainter
{
    private static readonly Color[] SpectrumStops =
    {
        Color.FromArgb(255, 0, 0), Color.FromArgb(255, 200, 0), Color.FromArgb(120, 255, 0),
        Color.FromArgb(0, 255, 140), Color.FromArgb(0, 200, 255), Color.FromArgb(60, 90, 255),
        Color.FromArgb(190, 60, 255), Color.FromArgb(255, 0, 160), Color.FromArgb(255, 0, 0),
    };

    /// <summary>The spectrum once round, finer than any button is wide: a pixel looks its colour up
    /// instead of having it blended again on every frame.</summary>
    private static readonly int[] SpectrumTable = SpectrumColours(2048);

    private static bool UsesColour(byte mode) => AuraPresets.ByMode(mode)?.UsesColour ?? false;

    /// <summary>
    /// Works out the effect as it looks at <paramref name="seconds"/>, one colour for each pixel
    /// across. No effect changes from top to bottom, so one row is the whole picture, and a frame
    /// costs a few hundred sums instead of gradients filled over the whole button. With
    /// <paramref name="animate"/> false every mode collapses to a single flat colour: it reads as
    /// paused rather than as a frozen mid-motion gradient.
    /// </summary>
    public static void FillRow(Span<int> row, byte mode, Color colour, double seconds, bool animate = true)
    {
        if (!animate)
        {
            row.Fill((mode == 0 ? Theme.Neutral : UsesColour(mode) ? colour : Theme.Accent).ToArgb());
            return;
        }

        switch (mode)
        {
            case 1: // static
                row.Fill(colour.ToArgb());
                break;

            case 2: // breathing
                row.Fill(Theme.Scale(colour, Breath(seconds, 3.2)).ToArgb());
                break;

            case 3: // flashing
                row.Fill(Theme.Scale(colour, (seconds % 1.1) < 0.55 ? 1.0 : 0.14).ToArgb());
                break;

            case 4: // spectrum cycle
                row.Fill(Theme.Hue(seconds * 70).ToArgb());
                break;

            case 5: // rainbow
                Spectrum(row, seconds / 3.0, cycles: 1);
                break;

            case 6: // rainbow breathing
                row.Fill(Theme.Scale(Theme.Hue(seconds * 70), Breath(seconds, 3.2)).ToArgb());
                break;

            case 7: // chase fade
                Chase(row, colour, seconds, tail: 0.42f);
                break;

            case 9: // chase
                Chase(row, colour, seconds, tail: 0.16f);
                break;

            case 11: // wave: the same spectrum, drifting slowly across the whole strip
                Spectrum(row, seconds / 7.0, cycles: 1);
                break;

            default: // off and anything the controller may know that this tool does not
                row.Fill(Theme.Neutral.ToArgb());
                break;
        }
    }

    private static double Breath(double seconds, double period) =>
        0.22 + (0.78 * ((Math.Sin(seconds / period * 2 * Math.PI) * 0.5) + 0.5));

    private static int[] SpectrumColours(int count)
    {
        var table = new int[count];
        for (int i = 0; i < count; i++)
        {
            double at = (double)i / count * (SpectrumStops.Length - 1);
            int stop = (int)at;
            table[i] = Theme.Blend(SpectrumStops[stop], SpectrumStops[stop + 1], at - stop).ToArgb();
        }

        return table;
    }

    /// <summary>A seamless spectrum that scrolls, placed to a fraction of a pixel.</summary>
    private static void Spectrum(Span<int> row, double phase, int cycles)
    {
        double step = (double)cycles / row.Length * SpectrumTable.Length;
        double at = ((-phase % 1.0) + 1.0) % 1.0 * SpectrumTable.Length + (step / 2);
        for (int x = 0; x < row.Length; x++)
        {
            row[x] = SpectrumTable[(int)(at + (x * step)) % SpectrumTable.Length];
        }
    }

    /// <summary>
    /// A lit segment travelling along the strip, with a tail that fades out behind it into the dim
    /// base colour. Its front edge may lie within a pixel, which then takes its share of the light:
    /// on whole pixels only, a slow segment moves in visible jerks.
    /// </summary>
    private static void Chase(Span<int> row, Color colour, double seconds, float tail)
    {
        Color dim = Theme.Scale(colour, 0.10);
        row.Fill(dim.ToArgb());

        double length = Math.Max(row.Length * tail, 10);
        double front = (seconds / 3.8 % 1.0) * (row.Length + length);
        int first = Math.Max(0, (int)Math.Floor(front - length));
        int last = Math.Min(row.Length - 1, (int)Math.Floor(front));
        for (int x = first; x <= last; x++)
        {
            double light = Math.Clamp(1 - ((front - x - 0.5) / length), 0, 1) * Math.Clamp(front - x, 0, 1);
            row[x] = Theme.Blend(dim, colour, light).ToArgb();
        }
    }

    /// <summary>
    /// Small round icon for the effect list. Pass a <paramref name="surface"/> to reuse one
    /// buffer for a whole list; without one it allocates and frees its own.
    /// </summary>
    public static void PaintIcon(Graphics g, Rectangle bounds, byte mode, Color colour,
        EffectSurface? surface = null)
    {
        // A fixed moment in time that shows each effect at its most recognisable.
        double seconds = mode switch
        {
            3 => 0.1,
            7 or 9 => 2.4,
            _ => 0.55,
        };

        Using(surface, shared => shared.Paint(g, bounds, bounds.Height / 2f, buffer =>
        {
            var row = new int[bounds.Width];

            // Spectrum cycle and rainbow breathing both show the same shared hue cycle on the
            // real board, so they get the same icon here too: the live preview button still
            // tells them apart, which stays hardware-accurate and untouched.
            if (mode is 4 or 6)
            {
                Spectrum(row, seconds / 7.0, cycles: 2);
            }
            else
            {
                FillRow(row, mode, colour, seconds);
            }

            DrawRow(buffer, row, bounds.Height);
        }, Outline(mode == 0 ? Theme.Neutral : UsesColour(mode) ? colour : Theme.Accent)));
    }

    private static void DrawRow(Graphics g, int[] row, int height)
    {
        using var brush = new SolidBrush(Color.Black);
        for (int from = 0, to; from < row.Length; from = to)
        {
            for (to = from + 1; to < row.Length && row[to] == row[from]; to++)
            {
            }

            brush.Color = Color.FromArgb(row[from]);
            g.FillRectangle(brush, from, 0, to - from, height);
        }
    }

    /// <summary>Runs <paramref name="body"/> with the surface given, or with a throwaway one.</summary>
    private static void Using(EffectSurface? surface, Action<EffectSurface> body)
    {
        if (surface != null)
        {
            body(surface);
            return;
        }

        using var own = new EffectSurface();
        body(own);
    }

    /// <summary>
    /// A hairline along the icon's edge, but only for an icon that would otherwise disappear into
    /// the panel it sits on: a white pill on a white window, a near-black one in dark mode. On a
    /// coloured icon the same line reads as a rim around it, which is what made some of them look
    /// outlined and others not.
    /// </summary>
    private static Color? Outline(Color icon)
    {
        double distance = Math.Abs(Luminance(icon) - Luminance(Theme.Surface));

        return distance > 0.22
            ? null
            : Theme.Dark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(58, 0, 0, 0);
    }

    internal static double Luminance(Color colour) =>
        ((colour.R * 0.299) + (colour.G * 0.587) + (colour.B * 0.114)) / 255.0;

    /// <summary>
    /// Icon for a custom preset: a small person glyph over the preset's own colour, so it
    /// reads at a glance as user-made rather than as one of the controller's built-in effects.
    /// </summary>
    public static void PaintUserIcon(Graphics g, Rectangle bounds, Color[] colours,
        EffectSurface? surface = null)
    {
        Color background = colours.Length > 0 ? colours[0] : Theme.Accent;
        Color ink = Luminance(background) > 0.6 ? Color.FromArgb(215, 20, 20, 24) : Color.FromArgb(235, 255, 255, 255);

        Using(surface, shared => shared.Paint(g, bounds, bounds.Height / 2f, buffer =>
        {
            using (var fill = new SolidBrush(background))
            {
                buffer.FillRectangle(fill, 0, 0, bounds.Width, bounds.Height);
            }

            float cx = bounds.Width / 2f;
            float headRadius = bounds.Height * 0.19f;
            float headCy = bounds.Height * 0.34f;
            float shoulderWidth = bounds.Height * 0.66f;
            float shoulderHeight = bounds.Height * 0.72f;

            using var brush = new SolidBrush(ink);
            buffer.FillEllipse(brush, cx - headRadius, headCy - headRadius, headRadius * 2, headRadius * 2);
            buffer.FillEllipse(brush, cx - (shoulderWidth / 2f), bounds.Height - shoulderHeight + 2,
                shoulderWidth, shoulderHeight);
        }, Outline(background)));
    }

    /// <summary>An ordinary gear: eight teeth around a ring with an open centre.</summary>
    public static GraphicsPath GearPath(PointF centre, float radius)
    {
        const int teeth = 8;
        double step = Math.PI * 2 / teeth;
        float root = radius * 0.74f;
        float hole = radius * 0.34f;

        var path = new GraphicsPath();
        var points = new List<PointF>(teeth * 4);

        for (int i = 0; i < teeth; i++)
        {
            double centreAngle = i * step;
            points.Add(At(centre, centreAngle - (step * 0.19), radius));
            points.Add(At(centre, centreAngle + (step * 0.19), radius));
            points.Add(At(centre, centreAngle + (step * 0.31), root));
            points.Add(At(centre, centreAngle + (step * 0.69), root));
        }

        path.AddPolygon(points.ToArray());
        path.AddEllipse(centre.X - hole, centre.Y - hole, hole * 2, hole * 2);
        path.FillMode = FillMode.Alternate;

        return path;
    }

    private static PointF At(PointF centre, double angle, float radius) => new(
        centre.X + (float)(Math.Cos(angle) * radius),
        centre.Y + (float)(Math.Sin(angle) * radius));
}

/// <summary>
/// Draws a rounded shape whose contents take several passes, with exactly one anti-aliased
/// edge. The passes go into an offscreen buffer first, and the finished frame is then masked
/// through the rounded path in a single fill.
/// </summary>
/// <remarks>
/// This is what keeps the button and the effect icons smooth. Painting straight onto the
/// control needed a clip region for the rounding, and a region is not anti-aliased at all;
/// layering a second pass (the label wash, the busy dim) over the same path afterwards then
/// blended into the edge pixels again and left a dark rim outside it. One buffer, one masked
/// fill, no matter how many passes the effect itself takes.
/// </remarks>
internal sealed class EffectSurface : IDisposable
{
    private Bitmap? _buffer;

    /// <summary>Every buffer pixel the shape does not fully cover, with how much of it it does
    /// (<see cref="ApplyMask"/>) and the size and outline it was worked out for.</summary>
    private (int X, int Y, byte Cover)[]? _mask;
    private Size _maskSize;
    private PointF[] _maskPoints = Array.Empty<PointF>();
    private GraphicsPath? _maskShape;

    /// <summary>Rounds <paramref name="bounds"/> itself, for callers that need no path of their own.</summary>
    /// <param name="outline">
    /// Optional hairline along the inside of the edge, so a pale icon still reads on a pale
    /// window. Drawn into the buffer rather than over the finished shape: a stroke on top would
    /// blend into the anti-aliased edge and fringe it.
    /// </param>
    public void Paint(Graphics g, Rectangle bounds, float radius, Action<Graphics> draw, Color? outline = null)
    {
        using GraphicsPath shape = Theme.RoundedRectangle(bounds, radius);

        Paint(g, shape, bounds, surface =>
        {
            draw(surface);

            if (outline is not Color colour)
            {
                return;
            }

            using GraphicsPath inner = Theme.RoundedRectangle(
                new RectangleF(0.5f, 0.5f, bounds.Width - 1f, bounds.Height - 1f), radius);
            using var pen = new Pen(colour, 1.2f);
            surface.DrawPath(pen, inner);
        });
    }

    /// <summary>
    /// Hands <paramref name="draw"/> a surface the size of <paramref name="bounds"/>, with the
    /// origin at its top left, and masks the result through <paramref name="shape"/>.
    /// </summary>
    public void Paint(Graphics g, GraphicsPath shape, Rectangle bounds, Action<Graphics> draw)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        if (_buffer == null || _buffer.Width < bounds.Width || _buffer.Height < bounds.Height)
        {
            _buffer?.Dispose();
            _buffer = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
        }

        using (Graphics surface = Graphics.FromImage(_buffer))
        {
            Theme.Prepare(surface);

            // The buffer is reused and can be larger than this shape, so it starts empty rather
            // than showing whatever the last, bigger caller left in it.
            surface.Clear(Color.Transparent);
            draw(surface);
        }

        ApplyMask(shape, bounds);

        Draw(g, bounds);
    }

    /// <summary>The buffer is already at the target scale, so drawing it 1:1 keeps it pin sharp.</summary>
    private void Draw(Graphics g, Rectangle bounds)
    {
        var area = new Rectangle(0, 0, bounds.Width, bounds.Height);
        InterpolationMode interpolation = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(_buffer!, bounds, area, GraphicsUnit.Pixel);
        g.InterpolationMode = interpolation;
    }

    private int[] _pixels = Array.Empty<int>();

    /// <summary>
    /// Fills <paramref name="shape"/> with one row of opaque pixels repeated from top to bottom.
    /// Worked out in memory and handed over in one copy.
    /// </summary>
    /// <param name="light">Below 1 only a soft circle around the middle shows the row.</param>
    /// <param name="unlit">What the rest of the shape shows then. Mixed in here and never filled
    /// underneath: two fills on top of each other leave a rim along the anti-aliased edge.</param>
    public void Paint(Graphics g, GraphicsPath shape, Rectangle bounds, ReadOnlySpan<int> row, float light, Color unlit)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        if (_buffer == null || _buffer.Size != bounds.Size)
        {
            _buffer?.Dispose();
            _buffer = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
            _pixels = new int[bounds.Width * bounds.Height];
        }
        else if (_pixels.Length != bounds.Width * bounds.Height)
        {
            _pixels = new int[bounds.Width * bounds.Height];
        }

        for (int y = 0; y < bounds.Height; y++)
        {
            row[..bounds.Width].CopyTo(_pixels.AsSpan(y * bounds.Width));
        }

        if (light < 1)
        {
            LightFromTheMiddle(bounds.Size, light, unlit.ToArgb());
        }

        KeepMask(shape, bounds);
        foreach ((int x, int y, byte cover) in _mask!)
        {
            ref int pixel = ref _pixels[(y * bounds.Width) + x];
            pixel = Covered(pixel, cover);
        }

        BitmapData data = _buffer.LockBits(new Rectangle(Point.Empty, bounds.Size),
            ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            Marshal.Copy(_pixels, 0, data.Scan0, _pixels.Length);
        }
        finally
        {
            _buffer.UnlockBits(data);
        }

        Draw(g, bounds);
    }

    private void LightFromTheMiddle(Size size, float light, int unlit)
    {
        float middleX = (size.Width - 1) / 2f;
        float middleY = (size.Height - 1) / 2f;
        float soft = Math.Max(size.Height * 0.8f, 1);
        float radius = light * (MathF.Sqrt((middleX * middleX) + (middleY * middleY)) + soft);
        for (int y = 0; y < size.Height; y++)
        {
            float down = (y - middleY) * (y - middleY);
            Span<int> line = _pixels.AsSpan(y * size.Width, size.Width);
            for (int x = 0; x < line.Length; x++)
            {
                float left = (radius - MathF.Sqrt(down + ((x - middleX) * (x - middleX)))) / soft;
                if (left < 1)
                {
                    line[x] = left <= 0 ? unlit : Mixed(unlit, line[x], (int)(left * left * (3 - (2 * left)) * 256));
                }
            }
        }
    }

    /// <summary>Two opaque pixels mixed, <paramref name="part"/> of 256 being the second.</summary>
    internal static int Mixed(int first, int second, int part)
    {
        int keep = 256 - part;
        int redBlue = ((((first & 0xFF00FF) * keep) + ((second & 0xFF00FF) * part)) >> 8) & 0xFF00FF;
        int green = ((((first & 0xFF00) * keep) + ((second & 0xFF00) * part)) >> 8) & 0xFF00;
        return unchecked((int)0xFF000000) | redBlue | green;
    }

    /// <summary>A premultiplied pixel at part of its cover: all four channels scale alike.</summary>
    private static int Covered(int pixel, byte cover)
    {
        uint value = (uint)pixel;
        uint a = ((value >> 24) * cover) / 255;
        uint r = (((value >> 16) & 0xFF) * cover) / 255;
        uint g = (((value >> 8) & 0xFF) * cover) / 255;
        uint b = ((value & 0xFF) * cover) / 255;
        return (int)((a << 24) | (r << 16) | (g << 8) | b);
    }

    /// <summary>
    /// Cuts the buffer to <paramref name="shape"/> in place. A texture brush filling the path did
    /// the same, but copied the whole buffer on every frame to build itself. The shape only
    /// changes with a resize, so the pixels it does not fully cover are worked out once (by
    /// filling it, so the edge is the same anti-aliased one) and each frame only scales those.
    /// </summary>
    private void ApplyMask(GraphicsPath shape, Rectangle bounds)
    {
        KeepMask(shape, bounds);
        BitmapData data = _buffer!.LockBits(new Rectangle(0, 0, bounds.Width, bounds.Height),
            ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
        try
        {
            foreach ((int x, int y, byte cover) in _mask!)
            {
                IntPtr at = data.Scan0 + (y * data.Stride) + (x * 4);
                Marshal.WriteInt32(at, Covered(Marshal.ReadInt32(at), cover));
            }
        }
        finally
        {
            _buffer.UnlockBits(data);
        }
    }

    private void KeepMask(GraphicsPath shape, Rectangle bounds)
    {
        // A caller that keeps its path between frames hands the same object back, and then
        // there is no outline to copy out and compare.
        if (_mask == null || _maskSize != bounds.Size || !ReferenceEquals(shape, _maskShape))
        {
            PointF[] points = shape.PathPoints;
            if (_mask == null || _maskSize != bounds.Size || !points.AsSpan().SequenceEqual(_maskPoints))
            {
                BuildMask(shape, bounds, points);
            }

            _maskShape = shape;
        }
    }

    private void BuildMask(GraphicsPath shape, Rectangle bounds, PointF[] points)
    {
        var mask = new List<(int X, int Y, byte Cover)>();
        using (var coverage = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb))
        {
            using (Graphics cg = Graphics.FromImage(coverage))
            {
                Theme.Prepare(cg);
                cg.Clear(Color.Transparent);
                cg.TranslateTransform(-bounds.X, -bounds.Y);
                cg.FillPath(Brushes.White, shape);
            }

            BitmapData data = coverage.LockBits(new Rectangle(0, 0, bounds.Width, bounds.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new int[bounds.Width];
                for (int y = 0; y < bounds.Height; y++)
                {
                    Marshal.Copy(data.Scan0 + (y * data.Stride), row, 0, bounds.Width);
                    for (int x = 0; x < bounds.Width; x++)
                    {
                        byte cover = (byte)((uint)row[x] >> 24);
                        if (cover < 255)
                        {
                            mask.Add((x, y, cover));
                        }
                    }
                }
            }
            finally
            {
                coverage.UnlockBits(data);
            }
        }

        _mask = mask.ToArray();
        _maskSize = bounds.Size;
        _maskPoints = points;
    }

    public void Dispose()
    {
        _buffer?.Dispose();
        _buffer = null;
        _mask = null;
    }
}
