using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// The small panel behind the gear. Every switch applies straight away: there is no OK
/// button, because there is nothing here worth confirming.
/// </summary>
internal sealed class SettingsPopup : PopupForm
{
    private readonly ToggleSwitch _minimiseOnClose = new();
    private readonly ToggleSwitch _alwaysOnTop = new();
    private readonly ToggleSwitch _animate = new();
    private readonly ToggleSwitch _hotkeyEnabled = new();
    private readonly PillButton _hotkeyRecord = new();
    private readonly Label _hotkeyHint;
    private readonly ToggleSwitch _autoStart = new();
    private readonly Select _startAction = new();
    private readonly ToggleSwitch _closeAfterStart = new();
    private readonly Select _language = new();
    private readonly PillButton _reset = new();
    private readonly ArmedButton _resetArm;
    private readonly Label _startActionLabel;
    private readonly Label _closeAfterStartLabel;
    private readonly Layout _layout;
    private readonly ThemedTip _tips = new();

    private bool _childOpen;
    private bool _recordingHotkey;
    private bool _syncingAutoStart;
    private int _pendingHotkey;

    /// <summary>
    /// <see cref="Environment.TickCount64"/> of the last change this panel itself applied: a
    /// switch's own <c>Changed</c> handler in <see cref="ToggleForm"/> can reassign
    /// <c>TopMost</c> or otherwise touch the main window, and Windows activates that window for
    /// some of those touches without <c>SWP_NOACTIVATE</c>. <see cref="OnDeactivate"/> treats an
    /// activation this soon after as the panel's own change stealing focus back, not the user
    /// clicking away.
    /// </summary>
    private long _appliedAt;

    private const int ReactivateWindowMs = 300;

    /// <summary>Every scaled distance this panel sets, so a display-scale change can put them all
    /// back at the new scale instead of leaving the rows measured for the old one.</summary>
    private readonly ScaledMetrics _metrics = new();

    /// <summary>
    /// Where <see cref="Open"/> was told to put the panel's right edge and top, and the monitor to
    /// clamp both against. Kept because the panel is re-fitted after it has been placed (a monitor
    /// at a different scale than the one the panel was created on hands back a different width)
    /// and every one of those re-fits has to put the right edge back on the same screen coordinate.
    /// </summary>
    private Point _anchor;

    private Rectangle _anchorScreen;

    private bool _anchored;

#if REVIEW
    /// <summary>Review mode only: the percentage of its measured width the panel is fitted to,
    /// standing in for the resize a move to a differently scaled monitor triggers.</summary>
    private int _reviewWidthPercent = 100;
#endif

    public SettingsPopup(AuraSettings settings)
    {
        Settings = settings;
        _pendingHotkey = settings.Hotkey;

        AutoScaleMode = AutoScaleMode.Dpi;
        ForeColor = Theme.Text;
        Font = Theme.Ui;
        _metrics.Add(() =>
            Padding = new Padding(this.Scaled(14), this.Scaled(12), this.Scaled(14), this.Scaled(12)));

        _layout = new Layout
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 14,
            BackColor = Theme.Surface,
        };
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int row = 0; row < _layout.RowCount; row++)
        {
            _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        AddHeading(0, () => Strings.SettingsGroupWindow);
        AddSwitch(1, () => Strings.SettingMinimiseOnClose, _minimiseOnClose, settings.MinimiseOnClose);
        AddSwitch(2, () => Strings.SettingAlwaysOnTop, _alwaysOnTop, settings.AlwaysOnTop);
        AddSwitch(3, () => Strings.SettingAnimate, _animate, settings.Animate);

        AddHeading(4, () => Strings.SettingsGroupStart);
        AddSwitch(5, () => Strings.SettingAutoStart, _autoStart, AuraSettings.AutoStart);
        TakeBoardColour();
        _startActionLabel = AddSelect(6, _startAction, () => Strings.SettingStartAction, StartActions(),
            settings.StartAction, indent: 1);
        _closeAfterStartLabel = AddSwitch(7, () => Strings.SettingCloseAfterStart, _closeAfterStart,
            settings.CloseAfterStart, indent: 2);
        UpdateStartActionVisibility();

        AddHeading(8, () => Strings.SettingsGroupGeneral);
        AddSelect(9, _language, () => Strings.SettingLanguage, Languages(), settings.Language);
        _metrics.Add(FitSelects);
        AddSwitch(10, () => Strings.SettingHotkey, _hotkeyEnabled, settings.HotkeyEnabled);
        AddButton(11, _hotkeyRecord, HotkeyText(_pendingHotkey), Theme.NeutralSoft, Theme.Text, indent: 1);
        _hotkeyRecord.Visible = settings.HotkeyEnabled;
        _hotkeyHint = AddNote(12, () => Strings.SettingHotkeyConflict);
        _hotkeyHint.ForeColor = Theme.Danger;
        _hotkeyHint.Visible = false;

        AddButton(13, _reset, Strings.SettingReset, Theme.NeutralSoft, Theme.Danger, above: 14);

        Controls.Add(_layout);

        _layout.DpiChangedAfterParent += (_, _) => Resettle();
        _layout.FontChanged += (_, _) => Resettle();

        _minimiseOnClose.CheckedChanged += (_, _) => Apply();
        _alwaysOnTop.CheckedChanged += (_, _) => Apply();
        _animate.CheckedChanged += (_, _) => Apply();
        _hotkeyEnabled.CheckedChanged += (_, _) => Apply();
        _closeAfterStart.CheckedChanged += (_, _) => Apply();
        _hotkeyRecord.Click += (_, _) => StartRecordingHotkey();
        _autoStart.CheckedChanged += (_, _) =>
        {
            if (_syncingAutoStart)
            {
                return;
            }

            _appliedAt = Environment.TickCount64;
            AuraSettings.AutoStart = _autoStart.Checked;

            // A locked down machine can refuse the Run key without a word; show what is really
            // stored rather than the click, so the switch never claims an autostart that is not there.
            bool actual = AuraSettings.AutoStart;
            if (actual != _autoStart.Checked)
            {
                _syncingAutoStart = true;
                try
                {
                    _autoStart.Checked = actual;
                }
                finally
                {
                    _syncingAutoStart = false;
                }
            }

            Rearrange(() =>
            {
                UpdateStartActionVisibility();
                FitToContent();
            });
        };

        _resetArm = new ArmedButton(_reset, Strings.SettingReset, Strings.SettingResetConfirm);
        _resetArm.Confirmed += (_, _) => OnResetConfirmed();

        FitToContent();
    }

    /// <summary>
    /// Takes up what is stored now, for a panel that was built earlier or has been open before. Call
    /// before <see cref="Open"/>.
    /// </summary>
    public void Refill(AuraSettings settings)
    {
        Settings = settings;
        _pendingHotkey = settings.Hotkey;
        _recordingHotkey = false;
        _childOpen = false;
        _appliedAt = 0;
        Enabled = true;
        _reset.Enabled = !_resetting;
        _resetArm.Disarm();

        _layout.SuspendLayout();
        try
        {
            _minimiseOnClose.Checked = settings.MinimiseOnClose;
            _alwaysOnTop.Checked = settings.AlwaysOnTop;
            _animate.Checked = settings.Animate;
            _autoStart.Checked = AuraSettings.AutoStart;
            _closeAfterStart.Checked = settings.CloseAfterStart;
            _hotkeyEnabled.Checked = settings.HotkeyEnabled;

            // The language may have changed since, and so may the list of presets.
            TakeBoardColour();
            RefreshLanguage();
            _startAction.ShowSelection(settings.StartAction);
            _language.ShowSelection(settings.Language);

            _hotkeyRecord.SetShown(settings.HotkeyEnabled);
            _hotkeyHint.SetShown(false);
            UpdateStartActionVisibility();
        }
        finally
        {
            _layout.ResumeLayout(true);
        }
    }

    /// <summary>
    /// The built-in effects are applied in the colour the board was last given, so that is the
    /// colour their icons are drawn in: the default white vanishes on the light panel.
    /// </summary>
    private void TakeBoardColour()
    {
        AuraState current = AuraState.Load();
        _startAction.Colour = Color.FromArgb(current.Red, current.Green, current.Blue);
    }

    /// <summary>
    /// Width measured too, not just height: the labels are translated and do not ellipsise, so a
    /// fixed 276 would clip the longer German ones once the font grows with the display scale. Called
    /// again whenever a row is shown or hidden: the hotkey field only exists while the switch
    /// above it is on, and an empty row leaves the panel taller than it needs to be.
    /// </summary>
    private void FitToContent()
    {
        int width = Math.Max(this.Scaled(276), _layout.PreferredSize.Width + Padding.Horizontal);

#if REVIEW
        width = width * _reviewWidthPercent / 100;
#endif

        ClientSize = new Size(width, _layout.PreferredSize.Height + Padding.Vertical);

        // Every re-fit puts the right edge back where Open() asked for it, rather than leaving the
        // left one where a differently sized panel had been placed. Two things resize the panel
        // after it was placed: switching the hotkey on adds a whole row (near the bottom of the
        // screen that pushes Reset under the taskbar), and being shown on a monitor at
        // another scale than the one it was created on re-fits it at that scale. The second one
        // matters most: the panel is placed at its old, narrower width and then grows rightwards
        // past the window. Before the first Open
        // there is no anchor to hold yet, so the panel only has to stay on screen.
        if (_anchored)
        {
            PlaceAtAnchor();
        }
        else
        {
            // No horizontal margin, same reason as Open() below: re-clamping with the default
            // margin would pull the panel back off the window edge it was lined up with.
            KeepOnScreen(horizontalMargin: 0);
        }
    }

    /// <summary>
    /// The start action can only ever fire on a real Windows-startup launch, so the row is dead
    /// weight while autostart is off: same reasoning as the hotkey row only existing while its
    /// own switch is on. Closing after the start lighting only means something once there is a
    /// start lighting to set.
    /// </summary>
    private void UpdateStartActionVisibility()
    {
        _startActionLabel.SetShown(_autoStart.Checked);
        _startAction.SetShown(_autoStart.Checked);

        bool closeApplies = _autoStart.Checked &&
            (_startAction.Selected?.Key ?? AuraSettings.StartActionNone) != AuraSettings.StartActionNone;
        _closeAfterStartLabel.SetShown(closeApplies);
        _closeAfterStart.SetShown(closeApplies);

        // A copy that closes after setting the lighting is not around to receive the hotkey. Said
        // on the switch that causes it, and only while there is a hotkey to lose.
        string note = _hotkeyEnabled.Checked ? Strings.SettingCloseAfterStartHotkeyNote : "";
        _tips.SetToolTip(_closeAfterStartLabel, note);
        _tips.SetToolTip(_closeAfterStart, note);
        _closeAfterStart.AccessibleDescription = note;
    }

    public AuraSettings Settings { get; private set; }

    /// <summary>Raised whenever a switch is flipped, because there is no OK button.</summary>
    public event EventHandler<AuraSettings>? Changed;

    /// <summary>
    /// Raised after the stored files are gone, so the window behind this panel can reload
    /// its own copies of them and repaint: resetting is not worth a restart.
    /// </summary>
    public event EventHandler? Reset;

    private static IEnumerable<SelectItem> Languages()
    {
        yield return new SelectItem(AuraSettings.LanguageAuto, Strings.LanguageAuto, null);

        // Each language named in itself, never translated: someone who opened the tool in a
        // language they cannot read has to be able to find their own in this list. The name comes
        // out of that language's own resource file, so it is the one place it can go stale.
        foreach ((string code, string _) in Strings.Offered)
        {
            yield return new SelectItem(code, Strings.InLanguage("LanguageName", code), null);
        }
    }

    private static IEnumerable<SelectItem> StartActions()
    {
        yield return new SelectItem(AuraSettings.StartActionNone, Strings.StartActionNone, null);
        yield return new SelectItem(AuraSettings.StartActionOff, Strings.StartActionOff, 0);

        foreach (AuraPreset preset in AuraPresets.All)
        {
            yield return new SelectItem(preset.Key, preset.DisplayName, preset.Mode);
        }

        // The user's own presets after the built-in effects, drawn with their colours the same way
        // the main window's effect list shows them.
        foreach (CustomPreset preset in AuraCustomPresets.Load())
        {
            yield return new SelectItem(AuraSettings.CustomStartAction(preset.Name), preset.Name, null,
                preset.Entries.Select(e => Color.FromArgb(e.Red, e.Green, e.Blue)).ToArray());
        }
    }

    /// <summary>
    /// One re-localisation step per text a row shows, registered where the row is built so that a
    /// row added later cannot be left out of <see cref="RefreshLanguage"/>.
    /// </summary>
    private readonly List<Action> _relocalise = new();

    private const int IndentAt96 = 14;

    /// <summary>Names the group of rows below it.</summary>
    private void AddHeading(int row, Func<string> text)
    {
        Label heading = AddNote(row, text, above: row == 0 ? 0 : 12, below: 4, indent: 0);
        heading.Font = Theme.Subheading;
        heading.ForeColor = Theme.Text;
    }

    private Label AddNote(int row, Func<string> text, int above = 6, int below = 0, int indent = 2)
    {
        var label = new Label
        {
            AutoSize = true,
            Text = text(),
            ForeColor = Theme.TextMuted,
            BackColor = Theme.Surface,
        };

        _metrics.Add(() =>
        {
            // Set once with its final value: a second metric on top would move every row below
            // there and back each time the panel opens.
            label.Margin = new Padding(this.Scaled(indent), this.Scaled(above), 0, this.Scaled(below));
            label.MaximumSize = new Size(this.Scaled(300), 0);
        });
        _relocalise.Add(() => label.Text = text());

        _layout.Controls.Add(label, 0, row);
        _layout.SetColumnSpan(label, 2);
        return label;
    }

    /// <param name="indent">How many rows this one depends on, each a step to the right.</param>
    private Label AddRowLabel(int row, Func<string> text, int indent)
    {
        var label = new Label
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Text = text(),
            ForeColor = Theme.Text,
            BackColor = Theme.Surface,
        };

        _metrics.Add(() => label.Margin =
            new Padding(this.Scaled(2 + (indent * IndentAt96)), this.Scaled(5), 0, this.Scaled(5)));
        _relocalise.Add(() => label.Text = text());
        _layout.Controls.Add(label, 0, row);
        return label;
    }

    private Label AddSelect(int row, Select select, Func<string> name, IEnumerable<SelectItem> items, string selected,
        int indent = 0)
    {
        Label label = AddRowLabel(row, name, indent);

        select.Anchor = AnchorStyles.Right;
        select.DesignHeight = 30;
        _metrics.Add(() => select.Margin = new Padding(this.Scaled(10), this.Scaled(3), 0, this.Scaled(3)));
        select.BackColor = Theme.Surface;

        // Its label is a separate control, so the drop down has to carry the text itself or a
        // screen reader announces an unnamed combo box: same reasoning as AddSwitch below.
        select.AccessibleName = name();
        _relocalise.Add(() => select.AccessibleName = name());
        select.SetItems(items);
        select.ShowSelection(selected);
        select.SelectionChanged += (_, _) => Apply();
        select.PopupOpening += (_, _) => _childOpen = true;
        select.PopupClosed += (_, _) =>
        {
            _childOpen = false;

            // Never away from another program that was clicked while the list was open.
            if (ActiveForm != null)
            {
                Activate();
            }

            TakeFocusOrClose();
        };

        _layout.Controls.Add(select, 1, row);
        return label;
    }

    /// <summary>
    /// Both drop downs share one width, wide enough for every built-in name in the language shown.
    /// Only a long preset name is shortened, and its list still opens wide enough to read it.
    /// </summary>
    private void FitSelects()
    {
        int widest = Math.Max(_startAction.PreferredWidthForItems(), _language.PreferredWidthForItems(withIcon: false));
        int width = Math.Clamp(widest, this.Scaled(158), this.Scaled(230));
        foreach (Select select in new[] { _startAction, _language })
        {
            select.Width = width;
            select.PopupWidth = select.PreferredPopupWidth();
        }
    }

    private Label AddSwitch(int row, Func<string> text, ToggleSwitch toggle, bool value, int indent = 0)
    {
        Label label = AddRowLabel(row, text, indent);

        toggle.Checked = value;
        toggle.BackColor = Theme.Surface;
        toggle.Anchor = AnchorStyles.Right;
        _metrics.Add(() => toggle.Margin = new Padding(this.Scaled(10), this.Scaled(2), 0, this.Scaled(2)));

        // The switch and its label are separate controls, so the switch has to carry the text
        // itself or a screen reader announces an unnamed checkbox.
        toggle.AccessibleName = text();
        _relocalise.Add(() => toggle.AccessibleName = text());
        _layout.Controls.Add(toggle, 1, row);
        return label;
    }

    private void AddButton(int row, PillButton button, string text, Color fill, Color fore, int indent = 0,
        int above = 4)
    {
        button.Text = text;
        button.Fill = fill;
        button.ForeColor = fore;
        button.Dock = DockStyle.Top;
        button.DesignHeight = 30;
        _metrics.Add(() => button.Margin =
            new Padding(this.Scaled(2 + (indent * IndentAt96)), this.Scaled(above), 0, 0));

        _layout.Controls.Add(button, 0, row);
        _layout.SetColumnSpan(button, 2);
    }

    private bool _resetting;

    /// <summary>The arm/confirm timing and text swap live in <see cref="ArmedButton"/>; this
    /// is just the action itself, run once the second click confirms it.</summary>
    private async void OnResetConfirmed()
    {
        // ResetAll waits for a switch that is still talking to the controller, which can take
        // seconds; the window stays responsive meanwhile.
        _reset.Enabled = false;
        _resetting = true;
        AuraFiles.ResetResult result = await System.Threading.Tasks.Task.Run(AuraFiles.ResetAll);
        _resetting = false;
        if (result is AuraFiles.ResetResult.BackupFailed or AuraFiles.ResetResult.Busy)
        {
            // Nothing was deleted, so the Run key, the window and the settings all stay as they
            // are; the user is told why and can try again. The popup can be gone by now (it
            // closes when it loses the activation), and the news must not go with it.
            string message = result == AuraFiles.ResetResult.Busy
                ? Strings.ErrorControllerBusy
                : Strings.ErrorResetBackupFailed;
            if (!IsOpen)
            {
                ErrorDialog.Report(new IOException(message), "Reset", null);
            }
            else
            {
                _reset.Enabled = true;
                ShowResetError(message);
            }

            return;
        }

        // Not one of the stored files ResetAll clears (it lives in the registry) but it is
        // still one of the switches on this very panel, so "reset settings" leaving it on was as
        // inconsistent as leaving the language or the hotkey behind.
        AuraSettings.AutoStart = false;

        Reset?.Invoke(this, EventArgs.Empty);
        if (!IsOpen)
        {
            if (result == AuraFiles.ResetResult.Incomplete)
            {
                ErrorDialog.Report(new IOException(Strings.ErrorResetIncomplete), "Reset", null);
            }

            return;
        }

        _reset.Enabled = true;
        if (result == AuraFiles.ResetResult.Incomplete)
        {
            // What could be deleted is gone and the window has picked that up; the user hears
            // about the rest instead of finding out later.
            // The switches still show the old values and each writes all of them back, so none
            // may be touched until the panel closes together with the message.
            Enabled = false;
            ShowResetError(Strings.ErrorResetIncomplete);
            return;
        }

        Close();
    }

    private void ShowResetError(string message)
    {
        // Held open while the dialog is up: it is owned by this panel, and the panel losing
        // the activation to it would otherwise close it, and the dialog with it.
        _childOpen = true;
        ErrorDialog? dialog = ErrorDialog.Report(new IOException(message), "Reset", this,
            onClosed: () =>
            {
                _childOpen = false;
                if (!IsDisposed)
                {
                    Close();
                }
            });
        _childOpen = dialog != null;
    }

    /// <summary>Puts the button into "waiting for a key" mode; the next non-modifier key with at
    /// least one modifier held becomes the new combination. Escape cancels.</summary>
    private void StartRecordingHotkey()
    {
        _appliedAt = Environment.TickCount64;
        _recordingHotkey = true;
        _hotkeyHint.Visible = false;
        _hotkeyRecord.Text = Strings.HotkeyRecordPrompt;
    }

    private void CancelRecordingHotkey()
    {
        _recordingHotkey = false;
        _hotkeyRecord.Text = HotkeyText(_pendingHotkey);
    }

    /// <summary>"Ctrl+Alt+L": Win is packed and recognised like the others, but not offered by
    /// the recorder: Windows itself intercepts most Win combinations before a WinForms KeyDown
    /// ever sees them, which would make half the recorded combinations silently not work.</summary>
    private static string HotkeyText(int packed)
    {
        int modifiers = HotKey.Modifiers(packed);
        var parts = new List<string>();

        if ((modifiers & HotKey.ModControl) != 0)
        {
            parts.Add(Strings.HotkeyModifierControl);
        }

        if ((modifiers & HotKey.ModAlt) != 0)
        {
            parts.Add(Strings.HotkeyModifierAlt);
        }

        if ((modifiers & HotKey.ModShift) != 0)
        {
            parts.Add(Strings.HotkeyModifierShift);
        }

        if ((modifiers & HotKey.ModWin) != 0)
        {
            parts.Add(Strings.HotkeyModifierWin);
        }

        parts.Add(HotKey.KeyName(HotKey.VirtualKey(packed)));
        return string.Join("+", parts);
    }

    /// <summary>
    /// Called by <see cref="ToggleForm"/> when registering the new combination failed: already
    /// in use elsewhere. Puts the panel back on the switch and combination that still work
    /// rather than pretending the new one took.
    /// </summary>
    public void ShowHotkeyConflict(bool enabled, int hotkey)
    {
        _pendingHotkey = hotkey;
        _hotkeyRecord.Text = HotkeyText(hotkey);
        if (_hotkeyEnabled.Checked != enabled)
        {
            _hotkeyEnabled.Checked = enabled;
        }

        Rearrange(() =>
        {
            _hotkeyRecord.Visible = enabled;
            _hotkeyHint.Visible = true;
            // Setting Checked raises no event, so the close note that depends on the
            // hotkey switch has to be refreshed here before the height is fitted.
            UpdateStartActionVisibility();
            FitToContent();
        });
    }

    private void Apply()
    {
        _appliedAt = Environment.TickCount64;
        bool languageChanged = Settings.Language != (_language.Selected?.Key ?? AuraSettings.LanguageAuto);
        if (_recordingHotkey && !_hotkeyEnabled.Checked)
        {
            CancelRecordingHotkey();
        }

        Rearrange(() =>
        {
            _hotkeyHint.Visible = false;
            _hotkeyRecord.Visible = _hotkeyEnabled.Checked;
            UpdateStartActionVisibility();
            FitToContent();
        });

        // Reloaded and merged under the same lock every other settings writer uses, rather than
        // building on this popup's own possibly-stale Settings snapshot: a window-position save
        // can write independently while this popup is open, and landing between two Apply() calls
        // would otherwise be overwritten right back out (the field it just wrote reverted to
        // whatever this popup had in memory).
        using (AuraFiles.Lock())
        {
            Settings = AuraSettings.Load() with
            {
                MinimiseOnClose = _minimiseOnClose.Checked,
                Animate = _animate.Checked,
                AlwaysOnTop = _alwaysOnTop.Checked,
                StartAction = _startAction.Selected?.Key ?? AuraSettings.StartActionNone,
                CloseAfterStart = _closeAfterStart.Checked,
                Language = _language.Selected?.Key ?? AuraSettings.LanguageAuto,
                HotkeyEnabled = _hotkeyEnabled.Checked,
                Hotkey = _pendingHotkey,
            };
            Settings.Save();
        }

        if (languageChanged)
        {
            // Relocalises this panel in place: closing it here would undo exactly the click
            // that just chose the new language.
            Strings.Override = Settings.Language;
            Rearrange(RefreshLanguage);
        }

        Changed?.Invoke(this, Settings);
    }

    private void RefreshLanguage()
    {
        foreach (Action relocalise in _relocalise)
        {
            relocalise();
        }

        // What is not a plain label or switch: the key being recorded, the arm/confirm button and
        // the drop downs, whose item names are translated too.
        _hotkeyRecord.Text = _recordingHotkey ? Strings.HotkeyRecordPrompt : HotkeyText(_pendingHotkey);
        _resetArm.Relabel(Strings.SettingReset, Strings.SettingResetConfirm);

        string selectedAction = _startAction.Selected?.Key ?? AuraSettings.StartActionNone;
        _startAction.SetItems(StartActions());
        _startAction.ShowSelection(selectedAction);

        string selectedLanguage = _language.Selected?.Key ?? AuraSettings.LanguageAuto;
        _language.SetItems(Languages());
        _language.ShowSelection(selectedLanguage);

        UpdateStartActionVisibility(); // its tooltip is translated too
        FitSelects();
        FitToContent();
    }

    /// <summary>
    /// Opens the panel below the gear. It is deliberately not modal: clicking anywhere else,
    /// including the window behind it, dismisses it.
    /// </summary>
    public void Open(Point at, IWin32Window owner, Control? opener = null)
    {
        // Right edge on at.X, which already sits a few pixels inside the window's own right edge
        // (see ToggleForm.OnSettingsClick), so the panel covers the button below the gear whole and
        // keeps exactly that gap, never more: no extra horizontal screen margin on top of it.
        //
        // The screen to clamp against is resolved from the owner window itself, not from this
        // already-shifted point: on a monitor placed to the left of the one the window is really
        // on, subtracting this panel's own width from at.X can walk the point onto that other
        // monitor, and clamping against ITS bounds is what put the panel nowhere near the gear at
        // all: roughly centred under it with most of it hanging off the window, on exactly one
        // monitor in a multi-monitor layout and nowhere else, which is what made it so easy to
        // miss until someone had that layout.
        Opener = opener;
        _anchor = at;
        _anchorScreen = Screen.FromHandle(owner.Handle).WorkingArea;
        _anchored = true;

        // Created hidden at the spot first, so the window exists on the owner's monitor and has
        // that monitor's scale; then fitted and placed at it, and only then shown. Shown straight
        // away, it appeared at the size and place it had been built for and was re-fitted on the
        // screen a moment later: a panel that opened small and in the wrong spot, then jumped.
        PlaceAtAnchor();
        if (!IsHandleCreated)
        {
            CreateHandle();
        }

        _layout.SuspendLayout();
        try
        {
            _metrics.Reapply();
        }
        finally
        {
            _layout.ResumeLayout(true);
        }

        FitToContent();
        Show(owner);
        Activate();
    }

    /// <summary>
    /// Puts the panel's right edge back on the screen coordinate <see cref="Open"/> was given, at
    /// whatever width the panel currently has.
    /// </summary>
    private void PlaceAtAnchor() =>
        Place(new Point(_anchor.X - Width, _anchor.Y), horizontalMargin: 0, screen: _anchorScreen);

#if REVIEW
    /// <summary>Surface tool only: the start lighting list, opened the way a click does.</summary>
    internal void OpenStartActionsForReview() => _startAction.OpenForReview();

    /// <summary>Surface tool only: flips one switch the way a click does.</summary>
    internal void FlipForReview(string name) => (name switch
    {
        "autostart" => _autoStart,
        "hotkey" => _hotkeyEnabled,
        "minimise" => _minimiseOnClose,
        "ontop" => _alwaysOnTop,
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    }).AccessibilityObject.DoDefaultAction();

    /// <summary>
    /// Review mode only: re-fits the panel at <paramref name="percent"/> of its measured width, the
    /// way a move onto a monitor at another scale does. It shows whether a resize after
    /// placement keeps the right edge against the window instead of walking the panel out from
    /// under the gear.
    /// </summary>
    internal void RefitForReview(int percent)
    {
        _reviewWidthPercent = percent;
        FitToContent();
    }

    /// <summary>
    /// Set only by <see cref="Program"/>'s review mode: with nothing else on screen to hold
    /// focus first, anything stealing it before the user gets to look (another window, another
    /// process) would otherwise close the panel before it is ever seen.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool KeepOpenOnDeactivate { private get; set; }
#endif

    /// <summary>Dragged onto a display with a different scale: the size this was fitted to
    /// belongs to the one it came from.</summary>
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Resettle();
    }

    /// <summary>
    /// Puts every row's spacing back at the current scale, then fits the panel to what that
    /// measures. Also hung on the rows' own dpi and font changes, not just this window's: WinForms
    /// reaches the children after it has told the window, and a panel fitted in between is fitted
    /// to the display it came from.
    /// </summary>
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

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);

        // A child popup (an effect list, the preset editor) is a window of its own; opening
        // one must not dismiss this panel.
#if REVIEW
        if (KeepOpenOnDeactivate)
        {
            return;
        }
#endif

        if (_childOpen)
        {
            return;
        }

        // One of this panel's own switches just touched the main window (TopMost above all) and
        // that activated it instead of the user clicking away: reclaim activation instead of
        // reading it as a dismissal. Reset itself is exempt: closing there is the action, not an
        // option, same as the comment above already treats a child popup.
        if (Environment.TickCount64 - _appliedAt < ReactivateWindowMs)
        {
            TakeFocusOrClose();
            return;
        }

        CloseAfterDeactivate();
    }

    /// <summary>
    /// Takes the focus back from the main window, or closes when it went to another program: with
    /// the focus already elsewhere no further deactivation would ever come to close the panel.
    /// Looks only once the switch of focus has finished; taken back in the middle of it, Windows
    /// still completes it and the main window ends up active.
    /// </summary>
    private void TakeFocusOrClose()
    {
#if REVIEW
        if (KeepOpenOnDeactivate)
        {
            return;
        }
#endif

        if (!IsHandleCreated || IsDisposed)
        {
            return;
        }

        BeginInvoke(() =>
        {
            if (!IsOpen)
            {
                return;
            }

            switch (ActiveForm)
            {
                case null when StaysJustOpened:
                    Activate();
                    break;
                case null:
                    Close();
                    break;
                case ToggleForm:
                    Activate();
                    break;
            }
        });
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_recordingHotkey)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;

            if (e.KeyCode == Keys.Escape)
            {
                CancelRecordingHotkey();
                return;
            }

            // A hotkey must not swallow ordinary typing everywhere else in Windows, so a bare key
            // or a capital letter is not enough, and a modifier on its own just keeps waiting for
            // the key that goes with it.
            int modifiers = (e.Control ? HotKey.ModControl : 0) | (e.Alt ? HotKey.ModAlt : 0) |
                (e.Shift ? HotKey.ModShift : 0);
            if (!HotKey.IsUsable(modifiers, (int)e.KeyCode))
            {
                return;
            }

            _pendingHotkey = HotKey.Pack(modifiers, (int)e.KeyCode);
            _recordingHotkey = false;
            _hotkeyRecord.Text = HotkeyText(_pendingHotkey);
            Apply();
            return;
        }

        if (e.KeyCode == Keys.Escape)
        {
            Close();
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _resetArm.Dispose();
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }
}
