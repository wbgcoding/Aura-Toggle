using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// A popup rolling out of the control it belongs to, or back into it. What moves is a picture of the
/// popup in a click-through window of its own, revealed row by row: the popup itself stands at its
/// final size and place from the first moment, takes keys and clicks, and is never resized. Moving
/// the popup's own edge would lay out and repaint every control in it at each step.
/// </summary>
internal sealed class Unroll : NativeWindow, IDisposable
{
    /// <summary>The pictures rolling back in right now. Their popups are already gone, so nothing
    /// else holds on to them.</summary>
    private static readonly List<Unroll> Closing = new();

    private readonly Rectangle _bounds;
    private readonly bool _fromBelow;
    private readonly bool _opening;
    private readonly float _from;
    private readonly int _duration;
    private readonly int _margin;
    private readonly float _radius;
    private readonly float _outlineWidth;
    private readonly Form? _companion;
    private readonly Point _companionAt;
    private readonly Action? _finished;
    private readonly FrameClock _frames;
    private readonly long _started = Stopwatch.GetTimestamp();

    private Bitmap? _picture;
    private TextureBrush? _fill;
    private Bitmap? _frame;
    private Graphics? _graphics;
    private IntPtr _dc;
    private IntPtr _section;
    private IntPtr _oldSection;
    private bool _disposed;

    /// <summary>How much of the popup shows, 0 to 1.</summary>
    public float Value
    {
        get
        {
            double part = Stopwatch.GetElapsedTime(_started).TotalMilliseconds / _duration;
            return _opening
                ? _from + ((1 - _from) * Motion.Ease(part))
                : _from * (1 - Motion.EaseIn(part));
        }
    }

    private Unroll(PopupForm popup, Form clockOwner, IntPtr above, bool opening, float from, Bitmap picture, Action? finished)
    {
        _bounds = popup.Bounds;
        _fromBelow = popup.OpensUpwards;
        _opening = opening;
        _from = from;
        _duration = opening ? Motion.UnrollOpen : Motion.UnrollClose;
        _margin = popup.Scaled(8);
        // Windows 10 keeps square corners, Windows 11 rounds a popup by eight pixels.
        _radius = Environment.OSVersion.Version.Build >= 22000 ? popup.ScaledF(8) : 0;
        _outlineWidth = Math.Max(1, popup.Scaled(1));
        _companion = opening ? null : clockOwner;
        _companionAt = clockOwner.Location;
        _finished = finished;
        _picture = picture;
        _fill = new TextureBrush(picture, WrapMode.Clamp);
        _fill.TranslateTransform(_margin, _margin);
        _frames = new FrameClock(clockOwner, Step);

        CreateHandle(new CreateParams
        {
            X = _bounds.X - _margin,
            Y = _bounds.Y - _margin,
            Width = _bounds.Width + (_margin * 2),
            Height = _bounds.Height + (_margin * 2),
            Parent = above,
            Style = unchecked((int)0x80000000), // WS_POPUP
            // WS_EX_LAYERED | TRANSPARENT | TOOLWINDOW | NOACTIVATE
            ExStyle = 0x00080000 | 0x00000020 | 0x00000080 | 0x08000000 | TopMostOf(above),
        });
    }

    /// <summary>
    /// Rolls a popup out that is on screen but not to be seen yet; <paramref name="finished"/> has
    /// to show it. Null when no picture can be had, and the caller shows it straight away.
    /// </summary>
    public static Unroll? Open(PopupForm popup, Action finished)
    {
        // Opened again while still rolling in: carries on from there.
        Unroll? before = Closing.Find(other => other._bounds == popup.Bounds);
        float from = before?.Value ?? 0;
        Unroll? opening = Start(popup, popup, popup.Handle, opening: true, from, picture: null, finished);
        before?.Dispose();
        return opening;
    }

    /// <summary>
    /// Leaves a picture of a popup behind that rolls back in by itself, so the popup can go at once.
    /// </summary>
    /// <param name="current">The movement still opening it, whose picture and place are taken over.</param>
    public static void Close(PopupForm popup, Form owner, Unroll? current)
    {
        float from = current?.Value ?? 1;
        Bitmap? picture = current?._picture is { } taken ? (Bitmap)taken.Clone() : null;
        if (Start(popup, owner, owner.Handle, opening: false, from, picture, finished: null) is { } closing)
        {
            Closing.Add(closing);
        }
    }

    private static Unroll? Start(PopupForm popup, Form clockOwner, IntPtr above, bool opening, float from,
        Bitmap? picture, Action? finished)
    {
        Unroll? unroll = null;
        try
        {
            picture ??= Picture(popup);
            unroll = new Unroll(popup, clockOwner, above, opening, from, picture, finished);
            unroll.CreateSurface();
            unroll.Render();

            // One rolling in takes the popup's own place in the stack, behind it: put on top it
            // would cover the program that was just clicked.
            const uint ShowOnly = 0x0001 | 0x0002 | 0x0010 | 0x0040; // SWP_NOSIZE|NOMOVE|NOACTIVATE|SHOWWINDOW
            SetWindowPos(unroll.Handle, opening ? IntPtr.Zero : popup.Handle, 0, 0, 0, 0, ShowOnly);
            unroll._frames.Enabled = true;
            return unroll;
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException or ArgumentException
            or InvalidOperationException or OutOfMemoryException)
        {
            // Out of handles or picture memory: the popup simply appears and goes without moving.
            AuraLog.Info($"Popup shown without movement: {ex.Message}");
            if (unroll != null)
            {
                unroll.Dispose();
            }
            else
            {
                picture?.Dispose();
            }

            return null;
        }
    }

    /// <summary>WS_EX_TOPMOST where the window has it. Asked of Windows: a popup gets it from its
    /// owner as it is shown, and <see cref="Form.TopMost"/> knows nothing of that.</summary>
    internal static int TopMostOf(IntPtr window) => GetWindowLong(window, -20) & 0x00000008; // GWL_EXSTYLE

    private static Bitmap Picture(PopupForm popup)
    {
        // Without an alpha channel: text drawn by GDI would leave holes in one.
        var picture = new Bitmap(popup.Width, popup.Height, PixelFormat.Format32bppRgb);
        try
        {
            popup.DrawToBitmap(picture, new Rectangle(Point.Empty, popup.Size));
            return picture;
        }
        catch
        {
            picture.Dispose();
            throw;
        }
    }

    private void CreateSurface()
    {
        var size = new Size(_bounds.Width + (_margin * 2), _bounds.Height + (_margin * 2));
        var header = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(),
            Width = size.Width,
            Height = -size.Height, // rows from the top down
            Planes = 1,
            BitCount = 32,
        };

        _dc = CreateCompatibleDC(IntPtr.Zero);
        _section = CreateDIBSection(_dc, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (_dc == IntPtr.Zero || _section == IntPtr.Zero)
        {
            throw new Win32Exception();
        }

        _oldSection = SelectObject(_dc, _section);
        _frame = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits);
        _graphics = Graphics.FromImage(_frame);
        _graphics.SmoothingMode = SmoothingMode.AntiAlias;
        _graphics.PixelOffsetMode = PixelOffsetMode.Half;
    }

    private void Step()
    {
        if (_disposed)
        {
            return;
        }

        // The window it rolls back into went away or somewhere else.
        bool alone = _companion is { } owner
            && (owner.IsDisposed || !owner.Visible || owner.WindowState == FormWindowState.Minimized || owner.Location != _companionAt);
        if (alone || Stopwatch.GetElapsedTime(_started).TotalMilliseconds >= _duration)
        {
            Finish();
            return;
        }

        Render();
    }

    /// <summary>Shows the popup itself, then takes the picture away: the other way round there is a
    /// moment with neither.</summary>
    public void Finish()
    {
        if (_disposed)
        {
            return;
        }

#if REVIEW
        SteppedForReview?.Invoke(this, _opening ? 1 : 0);
#endif
        _finished?.Invoke();
        if (_opening)
        {
            _ = DwmFlush();
        }

        Dispose();
    }

    private void Render()
    {
        if (_graphics is not { } g || _fill == null)
        {
            return;
        }

        float value = Value;
        float height = _bounds.Height * value;
        var visible = new RectangleF(_margin, _margin + (_fromBelow ? _bounds.Height - height : 0), _bounds.Width, height);

        g.Clear(Color.Transparent);
        if (height >= 1)
        {
            DrawShadow(g, visible);
            using GraphicsPath shape = Outline(visible, _radius);
            g.FillPath(_fill, shape);
            using GraphicsPath edge = Outline(RectangleF.Inflate(visible, -_outlineWidth / 2, -_outlineWidth / 2), _radius);
            using var pen = new Pen(Color.FromArgb(Theme.Dark ? 60 : 40, 128, 128, 128), _outlineWidth);
            g.DrawPath(pen, edge);
        }

        g.Flush(FlushIntention.Sync);

        double elapsed = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
        double opacity = _opening
            ? Math.Min(1, Math.Max(_from, elapsed / 80))
            : 1 - Math.Min(1, elapsed / _duration * 0.9);
        var at = new Point(_bounds.X - _margin, _bounds.Y - _margin);
        var size = new Size(_bounds.Width + (_margin * 2), _bounds.Height + (_margin * 2));
        Point origin = Point.Empty;
        var blend = new BlendFunction { SourceConstantAlpha = (byte)Math.Round(opacity * 255), AlphaFormat = 1 };
        UpdateLayeredWindow(Handle, IntPtr.Zero, ref at, ref size, _dc, ref origin, 0, ref blend, 2); // ULW_ALPHA
#if REVIEW
        SteppedForReview?.Invoke(this, value);
#endif
    }

    /// <summary>A soft edge standing in for the shadow Windows gives the popup itself.</summary>
    private void DrawShadow(Graphics g, RectangleF around)
    {
        for (int ring = _margin; ring > 0; ring -= 2)
        {
            using GraphicsPath path = Outline(RectangleF.Inflate(around, ring - 1, ring - 1), _radius + ring);
            using var brush = new SolidBrush(Color.FromArgb(Theme.Dark ? 16 : 7, 0, 0, 0));
            g.FillPath(brush, path);
        }
    }

    private static GraphicsPath Outline(RectangleF box, float radius)
    {
        var path = new GraphicsPath();
        float across = Math.Min(radius * 2, Math.Min(box.Width, box.Height));
        if (across < 1)
        {
            path.AddRectangle(box);
            return path;
        }

        path.AddArc(box.Left, box.Top, across, across, 180, 90);
        path.AddArc(box.Right - across, box.Top, across, across, 270, 90);
        path.AddArc(box.Right - across, box.Bottom - across, across, across, 0, 90);
        path.AddArc(box.Left, box.Bottom - across, across, across, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Closing.Remove(this);
        _frames.Dispose();
        DestroyHandle();
        _graphics?.Dispose();
        _frame?.Dispose();
        _fill?.Dispose();
        _picture?.Dispose();
        _picture = null;
        if (_dc != IntPtr.Zero)
        {
            SelectObject(_dc, _oldSection);
            DeleteDC(_dc);
        }

        if (_section != IntPtr.Zero)
        {
            DeleteObject(_section);
        }
    }

#if REVIEW
    /// <summary>Surface tool only: every step of every popup, for the motion report.</summary>
    internal static Action<Unroll, float>? SteppedForReview { get; set; }

    internal bool OpeningForReview => _opening;
#endif

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info, uint usage, out IntPtr bits,
        IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr item);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screenDc, ref Point at, ref Size size,
        IntPtr sourceDc, ref Point origin, uint key, ref BlendFunction blend, uint flags);
}
