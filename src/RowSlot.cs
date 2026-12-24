using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// The place of one row of the window that comes and goes. The row keeps its size and hangs from the
/// bottom edge of this, so it slides out from under what stands above it and back again. On its way
/// it is a picture: its labels and slider are windows of their own that each paint in their own
/// time, and moved about they showed half finished for a frame.
/// </summary>
internal sealed class RowSlot : Panel
{
    private readonly Control _content;
    private readonly bool _fill;
    private float _from;
    private float _share;
    private bool _moving;
    private Bitmap? _picture;

    /// <param name="fill">Whether the row takes the full width or stands in the middle.</param>
    public RowSlot(Control content, bool fill)
    {
        _content = content;
        _fill = fill;
        DoubleBuffered = true;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Visible = false;
        content.Anchor = AnchorStyles.None;
        Controls.Add(content);
    }

    /// <summary>The row's height in the window's layout.</summary>
    public RowStyle Row { get; } = new(SizeType.Absolute, 0);

    /// <summary>Whether the row is on show, or on its way there.</summary>
    public bool Wanted { get; private set; }

#if REVIEW
    internal float ShareForReview => _share;
#endif

    private int ContentHeight => _fill ? _content.PreferredSize.Height : _content.Height;

    /// <summary>Says whether the row is to be on show from now on.</summary>
    /// <returns>Whether that is new.</returns>
    public bool Turn(bool wanted)
    {
        bool changes = Wanted != wanted;
        Wanted = wanted;
        return changes;
    }

    /// <summary>Marks where the row stands as the start of its next movement.</summary>
    public void StartFromHere() => _from = _share;

    /// <summary>Takes the height for the part of the way that is done.</summary>
    /// <param name="moving">Whether there is more of it to come.</param>
    public int Fit(float done, bool moving)
    {
        moving &= _from != (Wanted ? 1 : 0);
        if (_moving != moving)
        {
            _moving = moving;
            DropPicture();
            PerformLayout();
        }

        _share = _from + (((Wanted ? 1 : 0) - _from) * done);
        int full = ContentHeight + _content.Margin.Vertical;
        int height = (int)MathF.Round(full * _share);
        Row.Height = height;
        Visible = height > 0;
        return height;
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int height = ContentHeight;
        int width = _fill ? Width - _content.Margin.Horizontal : _content.Width;
        int left = _fill ? _content.Margin.Left : (Width - width) / 2;

        // Out of sight above while its picture is on show: hidden, it would lose the focus.
        int top = _moving ? -height : Height - _content.Margin.Bottom - height;
        _content.SetBounds(left, top, width, height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!_moving || _content.Width <= 0 || _content.Height <= 0)
        {
            return;
        }

        if (_picture == null)
        {
            // Without an alpha channel: text drawn by GDI would leave holes in one.
            _picture = new Bitmap(_content.Width, _content.Height, PixelFormat.Format32bppRgb);
            _content.DrawToBitmap(_picture, new Rectangle(Point.Empty, _content.Size));
        }

        e.Graphics.DrawImageUnscaled(_picture, _content.Left, Height - _content.Margin.Bottom - _picture.Height);
    }

    private void DropPicture()
    {
        _picture?.Dispose();
        _picture = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DropPicture();
        }

        base.Dispose(disposing);
    }
}
