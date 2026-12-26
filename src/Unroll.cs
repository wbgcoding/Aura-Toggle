using System;
using System.Collections.Generic;
using System.ComponentModel;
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
    private readonly PopupForm? _arriving;
    private readonly bool _shadow = Motion.Shadows;
    private readonly FrameClock _frames;
    private Pace _pace;

    /// <summary>The frame: the popup and room for its shadow all round.</summary>
    private readonly Size _size;

    /// <summary>How far the moving edge reaches into the popup: its rounded corners and outline.</summary>
    private readonly int _edge;

    /// <summary>The popup's own pixels, row by row.</summary>
    private readonly int[] _pixels;

    /// <summary>The finished frame, and one with nothing in it.</summary>
    private readonly int[] _whole;
    private readonly int[] _nothing;

    /// <summary>The moving edge: what it lays over the popup, and how much of the popup shows there.</summary>
    private readonly int[] _edgeOver;
    private readonly int[] _edgeShare;
    private readonly int[] _line;

    /// <summary>The height the frame shows, -1 before the first one.</summary>
    private int _height = -1;

    private Bitmap? _picture;
    private TextureBrush? _fill;
    private Bitmap? _frame;
    private Graphics? _graphics;
    private IntPtr _bits;
    private IntPtr _shared;
    private IntPtr _dc;
    private IntPtr _section;
    private IntPtr _oldSection;
    private bool _disposed;

    /// <summary>How much of the popup shows, 0 to 1.</summary>
    public float Value
    {
        get
        {
            double part = _pace.Done / _duration;
            return _opening
                ? _from + ((1 - _from) * Motion.Ease(part))
                : _from * (1 - Motion.EaseIn(part));
        }
    }

    private Unroll(PopupForm popup, Form clockOwner, IntPtr above, bool opening, float from, Bitmap picture)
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
        _size = new Size(_bounds.Width + (_margin * 2), _bounds.Height + (_margin * 2));
        _edge = (int)Math.Ceiling(_radius + _outlineWidth);
        _pixels = new int[_bounds.Width * _bounds.Height];
        _whole = new int[_size.Width * _size.Height];
        _nothing = new int[_whole.Length];
        _edgeOver = new int[_size.Width * (_edge + _margin)];
        _edgeShare = new int[_edgeOver.Length];
        _line = new int[_size.Width];
        _companion = opening ? null : clockOwner;
        _companionAt = clockOwner.Location;
        _arriving = opening ? popup : null;
        _picture = picture;

        CreateHandle(new CreateParams
        {
            X = _bounds.X - _margin,
            Y = _bounds.Y - _margin,
            Width = _size.Width,
            Height = _size.Height,
            Parent = above,
            Style = unchecked((int)0x80000000), // WS_POPUP
            // WS_EX_LAYERED | TRANSPARENT | TOOLWINDOW | NOACTIVATE
            ExStyle = 0x00080000 | 0x00000020 | 0x00000080 | 0x08000000 | TopMostOf(above),
        });

        // After the window, so nothing is left to free when it cannot be had.
        _fill = new TextureBrush(picture, WrapMode.Clamp);
        _fill.TranslateTransform(_margin, _margin);
        _frames = new FrameClock(clockOwner, Step);
    }

    /// <summary>
    /// Rolls a popup out that is on screen but not to be seen yet, and shows it at the end
    /// (<see cref="PopupForm.Appear"/>). Null when no picture can be had, and the caller shows it straight away.
    /// </summary>
    public static Unroll? Open(PopupForm popup)
    {
        // Opened again while still rolling in: carries on from there.
        Unroll? before = Closing.Find(other => other._bounds == popup.Bounds);
        float from = before?.Value ?? 0;
        Unroll? opening = Start(popup, popup, popup.Handle, opening: true, from, picture: null);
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
        if (Start(popup, owner, owner.Handle, opening: false, from, picture) is { } closing)
        {
            Closing.Add(closing);
        }
    }

    private static Unroll? Start(PopupForm popup, Form clockOwner, IntPtr above, bool opening, float from,
        Bitmap? picture)
    {
        Unroll? unroll = null;
        try
        {
#if REVIEW
            OpeningMarks.Mark("to be pictured");
#endif
            picture ??= opening ? Picture(popup) : Shown(popup);
#if REVIEW
            OpeningMarks.Mark("pictured");
#endif
            unroll = new Unroll(popup, clockOwner, above, opening, from, picture);
            unroll.CreateSurface();
            unroll.Prepare();
            unroll.Render();

            // One rolling in takes the popup's own place in the stack, behind it: put on top it
            // would cover the program that was just clicked.
            const uint ShowOnly = 0x0001 | 0x0002 | 0x0010 | 0x0040; // SWP_NOSIZE|NOMOVE|NOACTIVATE|SHOWWINDOW
            SetWindowPos(unroll.Handle, opening ? IntPtr.Zero : popup.Handle, 0, 0, 0, 0, ShowOnly);
            unroll.Begin();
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

    /// <summary>
    /// The popup as it stands on screen, copied from its window: asking every control in it to paint
    /// again would hold up the close.
    /// </summary>
    private static Bitmap Shown(PopupForm popup)
    {
        const uint PaintWhatIsDue = 0x0080 | 0x0100; // RDW_ALLCHILDREN|UPDATENOW
        RedrawWindow(popup.Handle, IntPtr.Zero, IntPtr.Zero, PaintWhatIsDue);
        var picture = new Bitmap(popup.Width, popup.Height, PixelFormat.Format32bppRgb);
        IntPtr window = GetWindowDC(popup.Handle);
        try
        {
            using Graphics g = Graphics.FromImage(picture);
            IntPtr target = g.GetHdc();
            try
            {
                const uint Copy = 0x00CC0020; // SRCCOPY
                if (!BitBlt(target, 0, 0, picture.Width, picture.Height, window, 0, 0, Copy))
                {
                    throw new Win32Exception();
                }
            }
            finally
            {
                g.ReleaseHdc(target);
            }

            return picture;
        }
        catch
        {
            picture.Dispose();
            throw;
        }
        finally
        {
            _ = ReleaseDC(popup.Handle, window);
        }
    }

    private void CreateSurface()
    {
        var header = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(),
            Width = _size.Width,
            Height = -_size.Height, // rows from the top down
            Planes = 1,
            BitCount = 32,
        };

        _dc = CreateCompatibleDC(IntPtr.Zero);
        _section = CreateDIBSection(_dc, ref header, 0, out _bits, IntPtr.Zero, 0);
        if (_dc == IntPtr.Zero || _section == IntPtr.Zero)
        {
            throw new Win32Exception();
        }

        _shared = Marshal.AllocHGlobal(64);
        _oldSection = SelectObject(_dc, _section);
        _frame = new Bitmap(_size.Width, _size.Height, _size.Width * 4, PixelFormat.Format32bppPArgb, _bits);
        _graphics = Graphics.FromImage(_frame);
        _graphics.SmoothingMode = SmoothingMode.AntiAlias;
        _graphics.PixelOffsetMode = PixelOffsetMode.Half;
    }

    private void Begin()
    {
        _pace.Start(FrameClock.Now());
        _frames.Enabled = true;
    }

    private void Step()
    {
        if (_disposed)
        {
            return;
        }

        _pace.Advance(_frames.At);

        // The window it rolls back into went away or somewhere else.
        bool alone = _companion is { } owner
            && (owner.IsDisposed || !owner.Visible || owner.WindowState == FormWindowState.Minimized || owner.Location != _companionAt);
        if (alone || _pace.Done >= _duration + (_opening ? Motion.HandOver : 0))
        {
            Finish();
            return;
        }

        if (_height != _bounds.Height || !_opening)
        {
            Render();
        }

        if (_arriving != null && _pace.Done >= _duration)
        {
            HandOver((float)(_pace.Done - _duration) / Motion.HandOver);
        }
    }

    /// <summary>
    /// Lets the popup itself come up behind the finished picture and then takes the picture off it
    /// little by little. Swapped in one go, whatever Windows draws differently (its shadow, the
    /// corners) jumped, and the popup could reach the screen a frame late.
    /// </summary>
    private void HandOver(float part)
    {
        _arriving!.Appear(part * 2);
        if (part > 0.5f)
        {
            _strength = (byte)((1 - part) * 2 * 255);
            Present(0, _size.Height);
        }
    }

    /// <summary>How strongly the picture shows, up to 255.</summary>
    private byte _strength = 255;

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
        if (_arriving != null)
        {
            _arriving.Appear(1);
            _ = DwmFlush();
        }

        Dispose();
#if REVIEW
        if (_opening)
        {
            OpeningMarks.Mark("alone");
        }
#endif
    }

    private void Render()
    {
        if (_disposed)
        {
            return;
        }

        float value = Value;
        int height = (int)MathF.Round(_bounds.Height * value);
        (int first, int end) = Compose(height);
        if (end > first)
        {
            Present(first, end);
        }
#if REVIEW
        OpeningMarks.Mark("frame");
        SteppedForReview?.Invoke(this, value);
#endif
    }

    /// <summary>
    /// Brings the frame to a new height by touching only the rows around the moving edge: the rest
    /// of the popup stands where it stood. Drawn anew each time, a large panel took longer than a
    /// screen frame has.
    /// </summary>
    /// <returns>The rows that changed.</returns>
    private (int First, int End) Compose(int height)
    {
        if (height == _height)
        {
            return (0, 0);
        }

        // Too low for two rounded edges to be apart.
        if (height < _edge * 2)
        {
            Draw(new Rectangle(_margin, _margin + (_fromBelow ? _bounds.Height - height : 0), _bounds.Width, height), _fill!);
            _height = height;
            return (0, _size.Height);
        }

        (int from, int to) = EdgeRows(height);
        int first = 0;
        int end = _size.Height;
        if (_height >= _edge * 2)
        {
            (int fromBefore, int toBefore) = EdgeRows(_height);
            first = Math.Min(from, fromBefore);
            end = Math.Max(to, toBefore);
        }

        // On one side of the edge everything shows, on the other nothing.
        CopyRows(_fromBelow ? _nothing : _whole, first, from);
        CopyRows(_fromBelow ? _whole : _nothing, to, end);
        MixEdge(from, to);
        _height = height;
        return (first, end);
    }

    /// <summary>The rows of the frame the moving edge, its corners and its shadow take up.</summary>
    private (int From, int To) EdgeRows(int height)
    {
        int at = _margin + (_fromBelow ? _bounds.Height - height : height);
        return _fromBelow ? (at - _margin, at + _edge) : (at - _edge, at + _margin);
    }

    private void CopyRows(int[] source, int first, int end)
    {
        if (end > first)
        {
            int at = first * _size.Width;
            Marshal.Copy(source, at, _bits + (at * sizeof(int)), (end - first) * _size.Width);
        }
    }

    /// <summary>Lays the prepared edge over the part of the popup it has reached.</summary>
    private void MixEdge(int from, int to)
    {
        int width = _size.Width;
        for (int row = from; row < to; row++)
        {
            int edge = (row - from) * width;
            int inside = row - _margin;
            for (int x = 0; x < width; x++)
            {
                int over = _edgeOver[edge + x];
                int share = _edgeShare[edge + x];
                if (share != 0 && inside >= 0 && inside < _bounds.Height && x >= _margin && x < width - _margin)
                {
                    int under = _pixels[(inside * _bounds.Width) + x - _margin];
                    over += (((under >> 16) & 0xFF) * share / 255) << 16
                        | (((under >> 8) & 0xFF) * share / 255) << 8
                        | ((under & 0xFF) * share / 255);
                }

                _line[x] = over;
            }

            Marshal.Copy(_line, 0, _bits + (row * width * sizeof(int)), width);
        }
    }

    /// <summary>Draws the popup's outline, shadow and picture at one height, over the whole frame.</summary>
    private void Draw(Rectangle visible, Brush fill)
    {
        Graphics g = _graphics!;
        g.Clear(Color.Transparent);
        if (visible.Height >= 1)
        {
            if (_shadow)
            {
                DrawShadow(g, visible);
            }

            using GraphicsPath shape = Outline(visible, _radius);
            g.FillPath(fill, shape);
            using GraphicsPath edge = Outline(RectangleF.Inflate(visible, -_outlineWidth / 2, -_outlineWidth / 2), _radius);
            using var pen = new Pen(Theme.Border, _outlineWidth);
            g.DrawPath(pen, edge);
        }

        g.Flush(FlushIntention.Sync);
    }

    /// <summary>
    /// Draws once what every step is put together from: the popup whole, and its moving edge apart
    /// from what lies in it. Drawn over black and over white, the difference is how much of the
    /// popup shows through each pixel of the edge.
    /// </summary>
    private void Prepare()
    {
        BitmapData data = _picture!.LockBits(new Rectangle(Point.Empty, _picture.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            Marshal.Copy(data.Scan0, _pixels, 0, _pixels.Length);
        }
        finally
        {
            _picture.UnlockBits(data);
        }

        var visible = new Rectangle(_margin, _margin, _bounds.Width, _bounds.Height);
        (int from, int to) = EdgeRows(_bounds.Height);
        int start = from * _size.Width;
        int length = (to - from) * _size.Width;

        Draw(visible, Brushes.Black);
        Marshal.Copy(_bits + (start * sizeof(int)), _edgeOver, 0, length);
        Draw(visible, Brushes.White);
        Marshal.Copy(_bits + (start * sizeof(int)), _edgeShare, 0, length);
        for (int i = 0; i < length; i++)
        {
            _edgeShare[i] = (_edgeShare[i] & 0xFF) - (_edgeOver[i] & 0xFF);
        }

        Draw(visible, _fill!);
        Marshal.Copy(_bits, _whole, 0, _whole.Length);
    }

    /// <summary>Puts the changed rows on the screen.</summary>
    private void Present(int first, int end)
    {
        var info = new LayeredWindowInfo
        {
            Size = Marshal.SizeOf<LayeredWindowInfo>(),
            At = _shared,
            Extent = _shared + 8,
            Source = _dc,
            Origin = _shared + 16,
            Blend = _shared + 24,
            Flags = 2, // ULW_ALPHA
            Dirty = _shared + 28,
        };
        int[] values =
        [
            _bounds.X - _margin, _bounds.Y - _margin,
            _size.Width, _size.Height,
            0, 0,
            (_strength << 16) | (1 << 24), // a BLENDFUNCTION: this strong, with the picture's own alpha
            0, first, _size.Width, end,
        ];
        Marshal.Copy(values, 0, _shared, values.Length);
        UpdateLayeredWindowIndirect(Handle, ref info);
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

        Marshal.FreeHGlobal(_shared);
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

    /// <summary>UPDATELAYEREDWINDOWINFO.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct LayeredWindowInfo
    {
        public int Size;
        public IntPtr Screen;
        public IntPtr At;
        public IntPtr Extent;
        public IntPtr Source;
        public IntPtr Origin;
        public uint Key;
        public IntPtr Blend;
        public uint Flags;
        public IntPtr Dirty;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RedrawWindow(IntPtr window, IntPtr area, IntPtr region, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int left, int top, uint operation);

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
    private static extern bool UpdateLayeredWindowIndirect(IntPtr window, ref LayeredWindowInfo info);
}
