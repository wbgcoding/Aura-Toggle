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

    // Built once: allocating a fresh ColorBlend on every animation frame was the main cost
    // behind the animation feeling laggy.
    private static readonly ColorBlend SpectrumBlend = Blend(SpectrumStops);

    // The brush wrapping that blend is cached too, one per paint size, so the big button and the
    // small effect icons, which paint at different sizes in the same frame, do not evict each
    // other's brush.
    private static readonly Dictionary<SizeF, LinearGradientBrush> SpectrumBrushes = new();

    /// <summary>More sizes than a window ever paints at once (button, icons, a monitor change);
    /// past it the cache starts over rather than growing without bound.</summary>
    private const int MaxCachedBrushes = 8;

    private static bool UsesColour(byte mode) => AuraPresets.ByMode(mode)?.UsesColour ?? false;

    /// <summary>
    /// Draws the effect as it looks at <paramref name="seconds"/>, filling
    /// <paramref name="bounds"/> edge to edge. With <paramref name="animate"/> false, every
    /// mode collapses to a single flat fill instead: cheaper to paint, and unambiguously
    /// reads as paused rather than as a frozen mid-motion gradient.
    /// </summary>
    /// <remarks>
    /// Deliberately unclipped. Rounding is applied once, by <see cref="EffectSurface"/>, which
    /// masks the finished frame through an anti-aliased path. Clipping here instead would mean a
    /// <see cref="Graphics.SetClip(GraphicsPath)"/> region, and a region has hard, unsmoothed
    /// edges: that is the stair-stepped rim on the button and on the effect icons.
    /// </remarks>
    public static void Render(Graphics g, RectangleF bounds, byte mode, Color colour,
        double seconds, bool animate = true)
    {
        if (!animate)
        {
            Fill(g, bounds, mode == 0 ? Theme.Neutral : UsesColour(mode) ? colour : Theme.Accent);
            return;
        }

        switch (mode)
        {
            case 1: // static
                Fill(g, bounds, colour);
                break;

            case 2: // breathing
                Fill(g, bounds, Theme.Scale(colour, Breath(seconds, 3.2)));
                break;

            case 3: // flashing
                Fill(g, bounds, Theme.Scale(colour, (seconds % 1.1) < 0.55 ? 1.0 : 0.14));
                break;

            case 4: // spectrum cycle
                Fill(g, bounds, Theme.Hue(seconds * 70));
                break;

            case 5: // rainbow
                Spectrum(g, bounds, seconds / 3.0, cycles: 1f);
                break;

            case 6: // rainbow breathing
                Fill(g, bounds, Theme.Scale(Theme.Hue(seconds * 70), Breath(seconds, 3.2)));
                break;

            case 7: // chase fade
                Chase(g, bounds, colour, seconds, tail: 0.42f);
                break;

            case 9: // chase
                Chase(g, bounds, colour, seconds, tail: 0.16f);
                break;

            case 11: // wave: the same spectrum, drifting slowly across the whole strip
                Spectrum(g, bounds, seconds / 7.0, cycles: 1f);
                break;

            default: // off and anything the controller may know that this tool does not
                Fill(g, bounds, Theme.Neutral);
                break;
        }
    }

    private static double Breath(double seconds, double period) =>
        0.22 + (0.78 * ((Math.Sin(seconds / period * 2 * Math.PI) * 0.5) + 0.5));

    // Shared rather than allocated per call: painting only ever happens on the UI thread, each
    // call sets the colour and uses the brush immediately, and animated effects call this every
    // frame at up to 60 fps per visible control.
    private static readonly SolidBrush FillBrush = new(Color.Black);

    private static void Fill(Graphics g, RectangleF bounds, Color colour)
    {
        FillBrush.Color = colour;
        g.FillRectangle(FillBrush, bounds);
    }

    /// <summary>
    /// A seamless spectrum that scrolls. The gradient is tiled and shifted rather than drawn
    /// in steps, so there is no banding and no seam where it wraps.
    /// </summary>
    private static void Spectrum(Graphics g, RectangleF bounds, double phase, float cycles)
    {
        float period = Math.Max(bounds.Width / cycles, 4f);
        var size = new SizeF(period, bounds.Height);

        if (!SpectrumBrushes.TryGetValue(size, out LinearGradientBrush? brush))
        {
            ClearIfFull(SpectrumBrushes, old => old.Dispose());
            brush = new LinearGradientBrush(new RectangleF(PointF.Empty, size),
                SpectrumStops[0], SpectrumStops[^1], LinearGradientMode.Horizontal)
            {
                WrapMode = WrapMode.Tile,
                InterpolationColors = SpectrumBlend,
            };
            SpectrumBrushes[size] = brush;
        }

        // The brush's own rectangle only ever holds the size above; position (the animation
        // shift and the caller's bounds.X/Y) lives entirely in the transform, reset and
        // reapplied every call rather than left to accumulate on the reused brush.
        double shift = ((phase % 1.0) + 1.0) % 1.0;
        brush.ResetTransform();
        brush.TranslateTransform(bounds.X + (float)(shift * period) - period, bounds.Y);

        g.FillRectangle(brush, bounds);
    }

    private static ColorBlend Blend(Color[] colours)
    {
        var positions = new float[colours.Length];
        for (int i = 0; i < colours.Length; i++)
        {
            positions[i] = (float)i / (colours.Length - 1);
        }

        return new ColorBlend { Colors = colours, Positions = positions };
    }

    // Shared like the spectrum brushes above, one per size: the comet's gradient only needs its
    // size and the two colours it fades between, both cheap to compare, so a changed channel
    // colour still replaces that size's brush: only an identical repaint reuses it.
    private sealed record ChaseBrush(LinearGradientBrush Brush, Color Dim, Color Colour);

    private static readonly Dictionary<SizeF, ChaseBrush> ChaseBrushes = new();

    /// <summary>Starts a brush cache over once it holds <see cref="MaxCachedBrushes"/> sizes.</summary>
    private static void ClearIfFull<T>(Dictionary<SizeF, T> cache, Action<T> dispose)
    {
        if (cache.Count < MaxCachedBrushes)
        {
            return;
        }

        foreach (T old in cache.Values)
        {
            dispose(old);
        }

        cache.Clear();
    }

    /// <summary>
    /// A lit segment travelling along the strip, with a tail that fades out behind it. The
    /// tail is drawn as a gradient into the dim base colour, so nothing smears past it.
    /// </summary>
    private static void Chase(Graphics g, RectangleF bounds, Color colour, double seconds, float tail)
    {
        Color dim = Theme.Scale(colour, 0.10);
        Fill(g, bounds, dim);

        float tailWidth = Math.Max(bounds.Width * tail, 10f);
        float head = (float)(((seconds / 3.8) % 1.0) * (bounds.Width + tailWidth)) - tailWidth;
        var size = new SizeF(tailWidth + 2, bounds.Height);

        if (!ChaseBrushes.TryGetValue(size, out ChaseBrush? cached) || cached.Dim != dim || cached.Colour != colour)
        {
            if (cached == null)
            {
                ClearIfFull(ChaseBrushes, old => old.Brush.Dispose());
            }
            else
            {
                cached.Brush.Dispose();
            }

            cached = new ChaseBrush(
                new LinearGradientBrush(new RectangleF(PointF.Empty, size), dim, colour, LinearGradientMode.Horizontal),
                dim, colour);
            ChaseBrushes[size] = cached;
        }

        // Drawn twice so the comet re-enters on the left exactly as it leaves on the right; both
        // bands share the one brush above, repositioned through the transform like the spectrum.
        DrawComet(g, cached.Brush, bounds, head, tailWidth);
        DrawComet(g, cached.Brush, bounds, head - bounds.Width - tailWidth, tailWidth);
    }

    private static void DrawComet(Graphics g, LinearGradientBrush brush, RectangleF bounds, float offset, float tailWidth)
    {
        var band = new RectangleF(bounds.X + offset, bounds.Y, tailWidth, bounds.Height);
        if (band.Right < bounds.X || band.X > bounds.Right)
        {
            return;
        }

        brush.ResetTransform();
        brush.TranslateTransform(band.X - 1, band.Y);
        g.FillRectangle(brush, band);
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
            var area = new RectangleF(0, 0, bounds.Width, bounds.Height);

            // Spectrum cycle and rainbow breathing both show the same shared hue cycle on the
            // real board, so they get the same icon here too: the live preview button still
            // tells them apart via Render(), which stays hardware-accurate and untouched.
            if (mode is 4 or 6)
            {
                Spectrum(buffer, area, seconds / 7.0, cycles: 2f);
            }
            else
            {
                Render(buffer, area, mode, colour, seconds);
            }
        }, Outline(mode == 0 ? Theme.Neutral : UsesColour(mode) ? colour : Theme.Accent)));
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

        // The buffer is already at the target scale, so drawing it 1:1 keeps it pin sharp.
        var area = new Rectangle(0, 0, bounds.Width, bounds.Height);
        InterpolationMode interpolation = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(_buffer, bounds, area, GraphicsUnit.Pixel);
        g.InterpolationMode = interpolation;
    }

    /// <summary>
    /// Cuts the buffer to <paramref name="shape"/> in place. A texture brush filling the path did
    /// the same, but copied the whole buffer on every frame to build itself. The shape only
    /// changes with a resize, so the pixels it does not fully cover are worked out once (by
    /// filling it, so the edge is the same anti-aliased one) and each frame only scales those.
    /// </summary>
    private void ApplyMask(GraphicsPath shape, Rectangle bounds)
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

        BitmapData data = _buffer!.LockBits(new Rectangle(0, 0, bounds.Width, bounds.Height),
            ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
        try
        {
            foreach ((int x, int y, byte cover) in _mask!)
            {
                IntPtr at = data.Scan0 + (y * data.Stride) + (x * 4);
                if (cover == 0)
                {
                    Marshal.WriteInt32(at, 0);
                    continue;
                }

                // Premultiplied, so all four channels scale alike.
                uint pixel = (uint)Marshal.ReadInt32(at);
                uint a = ((pixel >> 24) * cover) / 255;
                uint r = (((pixel >> 16) & 0xFF) * cover) / 255;
                uint gr = (((pixel >> 8) & 0xFF) * cover) / 255;
                uint b = ((pixel & 0xFF) * cover) / 255;
                Marshal.WriteInt32(at, (int)((a << 24) | (r << 16) | (gr << 8) | b));
            }
        }
        finally
        {
            _buffer.UnlockBits(data);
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
