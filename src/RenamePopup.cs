using System;
using System.Drawing;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// Small popup to give one channel a name of its own. Not modal: a click anywhere else
/// dismisses it without saving, same as every popup here except the preset editor.
/// </summary>
internal sealed class RenamePopup : PopupForm
{
    private const int Pad = 14;
    private const int FieldWidth = 200;

    private readonly TextField _name = new();
    private readonly PillButton _save = new();
    private readonly PillButton _reset = new();
    private readonly ArmedButton _resetArm;

    public RenamePopup(string currentName)
    {
        ForeColor = Theme.Text;
        Font = Theme.Ui;

        // The popup has no title bar and the field no label beside it, so without this a screen
        // reader announces an unnamed edit box: every other surface here names its controls.
        AccessibleName = Strings.ChannelRenameAccessibleName;
        _name.AccessibleName = Strings.ChannelRenameAccessibleName;
        _name.Text = currentName;
        _name.MaxLength = AuraFiles.MaxChannelName;
        _name.Accepted += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                Commit();
                e.SuppressKeyPress = true;
            }
        };
        Controls.Add(_name);

        _save.Text = Strings.ChannelRenameSave;
        _save.Primary = true;
        _save.DesignHeight = 30;
        _save.Click += (_, _) => Commit();
        Controls.Add(_save);

        _reset.Text = Strings.ChannelRenameReset;
        _reset.DesignHeight = 30;
        _reset.Fill = Theme.NeutralSoft;
        _reset.ForeColor = Theme.Danger;
        // Throws the channel's own name away: arms on the first click like every other
        // destructive button here, instead of acting on a single one.
        _resetArm = new ArmedButton(_reset, Strings.ChannelRenameReset, Strings.ChannelRenameResetConfirm, Pad);
        _resetArm.Confirmed += (_, _) =>
        {
            Renamed?.Invoke(this, "");
            Close();
        };
        // The armed label is wider than the idle one: re-run layout whenever ArmedButton
        // changes it, so the popup keeps fitting instead of clipping or overlapping Save.
        _reset.TextChanged += (_, _) => Reflow();
        Controls.Add(_reset);

        Reflow();
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    /// <summary>Sizes and places every control from the 96 dpi constants: no hand-painted
    /// geometry of its own like <see cref="ColourPickerPopup"/>, just controls to lay out.</summary>
    private void Reflow()
    {
        int pad = this.Scaled(Pad);
        int gap = this.Scaled(10);

        _name.Location = new Point(pad, pad);
        _name.Width = this.Scaled(FieldWidth);

        _save.Location = new Point(pad, _name.Bottom + gap);
        _save.FitToText(16);

        _reset.FitToText(14);

        // Placed and sized after both buttons know their own width, so "Zurücksetzen" is neither
        // clipped nor overlapping Save.
        _reset.Location = new Point(_save.Right + this.Scaled(8), _name.Bottom + gap);
        ClientSize = new Size(
            Math.Max(pad + this.Scaled(FieldWidth) + pad, _reset.Right + pad),
            _reset.Bottom + pad);
        _name.Width = ClientSize.Width - (pad * 2);

        KeepOnScreen();
    }

    /// <summary>Dragged onto a display with a different scale: every position and size above was
    /// computed for the one it came from.</summary>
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

    /// <summary>Raised with the new name, or an empty one when Reset was chosen.</summary>
    public event EventHandler<string>? Renamed;

    private void Commit()
    {
        Renamed?.Invoke(this, _name.Text.Trim());
        Close();
    }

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
        _name.FocusInput();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        CloseAfterDeactivate();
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

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics);
        e.Graphics.Clear(Theme.Surface);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _resetArm.Dispose();
        }

        base.Dispose(disposing);
    }
}
