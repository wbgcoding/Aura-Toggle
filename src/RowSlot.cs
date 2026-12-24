using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// The place of one row of the window that comes and goes. The row itself always has its full size
/// here; how much of it shows is up to the window's edge, see <see cref="Curtain"/>.
/// </summary>
internal sealed class RowSlot : Panel
{
    private readonly Control _content;
    private readonly bool _fill;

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
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Wanted { get; set; }

    /// <summary>What the row needs, the gap above it included.</summary>
    public int FullHeight => ContentHeight + _content.Margin.Vertical;

    private int ContentHeight => _fill ? _content.PreferredSize.Height : _content.Height;

    /// <summary>Gives the row its full height in the layout, or none at all.</summary>
    public void Take(bool room)
    {
        Row.Height = room ? FullHeight : 0;
        Visible = room;
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int width = _fill ? Width - _content.Margin.Horizontal : _content.Width;
        int left = _fill ? _content.Margin.Left : (Width - width) / 2;
        _content.SetBounds(left, _content.Margin.Top, width, ContentHeight);
    }
}
