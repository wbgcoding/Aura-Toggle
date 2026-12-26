using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// Creates or edits one custom preset: a name plus, for every channel the machine has, a
/// built-in effect, a colour and a brightness. Saving switches the board to the preset and adds
/// it to the effect list, where it can be picked again like any built-in effect.
/// </summary>
internal sealed class CustomPresetEditor : PopupForm
{
    // Wide enough for the colour strip's nine chips, which do not shrink to fit their parent.
    private const int ContentWidth = 330;

    private readonly List<ChannelRow> _rows = new();
    private readonly Layout _root;
    private readonly Panel _scroll;
    private readonly Layout _header;
    private readonly Layout _buttons;

    private readonly TextField _name = new();
    private readonly PillButton _save = new();
    private readonly PillButton _delete = new();
    private readonly TransferButton _export = new();
    private readonly TransferButton _import = new();
    private readonly Label _transferHint = new();
    private readonly ArmedButton _deleteArm;
    private readonly Label _heading = new();
    private readonly DeleteButton _discard = new();
    private Label? _noDevices;

    /// <summary>The text of the transfer hint on show, so a language change can say it again.</summary>
    private Func<string>? _hintText;
    private string? _editing;

    /// <summary>Entries of the preset being edited whose controller has no row here (unplugged).
    /// Saving keeps them, so editing on another machine state does not drop their lighting.</summary>
    private readonly List<CustomPresetEntry> _absent = new();

    /// <summary>Only use in this editor: the tooltips on the icon-only export/import buttons.</summary>
    private readonly ThemedTip _tips = new();

    /// <summary>Every scaled distance this editor sets, so a display-scale change can put them all
    /// back at the new scale instead of leaving the rows measured for the old one.</summary>
    private readonly ScaledMetrics _metrics = new();

    /// <summary>Read once rather than on every keystroke of the name field.</summary>
    private HashSet<string> _existingNames = new();

    /// <summary>
    /// Set once Save has applied the preset, so closing does not undo it. Left false by Delete:
    /// nothing new was applied there, so the hardware still has to be put back to its own records.
    /// </summary>
    private bool _saved;

    /// <param name="preset">The preset to edit, or null to create one.</param>
    /// <param name="devices">
    /// The controllers the window already found. Passed in rather than looked up here: talking
    /// to the hardware from a constructor on the UI thread stalls the window, and a second
    /// discovery while the first one is still settling came back empty.
    /// </param>
    /// <param name="current">
    /// The lighting as it runs right now, used to seed a new preset's rows. Each row prefers
    /// what that channel itself was last set to and falls back to this global state, since the
    /// controller cannot be asked what any channel is currently running.
    /// </param>
    public CustomPresetEditor(CustomPreset? preset, List<AuraDeviceSummary> devices, AuraState current)
    {
        Devices = devices;

        AutoScaleMode = AutoScaleMode.Dpi;
        ForeColor = Theme.Text;
        Font = Theme.Ui;
        AccessibleName = Strings.CustomPresetAccessibleName;
        _metrics.Add(() =>
            Padding = new Padding(this.Scaled(16), this.Scaled(14), this.Scaled(16), this.Scaled(14)));

        _root = new Layout
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = Theme.Surface,
        };
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        // A board with a lot of channels would make this taller than the screen, so the rows
        // live in a scrolling panel and the window itself stops at the work area. Added to the
        // form before the pinned header and button row: WinForms docks the control list from its
        // last entry backwards, so the filling panel has to be the first one added if it is to
        // get what those two leave over instead of the whole client area with the header drawn
        // across it.
        _scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface };
        _scroll.Controls.Add(_root);
        Controls.Add(_scroll);

        // WinForms reaches the rows after it has told this window about a display-scale change, so
        // the spacing has to be put back when they say so too, not only when the window does.
        _root.DpiChangedAfterParent += (_, _) => Resettle();
        _root.FontChanged += (_, _) => Resettle();

        // Heading on the left, a discard button on the right: closing without saving needs a
        // visible way out, not just the Escape key. Pinned to the form itself (Dock.Top), not
        // _root, so it stays in place while only the channel rows below it scroll.
        _header = new Layout
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            BackColor = Theme.Surface,
        };
        _metrics.Add(() => _header.Margin = new Padding(0, 0, 0, this.Scaled(8)));
        _header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _header.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        Label heading = _heading;
        heading.Anchor = AnchorStyles.Left;
        heading.AutoSize = true;
        heading.Font = Theme.Heading;
        heading.ForeColor = Theme.Text;
        heading.BackColor = Theme.Surface;
        _metrics.Add(() => heading.Margin = new Padding(this.Scaled(2), this.Scaled(2), 0, 0));
        _header.Controls.Add(heading, 0, 0);

        DeleteButton discard = _discard;
        discard.Anchor = AnchorStyles.Right;
        discard.AccessibleName = Strings.CustomPresetDiscard;
        discard.Margin = new Padding(0);
        discard.Click += (_, _) => Close();
        _header.Controls.Add(discard, 1, 0);

        Controls.Add(_header);

        var nameRow = new Layout
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            BackColor = Theme.Surface,
        };
        _metrics.Add(() => nameRow.Margin = new Padding(0, 0, 0, this.Scaled(10)));
        nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        nameRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _name.Dock = DockStyle.Fill;
        _name.PlaceholderText = Strings.CustomPresetNamePlaceholder;
        _name.AccessibleName = Strings.CustomPresetNamePlaceholder;
        _name.MaxLength = AuraFiles.MaxPresetName;
        _name.Accepted += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                SaveAndClose();
                e.SuppressKeyPress = true;
            }
        };
        _name.TextChanged += (_, _) => UpdateSaveState();
        _metrics.Add(() => _name.Margin = new Padding(0, 0, this.Scaled(6), 0));
        nameRow.Controls.Add(_name, 0, 0);

        // Vertically centred against the taller name field rather than the row's default
        // top-alignment: see TextField/TransferButton's own DesignHeight for the 4 px gap.
        _export.Import = false;
        _export.AccessibleName = Strings.CustomPresetExport;
        _export.Click += (_, _) => ExportToFile();
        _metrics.Add(() => _export.Margin = new Padding(0, this.Scaled(4), this.Scaled(4), this.Scaled(4)));
        _tips.SetToolTip(_export, Strings.CustomPresetExport);
        nameRow.Controls.Add(_export, 1, 0);

        _import.Import = true;
        _import.AccessibleName = Strings.CustomPresetImport;
        _import.Click += (_, _) => ImportFromFile();
        _metrics.Add(() => _import.Margin = new Padding(0, this.Scaled(4), 0, this.Scaled(4)));
        _tips.SetToolTip(_import, Strings.CustomPresetImport);
        nameRow.Controls.Add(_import, 2, 0);

        AddRootRow(nameRow);

        _transferHint.Dock = DockStyle.Top;
        _transferHint.AutoSize = true;
        _transferHint.ForeColor = Theme.Danger;
        _transferHint.BackColor = Theme.Surface;
        _transferHint.Visible = false;
        _metrics.Add(() =>
        {
            _transferHint.MaximumSize = new Size(this.Scaled(ContentWidth - 4), 0);
            _transferHint.Margin = new Padding(this.Scaled(2), this.Scaled(6), 0, this.Scaled(10));
        });
        AddRootRow(_transferHint);

        if (devices.Count == 0)
        {
            var empty = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Text = Strings.CustomPresetNoDevices,
                ForeColor = Theme.TextMuted,
                BackColor = Theme.Surface,
            };
            _noDevices = empty;
            _metrics.Add(() => empty.Margin = new Padding(this.Scaled(2), 0, 0, this.Scaled(10)));
            AddRootRow(empty);
        }

        Dictionary<string, string> chosen = AuraChannelNames.All();

        foreach (AuraDeviceSummary device in devices)
        {
            foreach (AuraChannel channel in device.Channels)
            {
                _rows.Add(BuildChannelRow(device, channel, devices.Count > 1, chosen));
            }
        }

        // Pinned to the form itself (Dock.Bottom), not _root, so Save/Delete stay reachable even
        // when the channel rows above them need to scroll.
        _buttons = new Layout
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            BackColor = Theme.Surface,
        };
        _metrics.Add(() => _buttons.Margin = new Padding(0, this.Scaled(6), 0, 0));
        _buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _buttons.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _save.Primary = true;
        _save.Font = Theme.Action; // the one action this panel leads with, so it says so
        _save.DesignHeight = 40;
        _save.Dock = DockStyle.Left;
        _save.BackColor = Theme.Surface;
        _save.Click += (_, _) => SaveAndClose();
        _buttons.Controls.Add(_save, 0, 0);

        _delete.Text = Strings.CustomPresetDelete;
        _delete.DesignHeight = 40;
        _delete.Fill = Theme.NeutralSoft;
        _delete.ForeColor = Theme.Danger;
        _delete.BackColor = Theme.Surface;
        // No width here: ArmedButton measures the label itself and measures it again after a
        // scale change, so a fixed one reapplied afterwards would only overwrite the right answer.
        _metrics.Add(() => _delete.Margin = new Padding(this.Scaled(8), 0, 0, 0));

        _deleteArm = new ArmedButton(_delete, Strings.CustomPresetDelete, Strings.CustomPresetConfirmDelete, 16);
        _deleteArm.Confirmed += (_, _) => OnDeleteConfirmed();

        _buttons.Controls.Add(_delete, 1, 0);

        Controls.Add(_buttons);

        Refill(preset, current);

        // The window has no title bar of its own, and (like ErrorDialog) it stays open rather
        // than closing on an outside click, so it needs its own way to move. Dragged by its
        // heading, and by its own background, which is what is left of the window once the rows
        // have their say.
        WindowDrag.Enable(this, this, _header, heading);
    }

    /// <summary>The controllers this has rows for.</summary>
    public List<AuraDeviceSummary> Devices { get; }

    /// <summary>
    /// Starts over with another preset or a new one, for an editor that was built earlier or has been
    /// open before. Call before <see cref="Open"/>; the parameters are those of the constructor.
    /// </summary>
    public void Refill(CustomPreset? preset, AuraState current)
    {
        _editing = preset?.Name;
        _existingNames = AuraCustomPresets.Load().Select(p => p.Name).ToHashSet();
        _saved = false;
        _absent.Clear();
        _hintText = null;
        _deleteArm.Disarm();

        _root.SuspendLayout();
        try
        {
            _heading.Text = preset == null ? Strings.CustomPresetNew : Strings.CustomPresetEdit;
            _name.Text = preset?.Name ?? "";
            _transferHint.SetShown(false);
            _transferHint.Text = string.Empty;
            _delete.SetShown(preset != null);

            NameRows();
            Dictionary<string, ChannelLighting> remembered = AuraChannelStates.All();
            foreach (ChannelRow row in _rows)
            {
                Seed(row, current, remembered);
            }

            if (preset != null)
            {
                _absent.AddRange(preset.Entries.Where(e => !_rows.Any(r => r.DeviceKey == e.DeviceKey)));
                Fill(preset);
            }

            UpdateSaveState();
        }
        finally
        {
            _root.ResumeLayout(true);
        }

        _scroll.AutoScrollPosition = Point.Empty;
        FitToContent();
    }

    /// <summary>Puts a row on what its channel last ran, or on the board-wide state when it has never
    /// been set on its own.</summary>
    private static void Seed(ChannelRow row, AuraState current, Dictionary<string, ChannelLighting> remembered)
    {
        ChannelLighting seed = AuraChannelStates.Get(remembered, row.DeviceKey, row.Channel)
            ?? new ChannelLighting(current.Mode, current.Red, current.Green, current.Blue);

        row.Effect.ShowSelection(AuraPresets.ByMode(seed.Mode)?.Key ?? AuraPresets.All[0].Key);
        row.Colours.Colour = Color.FromArgb(seed.Red, seed.Green, seed.Blue);

        // The row's own icon previews the effect in the colour picked right below it.
        row.Effect.Colour = row.Colours.Colour;

        // A channel that has one of its own starts there, otherwise at the board-wide value.
        row.Brightness.Value = seed.Brightness == 0 ? current.Brightness : seed.Brightness;
        ShowBrightnessValue(row);
        ShowColours(row);
    }

    /// <summary>Every row under the name its channel has now, which can be changed in the window.</summary>
    private void NameRows()
    {
        Dictionary<string, string> chosen = AuraChannelNames.All();
        foreach (ChannelRow row in _rows)
        {
            row.Label = ChannelLabels.For(row.Device, row.ChannelInfo, row.NameDevice, chosen);
            row.Caption.Text = row.Label;
            row.Effect.AccessibleName = row.Label;
            row.Brightness.AccessibleName = $"{row.Label} - {Strings.SettingBrightness}";
        }
    }

    /// <summary>
    /// A preset needs a name and at least one channel. Greying the button out says so, instead of
    /// the button looking ready and then quietly doing nothing.
    /// </summary>
    private void UpdateSaveState()
    {
        // Compared as it will be stored, so a pasted line break cannot hide a clash.
        string name = AuraFiles.Caption(_name.Text.Trim(), AuraFiles.MaxPresetName);
        bool named = name.Length > 0;
        _save.Enabled = named && _rows.Count > 0;

        // Saving onto a name that already belongs to another preset replaces it, so the button
        // says that rather than "Create".
        bool replaces = named && name != _editing && _existingNames.Contains(name);

        _save.Text = replaces
            ? Strings.CustomPresetReplace
            : _editing == null ? Strings.CustomPresetCreate : Strings.CustomPresetSave;

        _save.FitToText();
    }

    private sealed class ChannelRow
    {
        public required string DeviceKey;
        public required int Channel;
        public required string Label;
        public required AuraDeviceSummary Device;
        public required AuraChannel ChannelInfo;
        public required bool NameDevice;
        public required Label Caption;
        public required Label BrightnessLabel;
        public required Select Effect;
        public required ColourStrip Colours;

        /// <summary>Label, percentage and slider together, so the row hides as one.</summary>
        public required Layout BrightnessRow;

        public required Slider Brightness;

        public required Label BrightnessValue;
    }

    /// <summary>Raised after a save or a delete, so the window behind can refresh its list.</summary>
    public event EventHandler? PresetsChanged;

    /// <summary>
    /// Raised once Save has written the preset to disk, carrying it so the window behind can
    /// actually apply it: committing what the live preview already put on the hardware, and
    /// bringing <c>state.json</c>/<c>channel-state.json</c> in step with what is now showing.
    /// Without this, saving left the board showing the new preset while every record still
    /// described the old one, and the very next unrelated action would snap it back.
    /// </summary>
    public event EventHandler<CustomPreset>? Saved;

    /// <summary>Raised once Delete has removed the preset, carrying its name, so the window
    /// behind can clear it from the active state if it was the one running.</summary>
    public event EventHandler<string>? Deleted;

    /// <summary>
    /// Raised whenever a row changes, carrying the preset as it stands. The window applies it to
    /// the hardware without recording anything, so the preset can be judged on the machine
    /// itself while it is being put together.
    /// </summary>
    public event EventHandler<CustomPreset>? PreviewRequested;

    /// <summary>Raised once the editor closes, so the lighting goes back to what it was.</summary>
    public event EventHandler? PreviewEnded;

    /// <summary>
    /// Appends one control as a new row of the single-column list, with its own AutoSize style: the
    /// rows are only known as they are built, and a row without a style is sized by whatever it
    /// happens to contain.
    /// </summary>
    private void AddRootRow(Control control)
    {
        _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _root.Controls.Add(control);
    }

    private ChannelRow BuildChannelRow(AuraDeviceSummary device, AuraChannel channel, bool nameDevice,
        Dictionary<string, string> chosen)
    {
        string label = ChannelLabels.For(device, channel, nameDevice, chosen);

        // One block per channel, and the block has to say which channel at a glance: the rows
        // below it look identical from one channel to the next. A hairline above every block but
        // the first keeps them apart once the list is long enough to scroll.
        if (_rows.Count > 0)
        {
            var rule = new Panel
            {
                Dock = DockStyle.Top,
                BackColor = Theme.Border,
            };
            _metrics.Add(() =>
            {
                rule.Height = this.Scaled(1);
                rule.Margin = new Padding(this.Scaled(2), this.Scaled(6), this.Scaled(2), 0);
            });
            AddRootRow(rule);
        }

        var caption = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Text = label,
            Font = Theme.Subheading,
            ForeColor = Theme.Text,
            BackColor = Theme.Surface,
        };
        _metrics.Add(() =>
        {
            // Wraps rather than clips: a channel can be renamed to anything up to 30 characters,
            // and in this weight that outgrows the panel well before the limit.
            // Exactly as wide as its cell: with a narrower limit every layout asks for the full
            // width again, and each time Windows is told to move a label that stays where it is.
            int side = this.Scaled(2);
            caption.MaximumSize = new Size(this.Scaled(ContentWidth) - (side * 2), 0);
            caption.Margin = new Padding(side, this.Scaled(10), side, this.Scaled(6));
        });
        AddRootRow(caption);

        var effect = new Select
        {
            Dock = DockStyle.Top,
            DesignHeight = 32,
            BackColor = Theme.Surface,
            AccessibleName = label,
        };
        _metrics.Add(() => effect.Margin = new Padding(0, 0, 0, this.Scaled(8)));
        effect.SetItems(AuraPresets.All.Select(p => new SelectItem(p.Key, p.DisplayName, p.Mode)));
        AddRootRow(effect);

        var colours = new ColourStrip
        {
            Anchor = AnchorStyles.Left,
            BackColor = Theme.Surface,
        };
        _metrics.Add(() => colours.Margin = new Padding(0, 0, 0, this.Scaled(8)));
        AddRootRow(colours);

        // Brightness per channel, laid out like the one in the window so both read the same way.
        var brightnessValue = new Label
        {
            AutoSize = true,
            ForeColor = Theme.TextMuted,
            BackColor = Theme.Surface,
        };
        _metrics.Add(() => brightnessValue.Margin = new Padding(0, 0, this.Scaled(2), this.Scaled(2)));

        var brightness = new Slider
        {
            Dock = DockStyle.Top,
            Minimum = AuraState.MinBrightness,
            Maximum = AuraState.MaxBrightness,
            AccessibleName = $"{label} - {Strings.SettingBrightness}",
            Margin = new Padding(0),
        };

        var brightnessRow = new Layout
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 2,
            BackColor = Theme.Surface,
        };
        brightnessRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        brightnessRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        brightnessRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        brightnessRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var brightnessLabel = new Label
        {
            AutoSize = true,
            Text = Strings.SettingBrightness,
            ForeColor = Theme.TextMuted,
            BackColor = Theme.Surface,
        };
        _metrics.Add(() =>
        {
            brightnessRow.Margin = new Padding(0, 0, 0, this.Scaled(10));
            brightnessLabel.Margin = new Padding(this.Scaled(2), 0, 0, this.Scaled(2));
        });
        brightnessRow.Controls.Add(brightnessLabel, 0, 0);
        brightnessRow.Controls.Add(brightnessValue, 1, 0);
        brightnessRow.Controls.Add(brightness, 0, 1);
        brightnessRow.SetColumnSpan(brightness, 2);
        AddRootRow(brightnessRow);

        var row = new ChannelRow
        {
            DeviceKey = device.Key,
            Channel = channel.Index,
            Label = label,
            Device = device,
            ChannelInfo = channel,
            NameDevice = nameDevice,
            Caption = caption,
            BrightnessLabel = brightnessLabel,
            Effect = effect,
            Colours = colours,
            BrightnessRow = brightnessRow,
            Brightness = brightness,
            BrightnessValue = brightnessValue,
        };

        brightness.ValueChanged += (_, _) => ShowBrightnessValue(row);

        // Debounced by the slider itself, so dragging it sends one switch when it settles rather
        // than one per pixel: the controller takes a few hundred ms per switch.
        brightness.ValueCommitted += (_, _) => RaisePreview();
        colours.ColourPicked += (_, _) =>
        {
            effect.Colour = colours.Colour;
            effect.Invalidate();
            RaisePreview();
        };

        effect.SelectionChanged += (_, _) => EffectChosen(row);
        return row;
    }

    /// <summary>
    /// One row's effect was picked. A firmware mode takes every other row of the same controller
    /// along, because the controller has one engine for those; a colour mode changes only its own
    /// row. The other rows are set with <see cref="Select.ShowSelection"/>, which raises nothing,
    /// so this cannot re-enter itself.
    /// </summary>
    private void EffectChosen(ChannelRow row)
    {
        Rearrange(() =>
        {
            ShowColours(row);

            if (row.Effect.Selected is { } picked && AuraPresets.Find(picked.Key) is { UsesColour: false })
            {
                foreach (ChannelRow other in _rows)
                {
                    if (other != row && other.DeviceKey == row.DeviceKey)
                    {
                        other.Effect.ShowSelection(picked.Key);
                        ShowColours(other);
                    }
                }
            }

            FitToContent();
        });
        RaisePreview();
    }

    /// <summary>
    /// Rows filled from a saved or imported preset can carry different firmware modes on one
    /// controller. The lowest channel on one of those modes decides and the other firmware rows
    /// take it; colour rows stay.
    /// </summary>
    private void NormaliseEngine()
    {
        foreach (string deviceKey in _rows.Select(r => r.DeviceKey).Distinct())
        {
            List<ChannelRow> rows = _rows.Where(r => r.DeviceKey == deviceKey).ToList();
            ChannelRow? first = rows.Where(r => IsFirmware(r)).OrderBy(r => r.Channel).FirstOrDefault();
            if (first?.Effect.Selected == null)
            {
                continue;
            }

            foreach (ChannelRow row in rows.Where(r => r != first && IsFirmware(r)))
            {
                row.Effect.ShowSelection(first.Effect.Selected.Key);
                ShowColours(row);
            }
        }
    }

    private static bool IsFirmware(ChannelRow row) =>
        row.Effect.Selected is { } picked && AuraPresets.Find(picked.Key) is { UsesColour: false };

#if REVIEW
    /// <summary>Review build: picks an effect on one row the way the list would.</summary>
    internal void ReviewPick(int rowIndex, string key)
    {
        _rows[rowIndex].Effect.ShowSelection(key);
        EffectChosen(_rows[rowIndex]);
    }

    /// <summary>Review build: the heading and the first channel's caption as shown.</summary>
    internal string ReviewTexts() => $"{_heading.Text}|{_rows[0].Caption.Text}|{_save.Text}";

    /// <summary>Review build: saves the way the Save button does.</summary>
    internal void ReviewSave() => SaveAndClose();

    /// <summary>Review build: every row's controller, channel and effect key.</summary>
    internal List<(string DeviceKey, int Channel, string Effect)> ReviewRows() =>
        _rows.Select(r => (r.DeviceKey, r.Channel, r.Effect.Selected?.Key ?? "")).ToList();
#endif

    /// <summary>
    /// The chips and the brightness only make sense for the effects that actually carry a colour:
    /// the firmware colours the rest itself and takes no brightness either.
    /// </summary>
    private static void ShowColours(ChannelRow row)
    {
        AuraPreset? preset = row.Effect.Selected == null ? null : AuraPresets.Find(row.Effect.Selected.Key);
        bool usesColour = preset?.UsesColour ?? false;

        row.Colours.SetShown(usesColour);
        row.BrightnessRow.SetShown(usesColour);
    }

    private static void ShowBrightnessValue(ChannelRow row) => row.BrightnessValue.Text =
        string.Format(CultureInfo.CurrentCulture, Strings.BrightnessValue, row.Brightness.Value);

    /// <summary>
    /// Keeps the window exactly as tall as its rows, which change with each effect. Every call
    /// before <see cref="Open"/> has run measures against <see cref="Screen.FromPoint"/> of
    /// (0, 0): wherever that lands is corrected once <see cref="Open"/> knows the real screen
    /// and re-measures against <paramref name="workingArea"/> instead.
    /// </summary>
    private void FitToContent(Rectangle? workingArea = null)
    {
        // The header and button row are pinned outside _scroll, so their preferred height
        // plus the margin that separates each from the scrolling rows, has to be added by hand;
        // only _root's height still follows from AutoSize.
        int pinned = _header.PreferredSize.Height + _header.Margin.Vertical +
            _buttons.PreferredSize.Height + _buttons.Margin.Vertical;
        int wanted = pinned + _root.PreferredSize.Height + Padding.Vertical;
        int available = (workingArea ?? Screen.FromPoint(Location).WorkingArea).Height - this.Scaled(48);
        bool scrolls = wanted > available;

        // Scaled, because this runs again on every effect change: long after WinForms scaled the
        // window for the display it opened on. Assigning the plain 96 dpi number here squeezed the
        // panel back to half its width on a 200 % screen and cut the colour chips off with it.
        // The scrollbar goes through Theme.ScrollBarWidth for the same reason:
        // SystemInformation.VerticalScrollBarWidth answers for the primary display, not for the
        // one this window is on.
        ClientSize = new Size(
            this.Scaled(ContentWidth) + Padding.Horizontal +
                (scrolls ? Theme.ScrollBarWidth(this) : 0),
            // The pinned rows never scroll, so the clamp can only take height back from _scroll:
            // never below what the header and buttons need for themselves.
            Math.Max(pinned + Padding.Vertical, Math.Min(wanted, available)));

        // This runs on every effect change, long after Open() placed the window: a row that grows
        // by its colour chips and brightness slider would otherwise push Save and Delete off the
        // bottom of the screen.
        KeepOnScreen();
    }

#if REVIEW
    /// <summary>
    /// Proves the header and button row actually stay pinned outside <see cref="_scroll"/> instead
    /// of it covering the whole client area with them drawn across it: a wrong Controls.Add order
    /// measures perfectly fine, so the layout numbers alone never caught it. Printed by
    /// <c>-review editor</c>.
    /// </summary>
    public string DescribeAnchoring()
    {
        var issues = new List<string>();
        if (_header.Bottom > _scroll.Top)
        {
            issues.Add("OVERLAP header/scroll");
        }

        if (_buttons.Top < _scroll.Bottom)
        {
            issues.Add("OVERLAP buttons/scroll");
        }

        return $"client        {ClientSize.Width}x{ClientSize.Height}" + Environment.NewLine
            + $"header        {_header.Bounds}" + Environment.NewLine
            + $"scroll        {_scroll.Bounds}" + Environment.NewLine
            + $"buttons       {_buttons.Bounds}" + Environment.NewLine
            + $"verdict       {(issues.Count > 0 ? string.Join(", ", issues) : "pinned ok")}";
    }
#endif

    /// <summary>Fills every field from an existing preset, so it can be edited.</summary>
    private void Fill(CustomPreset preset)
    {
        foreach (ChannelRow row in _rows)
        {
            CustomPresetEntry? entry = Program.ResolveEntry(preset.Entries, row.DeviceKey, row.Channel);

            if (entry == null)
            {
                continue;
            }

            row.Effect.ShowSelection(AuraPresets.ByMode(entry.Mode)?.Key ?? AuraPresets.All[0].Key);
            row.Colours.Colour = Color.FromArgb(entry.Red, entry.Green, entry.Blue);
            row.Effect.Colour = row.Colours.Colour;

            if (entry.Brightness != 0)
            {
                row.Brightness.Value = entry.Brightness;
            }

            ShowColours(row);
        }

        NormaliseEngine();
    }

    private void SaveAndClose()
    {
        // Stored exactly as every reader will see it again: a pasted tab or line break would
        // otherwise be kept here but come back as a space, so the start action and a later save
        // under the same name would no longer find this preset.
        string name = AuraFiles.Caption(_name.Text.Trim(), AuraFiles.MaxPresetName);
        if (name.Length == 0 || _rows.Count == 0)
        {
            _name.Focus();
            return;
        }

        List<CustomPresetEntry> entries = CurrentEntries();

        if (entries.Count == 0)
        {
            return;
        }

        entries.AddRange(_absent);

        CustomPreset saved;
        bool written;
        string failure = "";
        using (IDisposable guard = AuraFiles.Lock())
        {
            List<CustomPreset> presets = AuraCustomPresets.Load();
            saved = new CustomPreset(name, entries);

            // Renaming replaces the entry being edited; saving over another name overwrites it,
            // which is the expected meaning of Save here.
            presets.RemoveAll(p => p.Name == name || p.Name == _editing);
            presets.Add(saved);
            written = AuraCustomPresets.Save(presets);
            if (!written)
            {
                failure = AuraCustomPresets.SaveFailedText(presets);
            }

            if (written && _editing != null)
            {
                AuraSettings.FollowPresetRename(_editing, name);
            }
        }

        if (!written)
        {
            // Nothing reached the disk: staying open keeps the user's rows, and neither the list
            // nor the controller is told about a preset that does not exist.
            ErrorDialog.Report(new IOException(failure), "Save preset", this);
            return;
        }

        _saved = true;
        PresetsChanged?.Invoke(this, EventArgs.Empty);
        Saved?.Invoke(this, saved);
        Close();
    }

    /// <summary>The rows as preset entries, as they stand right now.</summary>
    private List<CustomPresetEntry> CurrentEntries()
    {
        var entries = new List<CustomPresetEntry>();

        foreach (ChannelRow row in _rows)
        {
            if (row.Effect.Selected == null || AuraPresets.Find(row.Effect.Selected.Key) is not AuraPreset preset)
            {
                continue;
            }

            entries.Add(new CustomPresetEntry(
                row.DeviceKey, row.Channel, row.Label, preset.Mode,
                row.Colours.Colour.R, row.Colours.Colour.G, row.Colours.Colour.B,
                // The firmware coloured effects take no brightness, so the slider is hidden for
                // them and nothing is saved rather than a value that would never be used.
                preset.UsesColour ? (byte)row.Brightness.Value : (byte)0));
        }

        return entries;
    }

    /// <summary>
    /// Writes the rows as they currently stand (not necessarily saved yet) to a file the user
    /// picks, in the same shape <c>presets.json</c> itself stores an entry in, plus a
    /// <c>kind</c>/<c>version</c> pair so <see cref="TryReadPresetFile"/> can tell it apart from
    /// any other JSON file a file picker might be pointed at.
    /// </summary>
    private void ExportToFile()
    {
        List<CustomPresetEntry> entries = CurrentEntries();
        if (entries.Count == 0)
        {
            return;
        }

        string name = _name.Text.Trim();
        using var dialog = new SaveFileDialog
        {
            Filter = Strings.FileFilterJson,
            FileName = (name.Length > 0 ? SanitiseFileName(name) : "preset") + ".json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        // Written beside the target and moved over it, so a failed write never leaves a cut-off
        // copy in place of a file that was already there. A random name, so a file of the user's
        // that happens to be called "<target>.tmp" is never overwritten or deleted.
        string temp = Path.Combine(Path.GetDirectoryName(dialog.FileName) ?? "",
            Path.GetRandomFileName() + ".tmp");
        try
        {
            using (FileStream stream = File.Create(temp))
            {
                WriteExport(stream, name, entries);
            }

            File.Move(temp, dialog.FileName, overwrite: true);
            HideTransferHint();
        }
        catch (Exception ex) when (AuraFiles.IsExpected(ex))
        {
            AuraLog.Error("PresetExport", ex);
            try
            {
                File.Delete(temp);
            }
            catch (Exception cleanup) when (AuraFiles.IsExpected(cleanup))
            {
            }

            ShowTransferHint(() => Strings.CustomPresetExportError);
        }
    }

    private static void WriteExport(Stream stream, string name, IEnumerable<CustomPresetEntry> entries)
    {
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteString("kind", "aura-preset");
        writer.WriteNumber("version", 1);
        writer.WriteString("name", name);
        writer.WriteStartArray("entries");
        foreach (CustomPresetEntry entry in entries)
        {
            writer.WriteStartObject();
            writer.WriteString("deviceKey", entry.DeviceKey);
            writer.WriteNumber("channel", entry.Channel);
            writer.WriteString("label", entry.Label);
            writer.WriteNumber("mode", entry.Mode);
            writer.WriteNumber("red", entry.Red);
            writer.WriteNumber("green", entry.Green);
            writer.WriteNumber("blue", entry.Blue);
            writer.WriteNumber("brightness", entry.Brightness);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
    }

    private static string SanitiseFileName(string name) =>
        string.Join("_", name.Split(Path.GetInvalidFileNameChars()));

    /// <summary>
    /// Reads a file <see cref="ExportToFile"/> wrote (or one written by hand to the same shape)
    /// and applies it to the open rows without saving, the same as <see cref="Fill"/> for an
    /// existing preset. A bad file leaves every row exactly as it was and says so, rather than
    /// throwing or half-applying something.
    /// </summary>
    private void ImportFromFile()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = Strings.FileFilterJson,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        List<CustomPresetEntry>? imported = TryReadPresetFile(dialog.FileName, out string? importedName);
        if (imported == null)
        {
            ShowTransferHint(() => Strings.CustomPresetImportError);
            return;
        }

        ApplyImportedEntries(imported);

        if (_name.Text.Trim().Length == 0 && importedName is { Length: > 0 })
        {
            _name.Text = importedName;
        }

        UpdateSaveState();
        HideTransferHint();
        RaisePreview();
    }

    internal static List<CustomPresetEntry>? TryReadPresetFile(string path, out string? name)
    {
        name = null;

        try
        {
            using FileStream stream = File.OpenRead(path);

            // A preset of nine channels is a few hundred bytes. Anything past this cap is not one,
            // and parsing it would pull the whole file into memory on the interface thread: the
            // file picker accepts whatever it is pointed at, including something hostile.
            if (stream.Length > AuraFiles.MaxPresetFileBytes)
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("kind", out JsonElement kindElement) ||
                kindElement.ValueKind != JsonValueKind.String || kindElement.GetString() != "aura-preset" ||
                !root.TryGetProperty("entries", out JsonElement entriesElement) ||
                entriesElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            name = AuraFiles.Caption(AuraFiles.JsonText(root, "name"), AuraFiles.MaxPresetName);

            var entries = new List<CustomPresetEntry>();
            foreach (JsonElement item in entriesElement.EnumerateArray())
            {
                if (AuraCustomPresets.ReadEntry(item) is CustomPresetEntry entry)
                {
                    entries.Add(entry);
                }
            }

            return entries.Count > 0 ? entries : null;
        }
        catch (Exception ex) when (AuraFiles.IsExpected(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// Matched by device key and channel when the file came from this same machine/profile:
    /// an exact restore. A file from a different computer never has a device key that matches
    /// anything connected here, so the best it can still offer is "the same position in the same
    /// order" instead, which is how both this editor and <see cref="ExportToFile"/> build the
    /// list. A row with nothing to match, either way, is left exactly as it already stood:
    /// "extra channels in the file are skipped, missing ones stay as they are".
    /// </summary>
    private void ApplyImportedEntries(List<CustomPresetEntry> imported)
    {
        bool sameMachine = imported.Any(e => _rows.Any(r => r.DeviceKey == e.DeviceKey));

        for (int i = 0; i < _rows.Count; i++)
        {
            ChannelRow row = _rows[i];
            CustomPresetEntry? entry = sameMachine
                ? Program.ResolveEntry(imported, row.DeviceKey, row.Channel)
                : i < imported.Count ? imported[i] : null;

            if (entry == null)
            {
                continue;
            }

            row.Effect.ShowSelection(AuraPresets.ByMode(entry.Mode)?.Key ?? AuraPresets.All[0].Key);
            row.Colours.Colour = Color.FromArgb(entry.Red, entry.Green, entry.Blue);
            row.Effect.Colour = row.Colours.Colour;

            if (entry.Brightness != 0)
            {
                row.Brightness.Value = entry.Brightness;
            }

            ShowColours(row);
        }

        NormaliseEngine();
    }

    private void ShowTransferHint(Func<string> text)
    {
        _hintText = text;
        _transferHint.Text = text();
        _transferHint.Visible = true;
        FitToContent();
    }

    /// <summary>Takes the message away together with the room it needed.</summary>
    private void HideTransferHint()
    {
        _hintText = null;
        _transferHint.Visible = false;
        _transferHint.Text = string.Empty;
        FitToContent();
    }

    /// <summary>
    /// Shows the rows as they stand on the real hardware, so the preset is judged by looking at
    /// the machine rather than at nine small icons. Nothing is written: <see cref="PreviewEnded"/>
    /// puts the lighting back when the editor closes.
    /// </summary>
    private void RaisePreview()
    {
        // A slider held while the editor closes, or moved by a key just before, reports its last value
        // only then, and that must not follow the lighting that is just being put back.
        if (!IsOpen)
        {
            return;
        }

        List<CustomPresetEntry> entries = CurrentEntries();
        if (entries.Count > 0)
        {
            PreviewRequested?.Invoke(this, new CustomPreset(_name.Text.Trim(), entries));
        }
    }

    /// <summary>The arm/confirm timing and text swap live in <see cref="ArmedButton"/>; this
    /// is just the action itself, run once the second click confirms it.</summary>
    private void OnDeleteConfirmed()
    {
        if (_editing == null)
        {
            return;
        }

        bool written;
        using (IDisposable guard = AuraFiles.Lock())
        {
            List<CustomPreset> presets = AuraCustomPresets.Load();
            presets.RemoveAll(p => p.Name == _editing);
            written = AuraCustomPresets.Save(presets);
            if (written)
            {
                AuraSettings.FollowPresetRename(_editing, null);
            }
        }

        if (!written)
        {
            // The preset is still on disk: staying open keeps it editable, and nothing behind is told it is gone.
            ErrorDialog.Report(new IOException(Strings.ErrorSaveFailed), "Delete preset", this);
            return;
        }

        // Deleted first: it clears _state.CustomPreset if this was the active one, so the render
        // PresetsChanged triggers next already reflects that instead of repainting the tray with
        // a name that is about to disappear and then never repainting again.
        Deleted?.Invoke(this, _editing);
        PresetsChanged?.Invoke(this, EventArgs.Empty);
        Close();
    }

    /// <summary>
    /// Opens next to the window. Deliberately the one popup that an outside click does not
    /// dismiss: it holds text that has not been saved yet. Escape, Save and Delete close it.
    /// </summary>
    public void Open(Point at, IWin32Window? owner)
    {
        FitToContent(Screen.FromPoint(at).WorkingArea);
        Place(at);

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

        // The rows are seeded from what each channel is already running, so the first preview is
        // usually a no-op, but not when an existing preset was loaded into them.
        RaisePreview();
    }

    /// <summary>
    /// Says everything again in the language that was just chosen: the heading, labels, tooltips,
    /// every channel's caption and effect names, then the layout, since the wording changes widths.
    /// </summary>
    public void Relocalise()
    {
        AccessibleName = Strings.CustomPresetAccessibleName;
        _heading.Text = _editing == null ? Strings.CustomPresetNew : Strings.CustomPresetEdit;
        _discard.AccessibleName = Strings.CustomPresetDiscard;
        _name.PlaceholderText = Strings.CustomPresetNamePlaceholder;
        _name.AccessibleName = Strings.CustomPresetNamePlaceholder;
        _export.AccessibleName = Strings.CustomPresetExport;
        _import.AccessibleName = Strings.CustomPresetImport;
        _tips.SetToolTip(_export, Strings.CustomPresetExport);
        _tips.SetToolTip(_import, Strings.CustomPresetImport);

        if (_hintText != null)
        {
            _transferHint.Text = _hintText();
        }

        if (_noDevices != null)
        {
            _noDevices.Text = Strings.CustomPresetNoDevices;
        }

        NameRows();
        foreach (ChannelRow row in _rows)
        {
            row.Effect.SetItems(AuraPresets.All.Select(p => new SelectItem(p.Key, p.DisplayName, p.Mode)));
            row.Colours.AccessibleName = Strings.ColourAccessibleName;
            row.BrightnessLabel.Text = Strings.SettingBrightness;
            ShowBrightnessValue(row);
        }

        _deleteArm.Relabel(Strings.CustomPresetDelete, Strings.CustomPresetConfirmDelete);
        UpdateSaveState();
        _metrics.Reapply();
        FitToContent();
    }

    /// <summary>Dragged onto a display with a different scale: the height and width this was
    /// fitted to belong to the one it came from.</summary>
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Resettle();
    }

    /// <summary>Every row's spacing back at the current scale, then the window fitted to what that
    /// measures: queued, since WinForms is still working through its own rescale.</summary>
    private void Resettle()
    {
        if (!IsHandleCreated || IsDisposed)
        {
            return;
        }

        BeginInvoke(() =>
        {
            if (!IsDisposed)
            {
                _metrics.Reapply();
                FitToContent();
            }
        });
    }

    protected override void OnDeparted(EventArgs e)
    {
        base.OnDeparted(e);

        // Saving already applied and recorded the preset; anything else leaves the preview on the
        // hardware and nothing on record, so the lighting has to be put back.
        if (!_saved)
        {
            PreviewEnded?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            Close();
            e.Handled = true;
        }

        // Enter is handled by the name field itself (TextField.Accepted): this form only holds
        // the field, so its own Focused is never true while the caret is in it.
        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _deleteArm.Dispose();
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }
}
