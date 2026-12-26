using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// The window: the effect list, an optional per-device selector and the settings gear on top,
/// one animated button that both shows and switches the state, and colour chips for the
/// effects that use a colour. Everything that talks to the controller runs off the UI thread.
/// </summary>
internal sealed partial class ToggleForm : Form
{
    /// <summary>The drop down entry that opens the editor for a new custom preset.</summary>
    private const string NewPresetKey = "new-custom-preset";

    private const string CustomPrefix = "custom:";
    private const string DevicePrefix = "dev:";
    private const string ChannelPrefix = "ch:";

    /// <summary>The per-device selector's default: every controller is switched together.</summary>
    private const string ChannelAll = "all";

    /// <summary>Key for the non-selectable hint row under the effect list (<see cref="SelectItem.IsHint"/>).</summary>
    private const string ChannelEffectHintKey = "channel-effect-hint";

    /// <summary>How much room the big switch keeps for itself, whatever else the window shows.</summary>
    private const int ToggleHeight = 96;

    /// <summary>Window width, at 96 dpi: never below the first, never above the second.</summary>
    private const int MinWidth = 380;
    private const int MaxWidth = 560;

    /// <summary>
    /// Client height the window is built with before anything has been measured, at 96 dpi.
    /// <see cref="ResizeToContent"/> replaces it with the real, scaled height while the window is
    /// still invisible.
    /// </summary>
    private const int InitialHeight = 214;

    /// <summary>
    /// Every fixed distance the window is built from, at 96 dpi. They are applied through
    /// <see cref="ApplyScaledMetrics"/> rather than written straight onto the controls, because
    /// <see cref="ContainerControl.AutoScaleDimensions"/> is deliberately never set here: with it unset
    /// WinForms' own auto-scaling does nothing at all, and everything that has to grow with the
    /// display has to say so itself. Anything left as a plain number stays 96 dpi sized on a
    /// 150 % screen: a half-size gear next to full-size text, and window padding that did not
    /// grow with the content it was supposed to frame.
    /// </summary>
    private const int PadX = 16;

    /// <summary>Less than below: the title bar brings room of its own.</summary>
    private const int PadTop = 8;
    private const int PadBottom = 14;
    private const int GearSize = 30;
    private const int RowGap = 8;
    private const int GearDrop = 2;
    private const int ToggleGap = 14;
    private const int ColourGap = 14;
    private const int BrightnessGap = 12;
    private const int NoticeGap = 12;
    private const int RetryGap = 8;
    private const int LabelInset = 2;

    /// <summary>How far the settings panel's right edge sits inside the window's own: see
    /// <see cref="OnSettingsClick"/>.</summary>
    private const int SettingsEdgeGap = 4;

    /// <summary>WM_SETTINGCHANGE, which is how a light or dark theme switch arrives.</summary>
    private const int SettingChange = 0x001A;
    private const int SystemColourChange = 0x0015;

    /// <summary>WM_WINDOWPOSCHANGING, and the flags it carries that matter for
    /// <see cref="DropForeignFrameRefresh"/>.</summary>
    private const int WindowPosChanging = 0x0046;
    private const int SwpFrameChanged = 0x0020;
    private const int SwpNoRedraw = 0x0008;

    /// <summary>InSendMessageEx: the message came from another thread.</summary>
    private const uint IsmexSend = 0x0001;

    /// <summary>How long after an empty theme broadcast a frame refresh from outside counts as
    /// its echo: it follows within a few milliseconds.</summary>
    private const int ThemeEchoMs = 1000;

    /// <summary>WM_ENTERSIZEMOVE and WM_EXITSIZEMOVE: the window is following the mouse.</summary>
    private const int EnterSizeMove = 0x0231;

    private const int ExitSizeMove = 0x0232;

    /// <summary>
    /// True between those two. <see cref="KeepOnScreen"/> checks this and does nothing while it
    /// holds, so nothing here repositions a window the user is still holding on to, but
    /// <see cref="SettleAfterDpiChange"/> does not check it: <c>WM_DPICHANGED</c> only
    /// arrives once Windows has already put the window on its new monitor and knows the new
    /// scale, so a re-measure at that point is not guessing between two displays, it is reading
    /// the one Windows just said this window is on.
    /// </summary>
    private bool _userMoving;

    private readonly EffectButton _toggle = new();
    private readonly Select _effects = new();
    private readonly Select _channel = new();
    private readonly ColourStrip _colours = new();
    private readonly Slider _brightness = new();
    private readonly Label _brightnessValue = new();
    private readonly Label _brightnessLabel = new();
    private readonly Layout _brightnessRow;

    /// <summary>The places of the chips and of the brightness row, which they slide in and out of.</summary>
    private readonly RowSlot _colourSlot;
    private readonly RowSlot _brightnessSlot;

    /// <summary>How far both have got on their way, 0 to 1.</summary>
    private readonly Glide _rows;

    /// <summary>
    /// Why there is no controller, and the way to look again. Part of the layout only while
    /// discovery has come back empty (<see cref="_noController"/>).
    /// </summary>
    private readonly Layout _noticeRow;
    private readonly Label _noticeText = new();
    private readonly PillButton _retry = new();
    private bool _noController;
    private int _noControllerCode;
    private bool _retrying;
    private readonly Layout _topRow;
    private RowStyle _topRowHeight = null!;
    private readonly GlyphButton _gear = new();
    private readonly Layout _layout = new();
    private readonly NotifyIcon _tray = new();
    private OcclusionWatch? _occlusion;
    private readonly ToolStripMenuItem _trayLighting = new();

    /// <summary>The built-in effects and custom presets, as in the window's list: see <see cref="RefreshTrayEffects"/>.</summary>
    private readonly ToolStripMenuItem _trayEffects = new();

    // A single left click on the tray icon toggles the lighting, but the first click of a
    // double-click looks identical until the second one either arrives or does not, so it is
    // held here until SystemInformation.DoubleClickTime passes with no second click, and dropped
    // if DoubleClick fires first.
    private readonly System.Windows.Forms.Timer _trayClickTimer = new();

    /// <summary>Delays the visible half of <see cref="SetBusy"/>: see <see cref="BusyFlashDelayMs"/>.</summary>
    private readonly System.Windows.Forms.Timer _busyTimer = new() { Interval = BusyFlashDelayMs };

    private AuraState _state;
    private AuraSettings _settings;
    private SettingsPopup? _settingsPopup;
    private List<AuraDeviceSummary> _devices = new();
    private bool _busy;
    private bool _busyQuiet;

    /// <summary>The latest request that arrived during a quiet hold, see <see cref="Run"/>, and
    /// whether it asked to stay quiet itself.</summary>
    private (Func<AuraState> Action, bool Quiet)? _afterQuiet;

    /// <summary>A click on the big button arrived during a quiet hold: see <see cref="OnToggleClick"/>.
    /// Only the latest of this and <see cref="_afterQuiet"/> is kept.</summary>
    private bool _clickAfterQuiet;

    /// <summary>The parked request came after the effect in <see cref="_pendingEffect"/> and runs after it.</summary>
    private bool _parkedAfterEffect;

    /// <summary>
    /// The newest effect picked while a switch was running, applied once it ends. Arrow keys on the
    /// closed list pick one effect per press; applying each would drop all but the first.
    /// </summary>
    private (string Key, string Text, string? DeviceKey, int Channel, Color Colour)? _pendingEffect;

    /// <summary>
    /// The effect picked last, shown from the pick until the controller has it: the chips and the
    /// slider of the old effect would otherwise stay up, and stay usable, for the whole switch.
    /// Cleared once nothing newer is on its way; the real state is then painted, so a failed
    /// switch goes back. <c>Preset</c> is the name of a custom preset, empty for a built-in effect.
    /// </summary>
    private (string? DeviceKey, int Channel, byte Mode, Color Colour, string Preset)? _shownEffect;

    /// <summary>The error dialog on screen, if any: a second failure brings it forward instead of stacking another.</summary>
    private ErrorDialog? _errorDialog;
    private bool _exiting;
    private Color[] _palette = Theme.Palette;
    private long _themeEchoUntil;
    private CancellationTokenSource? _identifyCts;

    /// <summary>
    /// Whether the channel selector is part of the layout. The control's own Visible reads false
    /// for as long as the whole window is hidden in the tray, which is not the question any
    /// measurement or target lookup is asking.
    /// </summary>
    private bool _channelShown;
    private Task? _identifyTask;
    private Task<AuraState>? _runTask;
    private readonly Icon? _iconOff = LoadIconOff();
    private readonly Icon? _iconOnTray = LoadIconOnTray();

    private ReopenGuard _settingsGuard;

    /// <summary>Whether the press on the gear that is under way closes the panel.</summary>
    private bool _gearCloses;

    /// <summary>Set once <see cref="Reveal"/> has actually shown the window: guards against the
    /// 500 ms backstop timer and the post-discovery call both firing.</summary>
    private bool _revealed;

    /// <summary>Safety net: forces the window visible even if a hung controller never lets
    /// <see cref="DiscoverDevices"/> return. Stopped and disposed the moment <see cref="Reveal"/>
    /// actually runs, by whichever of the two gets there first.</summary>
    private System.Windows.Forms.Timer? _revealTimer;

    /// <summary>
    /// Stands in for the real controllers when <c>-review layout</c> measures the window. Never
    /// set by the normal application, which always asks the hardware.
    /// </summary>
    internal static List<AuraDeviceSummary>? ReviewDevices { get; set; }

    public ToggleForm()
    {
        _state = AuraState.Load();
        _settings = AuraSettings.Load();

        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Strings.WindowTitle;
        CaptionKeeper.Attach(this);
        HandleCreated += (_, _) => Theme.TintTitleBar(Handle);
        Icon = LoadIcon();
        ClientSize = new Size(MinWidth, InitialHeight);   // unscaled: replaced by ResizeToContent before the window shows
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;

        // Invisible until Reveal() decides there is something worth showing: see OnShown.
        Opacity = 0;

        // Only trusted when the saved point still lands on a display that exists right now:
        // unplugging the second monitor a window sat on must not open it off-screen and
        // unreachable. Screen.AllScreens is queried fresh here rather than cached, since it is
        // Windows' own idea of the current monitor layout and construction only runs once anyway.
        if (_settings.WindowX is int savedX && _settings.WindowY is int savedY &&
            Screen.AllScreens.Any(display => display.WorkingArea.Contains(new Point(savedX, savedY))))
        {
            StartPosition = FormStartPosition.Manual;
            Location = new Point(savedX, savedY);
        }
        else
        {
            StartPosition = FormStartPosition.CenterScreen;
        }

        TopMost = _settings.AlwaysOnTop;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Ui;
        DoubleBuffered = true;

        _effects.AccessibleName = Strings.PresetAccessibleName;
        _effects.Dock = DockStyle.Fill;
        _effects.TakesWhatIsLeft = true;
        _effects.PopupOverhang = 3;
        _effects.PopupWidth = this.Scaled(276); // room for a preset name next to its duplicate, edit and delete buttons
        _effects.SelectionChanged += OnEffectChosen;
        _effects.ActionPicked += (_, _) => OpenPresetEditor(null);
        _effects.EditRequested += (_, item) =>
        {
            // Silently reopening as a blank "new preset" would look like the requested preset had
            // vanished from under the user; skipping is at least honest about not finding it.
            if (FindCustomPreset(item.Text) is CustomPreset preset)
            {
                OpenPresetEditor(preset);
            }
        };
        _effects.DeleteRequested += (_, item) => DeleteCustomPreset(item.Text);
        _effects.DuplicateRequested += (_, item) => DuplicateCustomPreset(item.Text);

        _channel.AccessibleName = Strings.ChannelAccessibleName;
        _channel.Width = this.Scaled(112); // "Alle Kanäle" has to fit without being cut off
        _channel.PopupWidth = this.Scaled(210);
        _channel.Visible = false; // shown once the board has more than one switchable channel
        _channel.SelectionChanged += (_, _) =>
        {
            // Rebuilt so the ChannelEffectHint row follows the selection.
            RefreshEffectItems();
            Render();
        };
        _channel.EditRequested += (_, item) => OpenChannelRename(item);

        _gear.AccessibleName = Strings.SettingsAccessibleName;
        _gear.Click += OnSettingsClick;
        _gear.MouseDown += OnGearDown;
        _gear.MouseUp += (_, _) => _gearCloses = false;

        // A display-scale change reaches these two in their own time: WinForms updates a child's
        // own dpi and replaces its font after this window has already been told, so the widths
        // measured in between are still the old display's, and consistently so, which is why no
        // check could tell. Re-measuring when the control itself reports the change keeps them
        // current.
        foreach (Control control in new Control[] { _effects, _channel })
        {
            control.DpiChangedAfterParent += (_, _) => QueueSettle();
            control.FontChanged += (_, _) => QueueSettle();
        }

        _toggle.Dock = DockStyle.Fill;
        _toggle.Font = Theme.Display;
        _toggle.AccessibleName = Strings.ButtonAccessibleName;
        _toggle.Click += OnToggleClick;

        _colours.Anchor = AnchorStyles.None; // centred under the button
        _colours.ColourPicked += OnColourPicked;

        _brightnessLabel.AutoSize = true;
        _brightnessLabel.Text = Strings.SettingBrightness;
        _brightnessLabel.ForeColor = Theme.TextMuted;

        _brightnessValue.AutoSize = true;
        _brightnessValue.ForeColor = Theme.TextMuted;

        _brightness.Dock = DockStyle.Top;
        _brightness.Minimum = AuraState.MinBrightness;
        _brightness.Maximum = AuraState.MaxBrightness;
        _brightness.AccessibleName = Strings.SettingBrightness;
        _brightness.Margin = new Padding(0);
        _brightness.ValueChanged += (_, _) =>
        {
            ShowBrightnessValue();

            // Render() sets this Value itself, below, to whatever it just painted: reading that
            // assignment back here as if it were a fresh knob drag would repaint the button with
            // the board's brightness instead of the one Render() actually used (a custom preset's
            // most-used channel can carry its own, different from the board-wide value).
            if (!_settingBrightnessFromRender)
            {
                (string? deviceKey, int channel) = Target;
                _chosenBrightness = ((byte)_brightness.Value, deviceKey, channel);
                PaintAdjustment();
            }
        };
        _brightness.ValueCommitted += OnBrightnessCommitted;

        _brightnessRow = new Layout
        {
            ColumnCount = 2,
            RowCount = 2,
        };
        _brightnessRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _brightnessRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _brightnessRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _brightnessRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _brightnessRow.Controls.Add(_brightnessLabel, 0, 0);
        _brightnessRow.Controls.Add(_brightnessValue, 1, 0);
        _brightnessRow.Controls.Add(_brightness, 0, 1);
        _brightnessRow.SetColumnSpan(_brightness, 2);

        _colourSlot = new RowSlot(_colours, fill: false);
        _brightnessSlot = new RowSlot(_brightnessRow, fill: true);
        _rows = new Glide(this, "rows", FitRows, value: 1);

        _noticeText.AutoSize = true;
        _noticeText.ForeColor = Theme.TextMuted;
        _noticeText.TextAlign = ContentAlignment.TopCenter;
        _noticeText.Anchor = AnchorStyles.None;

        _retry.Fill = Theme.NeutralSoft;
        _retry.ForeColor = Theme.Text;
        _retry.DesignHeight = 30;
        _retry.Anchor = AnchorStyles.None;
        _retry.Text = Strings.ButtonRetry;
        _retry.FitToText(16);
        _retry.Click += async (_, _) => await RetryDiscovery();

        _noticeRow = new Layout
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Visible = false,
        };
        _noticeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _noticeRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _noticeRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _noticeRow.Controls.Add(_noticeText, 0, 0);
        _noticeRow.Controls.Add(_retry, 0, 1);

        _topRow = new Layout
        {
            // Not AutoSize: AutoSize would make a stale preferred width a floor the row cannot
            // shrink below, pushing the gear off the edge after a display-scale change.
            // Only Height is ever read from this row (ResizeToContent), and GetPreferredSize()
            // answers that without opting the row's own width into the same floor.
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0),
        };
        _topRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _topRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _topRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        // An explicit row style, not left to default: without AutoSize on the panel itself (see
        // the comment above), an unstyled row's height stops being reliably "as tall as its
        // tallest cell": the effect list's row can balloon on a selection change and starve
        // the toggle button of the height _layout's own Percent row leaves for it.
        _topRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _topRow.Controls.Add(_effects, 0, 0);
        _topRow.Controls.Add(_channel, 1, 0);
        _topRow.Controls.Add(_gear, 2, 0);

        _layout.Dock = DockStyle.Fill;
        _layout.ColumnCount = 1;
        // Explicitly the full width, not the default: an unstyled column is sized to fit its
        // content, which makes whatever the top row last measured a floor the window cannot shrink
        // below. After a move to a display at another scale that floor still belonged to the old
        // one, and the row it forced open pushed the gear past the right-hand edge.
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _layout.RowCount = 5;
        // Absolute, not AutoSize: a RowStyle.AutoSize row asks its cell's control for a preferred
        // height, but _topRow is a Dock=Fill child of this row and that combination makes the row
        // engine guess rather than measure: the row reports 34 px and is handed 100, starving the
        // toggle row below it. Told the true number instead, kept current by ResizeToContent.
        _topRowHeight = new RowStyle(SizeType.Absolute, _topRow.PreferredSize.Height);
        _layout.RowStyles.Add(_topRowHeight);                        // effect list, channel, gear
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F)); // toggle
        _layout.RowStyles.Add(_colourSlot.Row);                      // colours
        _layout.RowStyles.Add(_brightnessSlot.Row);                  // brightness
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // no controller: reason and retry
        _layout.Controls.Add(_topRow, 0, 0);
        _layout.Controls.Add(_toggle, 0, 1);
        _layout.Controls.Add(_colourSlot, 0, 2);
        _layout.Controls.Add(_brightnessSlot, 0, 3);
        _layout.Controls.Add(_noticeRow, 0, 4);

        // In front: on its way up it passes over the chips.
        _layout.Controls.SetChildIndex(_brightnessSlot, 0);
        Controls.Add(_layout);

        ApplyScaledMetrics();
        RefreshEffectItems();
        SetUpTray();
        Render();

        // A first guess at the real width, so the window does not visibly grow the moment
        // DiscoverDevices() finds out how wide the channel selector actually needs it to be:
        // the reveal backstop shows the window after half a second whether discovery has answered
        // or not, and on a board that takes longer than that the growth happened in plain sight.
        // Applied after Render(), not before: the selector is still hidden this early, so the
        // width Render() works out is the one for a row without it and would overwrite the guess.
        // Never trusted outright (clamped the same as WantedWidth, in case a hand-edited file
        // carries something absurd) and the Render() after discovery still corrects it if this
        // guess turns out wrong (different monitor, renamed channel, new preset).
        if (_settings.WindowWidth is int savedWidth)
        {
            int clamped = Math.Clamp(this.Scaled(savedWidth), this.Scaled(MinWidth), this.Scaled(MaxWidth));
            ClientSize = new Size(clamped, ClientSize.Height);
        }

        // The big button owns the focus, so the window does not open with a ringed drop down.
        ActiveControl = _toggle;

        _busyTimer.Tick += OnBusyTimerTick;
        _dimTimer.Tick += (_, _) =>
        {
            _dimTimer.Stop();
            PreviewBrightness();
        };

        Shown += OnShown;
        FormClosing += OnFormClosing;
        FormClosed += OnFormClosed;
        Resize += OnResize;
    }

    /// <summary>Talking to the controller happens after the window is up, never before.</summary>
    private async void OnShown(object? sender, EventArgs e)
    {
        // The big button sleeps while nothing of it can be seen.
        _occlusion = new OcclusionWatch(this, _toggle, covered => _toggle.Covered = covered);

        // Backstop: whatever else happens, the window is visible within half a second, so a hung
        // controller must never leave it sitting fully transparent.
        _revealTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _revealTimer.Tick += (_, _) => Reveal();
        _revealTimer.Start();

        // Starting the tool by hand always shows the window; only the Run key entry may
        // open straight into the notification area.
        if (Program.LaunchedAtStartup)
        {
            // Already hidden below, so there is nothing left for Opacity to hide, and
            // RestoreFromTray must never bring back a window that is still transparent.
            Opacity = 1;
            HideToTray();
        }

        ApplyHotkeySetting(popup: null);

        await DiscoverDevices();

        // A manual open must never re-apply the configured start action: only a genuine
        // Windows-logon launch may, since that is the only time LaunchedAtStartup is true.
        if (_devices.Count > 0 && Program.LaunchedAtStartup)
        {
            await ApplyStartAction();
        }
        else if (Program.LaunchedAtStartup)
        {
            StartDiscoveryRetry();
        }

        Reveal();
    }

    /// <summary>
    /// Makes the window visible: once. Called after the first real measurement
    /// (<see cref="DiscoverDevices"/> and the <see cref="Render"/> it ends with, so the window
    /// never grows on screen) and from a 500 ms backstop timer in case a hung controller never
    /// gets that far.
    /// </summary>
    private void Reveal()
    {
        if (_revealed)
        {
            return;
        }

        _revealed = true;
        _revealTimer?.Stop();
        _revealTimer?.Dispose();
        _revealTimer = null;
        Opacity = 1;

        if (Visible)
        {
            // A fresh install hands off to this process through the installer's own de-elevated
            // relaunch, which does not carry the right to activate a window: without this the
            // very first start opened behind the installer instead of in front of it. Skipped
            // when the window is hidden to the tray (autostart): there is nothing to bring
            // forward.
            ForegroundWindow.Claim(this);

            // Claim ends by taking the window off the topmost layer again, which is right for a
            // normal window and wrong for one the user pinned on top.
            if (_settings.AlwaysOnTop)
            {
                SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0,
                    SwpNoSize | SwpNoMove | SwpNoActivate);
            }

            BuildPopupsAhead();
        }
    }

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoZOrder = 0x0004;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y,
        int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern uint InSendMessageEx(IntPtr reserved);

    /// <summary>Where <c>flags</c> sits in WINDOWPOS: after two handles and four ints.</summary>
    private static readonly int WindowPosFlagsOffset = IntPtr.Size * 2 + 16;

    /// <summary>
    /// Windows follows every "ImmersiveColorSet" broadcast with a frame refresh of its own,
    /// sent from outside this thread, even when the theme did not change, and plenty of
    /// programs send that broadcast as they open or close. The refresh redraws the frame and
    /// erases the window's background twice over, which showed as the window, the animated
    /// button most of all, flashing whenever another window came or went. Inside
    /// the short echo of a broadcast already judged empty, such a refresh is turned into a
    /// no-op; one this window asks for itself, or any after a real theme switch, goes through.
    /// </summary>
    private void DropForeignFrameRefresh(IntPtr windowPos)
    {
        if (Environment.TickCount64 >= _themeEchoUntil ||
            (InSendMessageEx(IntPtr.Zero) & IsmexSend) == 0)
        {
            return;
        }

        int flags = Marshal.ReadInt32(windowPos, WindowPosFlagsOffset);
        const int stays = (int)(SwpNoSize | SwpNoMove);
        if ((flags & SwpFrameChanged) != 0 && (flags & stays) == stays)
        {
            Marshal.WriteInt32(windowPos, WindowPosFlagsOffset,
                (flags & ~SwpFrameChanged) | SwpNoRedraw);
            Trace("  foreign frame refresh dropped");
        }
    }

    /// <summary>
    /// Looks for the controller and enables or disables the window's hardware-facing controls to
    /// match. Called again from <see cref="RestoreFromTray"/> when nothing was found the first
    /// time: unplugging the tool's window into disabled controls forever is otherwise the only
    /// outcome, since nothing else ever asks the hardware again.
    /// </summary>
    private async Task DiscoverDevices()
    {
        // Waited out first, then held. Two discoveries at once fight over the controller's
        // answers (each one's handshake times out waiting for the other's reply) and the loser
        // concludes there is no controller at all. The busy flag alone does not prevent that:
        // bringing the window back from the notification area discovers again whenever nothing
        // was found yet, which is exactly the state while the first sweep is still running.
        while (_busy && !IsDisposed)
        {
            await Task.Delay(50);
        }

        if (IsDisposed)
        {
            return;
        }

        SetBusy(true);
        try
        {
            if (ReviewDevices != null)
            {
                _devices = ReviewDevices;
                _noControllerCode = 0;
            }
            else
            {
                (_devices, _noControllerCode) = await Task.Run(() =>
                {
                    List<AuraDeviceSummary> listed = AuraDevice.ListDevices(out int code);
                    return (listed, code);
                });
            }
        }
        catch (Exception ex)
        {
            // A missing or unreachable controller comes back as an empty list; anything that gets
            // here instead (a driver fault, a denied device) is reported once and the window
            // carries on as if no controller were found, rather than faulting this async void.
            _devices = new List<AuraDeviceSummary>();

            // Report logs it as well; a window nobody can see just gets the log line.
            if (!IsDisposed && Visible)
            {
                ShowError(ex, "Discover");
            }
            else
            {
                AuraLog.Error("Discover", ex);
            }
        }
        finally
        {
            // ListDevices answers a missing or unreachable controller with an empty list, but a
            // denied device or a driver that faults outright still throws. Handing the flag back
            // in every case matters more than the error itself: left held, the window comes up
            // behind the error dialog with every control greyed out and no way to try again.
            if (!IsDisposed)
            {
                SetBusy(false);
            }
        }

        if (IsDisposed)
        {
            // Quit from the notification area while discovery was still running: the window and
            // its controls are already gone, and nothing here may reach the controller after
            // OnFormClosing has settled everything.
            return;
        }

        bool found = _devices.Count > 0;
        _toggle.Enabled = found;
        _effects.Enabled = found;
        _channel.Enabled = found;
        _colours.Enabled = found;
        _brightness.Enabled = found;

        // The tray entry has to go grey too, or it stays clickable and every click just raises
        // the same balloon about there being no controller.
        _trayLighting.Enabled = found;
        _trayEffects.Enabled = found;

        _noController = !found;
        UpdateNotice();

        if (!found)
        {
            Text = $"{Strings.WindowTitle} - {Strings.StatusControllerMissing}";

            // Measured again so the reason and the retry button get their room.
            Render();
            return;
        }

        SetUpChannelSelector();
        Text = Strings.WindowTitle;
        BuildPopupsAhead();

        // Re-measured now that the selector is there: the width worked out in the constructor was
        // for a row without it, and the selector is the widest thing that ever joins that row.
        // Without this the window would stay at its 380 px minimum, with the gear pushed off the
        // right edge.
        Render();
    }

    /// <summary>Shows or hides the "no controller" reason and retry button, with the current text.</summary>
    private void UpdateNotice()
    {
        _noticeRow.Visible = _noController;
        if (!_noController)
        {
            return;
        }

        _noticeText.Text = Program.ListErrorText(_noControllerCode);
        _retry.Text = Strings.ButtonRetry;
        _retry.FitToText(16);
    }

    /// <summary>Looks for the controller again, from the button under the reason.</summary>
    private async Task RetryDiscovery()
    {
        if (_retrying || IsDisposed)
        {
            return;
        }

        _retrying = true;
        _retry.Enabled = false;
        try
        {
            await DiscoverDevices();
        }
        finally
        {
            _retrying = false;
            if (!IsDisposed)
            {
                _retry.Enabled = true;
            }
        }
    }

    private Color CurrentColour => Color.FromArgb(_state.Red, _state.Green, _state.Blue);

    /// <summary>
    /// The effect, colour, power and brightness the window is showing. With a single channel or a
    /// single controller selected that is what was last set for it, so switching the selector
    /// brings its own look back; with "all channels" selected it is the global one the toggle and
    /// the command line share.
    /// </summary>
    private (byte Mode, Color Colour, bool On, byte Brightness) Displayed
    {
        get
        {
            (string? deviceKey, int channel) = Target;
            var shown = DisplayedFor(_state, deviceKey == null ? new() : _channelStates.Get(), _devices, deviceKey, channel);
            if (_shownEffect is { } picked && picked.DeviceKey == deviceKey && picked.Channel == channel)
            {
                shown = picked.Preset.Length > 0
                    ? shown with { On = true }
                    : shown with { On = true, Mode = picked.Mode, Colour = picked.Colour };
            }

            return _switchingTo is { } switching && switching.DeviceKey == deviceKey && switching.Channel == channel
                ? shown with { On = switching.On }
                : shown;
        }
    }

    /// <summary>
    /// The power a click on the big button asked for, shown while the controller is still being
    /// written. Waiting for the hardware would leave the button unchanged for the length of a
    /// discovery and a burst of reports, then grey it out, then flip it: a visible hitch on
    /// every click. Cleared when the switch ends; the state it returns is then painted, so a
    /// failed switch flips back. Carries the target it was clicked for: the selector stays live
    /// during the switch, and another channel picked meanwhile shows its own power, not this one.
    /// </summary>
    private (string? DeviceKey, int Channel, bool On)? _switchingTo;

    /// <summary>
    /// <see cref="Displayed"/> as of the last <see cref="Render"/>, which every click handler
    /// reads instead of the property itself. <see cref="Displayed"/> parses
    /// <c>channel-state.json</c> from disk with a channel or controller selected, and Render
    /// already runs after every action that could have changed it: reading it again per click
    /// was a second disk read for the same answer Render had just computed.
    /// </summary>
    private (byte Mode, Color Colour, bool On, byte Brightness) _displayed;

    /// <summary>
    /// The mode and colour <see cref="Render"/> actually painted the switch with, which for a
    /// custom preset is the most-used channel's effect, not <see cref="_displayed"/>'s own mode
    /// and colour: see the custom-preset branch there. <see cref="PreviewBrightness"/> reads
    /// these instead of recomputing them, so dragging the slider previews the same thing Render
    /// last drew rather than a different, wrong answer for a custom preset.
    /// </summary>
    private byte _paintedMode;

    private Color _paintedColour;

    /// <summary>True only for the span of <see cref="Render"/>'s own write to <see
    /// cref="_brightness"/>.Value: lets the ValueChanged handler tell that assignment apart
    /// from an actual knob drag.</summary>
    private bool _settingBrightnessFromRender;

    /// <summary>The value the user last moved the slider to and what the selector pointed at then:
    /// the commit follows a moment later, and by then either can have changed.</summary>
    private (byte Percent, string? DeviceKey, int Channel) _chosenBrightness;

    private void OnToggleClick(object? sender, EventArgs e)
    {
        // Switches whatever the button is showing, which for a single channel is that channel
        // rather than the whole board.
        // What the button shows can be one command-line switch behind, so the decision is made
        // again from disk once the work is on its way.
        (string? deviceKey, int channel) = Target;
        List<AuraDeviceSummary> devices = new(_devices);

        if (_busy ? _busyQuiet : _waitingRuns.Count > 0)
        {
            // Another switch is still on its way. Parked as a bare request, this click would run
            // later without the flip and with the grey-out; it runs as a click of its own instead.
            _clickAfterQuiet = true;
            _afterQuiet = null;
            _parkedAfterEffect = _pendingEffect != null;
            return;
        }

        if (!_busy)
        {
            _switchingTo = (deviceKey, channel, !_displayed.On);
            Render();
        }

        _ = Run(() =>
        {
            AuraState fresh = AuraState.Load();
            Dictionary<string, ChannelLighting> remembered = deviceKey == null ? new() : AuraChannelStates.All();
            return Program.Switch(!DisplayedFor(fresh, remembered, devices, deviceKey, channel).On, deviceKey, channel);
        }, quiet: true);
    }

    private void OnEffectChosen(object? sender, EventArgs e)
    {
        if (_effects.Selected == null)
        {
            return;
        }

        // The colour that goes with a built-in effect is the one on show, which for a single
        // channel is that channel's own rather than whatever was last set board-wide.
        // Read from the chips, which already show a colour that is still waiting for its turn.
        (string? deviceKey, int channel) = Target;
        PickEffect(_effects.Selected.Key, _effects.Selected.Text, deviceKey, channel, _colours.Colour);
    }

    /// <summary>Shows a picked effect at once and applies it as soon as the controller is free.</summary>
    private void PickEffect(string key, string text, string? deviceKey, int channel, Color colour)
    {
        _pendingEffect = (key, text, deviceKey, channel, colour);
        _parkedAfterEffect = false;

        if (key.StartsWith(CustomPrefix, StringComparison.Ordinal))
        {
            _shownEffect = (null, -1, _state.Mode, colour, text);
        }
        else if (AuraPresets.Find(key) is AuraPreset built)
        {
            _shownEffect = (deviceKey, channel, built.Mode, colour, "");
        }

        Render();
        ApplyPendingEffect();
    }

    /// <summary>
    /// Applies the newest pick unless a switch is still running; <see cref="SetBusy"/> calls this
    /// again when it ends, so only the last of several quick picks reaches the controller.
    /// </summary>
    private void ApplyPendingEffect()
    {
        // Colours picked before it and still queued go first, or they would undo it.
        if (_busy || _waitingRuns.Count > 0 || IsDisposed || _pendingEffect is not { } pick)
        {
            return;
        }

        _pendingEffect = null;
        ApplyEffect(pick.Key, pick.Text, pick.DeviceKey, pick.Channel, pick.Colour);
    }

    /// <summary>Shows the error dialog, or puts the new error into the one already open; the failure is logged either way.</summary>
    private void ShowError(Exception ex, string context)
    {
        if (_errorDialog is { IsDisposed: false } open)
        {
            open.Replace(ex, context);
            return;
        }

        _errorDialog = ErrorDialog.Report(ex, context, this, onClosed: () => _errorDialog = null);
    }

    /// <summary>What picking an effect does, whether it was picked in the window or in the tray menu.</summary>
    private void ApplyEffect(string key, string text, string? deviceKey, int channel, Color colour)
    {
        if (key.StartsWith(CustomPrefix, StringComparison.Ordinal))
        {
            // A custom preset names its own channels, so the selector does not apply to it.
            if (FindCustomPreset(text) is CustomPreset preset)
            {
                _ = Run(() => Program.ApplyCustomPreset(preset), quiet: true);
            }
            else
            {
                // Gone since the list was filled: back to what the board is running.
                _shownEffect = null;
                Render();
                ReleaseParked();
            }

            return;
        }

        if (AuraPresets.Find(key) is AuraPreset built)
        {
            _ = Run(() => Program.ApplyPreset(built, colour, deviceKey, channel), quiet: true);
        }
    }

    private void OnColourPicked(object? sender, EventArgs e)
    {
        if (AuraPresets.ByMode(_displayed.Mode) is AuraPreset preset && preset.UsesColour)
        {
            Color colour = _colours.Colour;
            (string? deviceKey, int channel) = Target;

            // The effect this colour is for has not been sent yet: it takes the colour along.
            if (_pendingEffect is { } waiting && waiting.DeviceKey == deviceKey && waiting.Channel == channel
                && AuraPresets.Find(waiting.Key) is { } pending && pending.Mode == preset.Mode)
            {
                PickEffect(waiting.Key, waiting.Text, deviceKey, channel, colour);
                return;
            }

            // Queued: a second release while the first is still on the controller is a colour the
            // user picked, and dropping it leaves the chip showing one the board is not.
            _ = Run(() => Program.ApplyPreset(preset, colour, deviceKey, channel), queue: true, quiet: true);
        }
    }

    private void ShowBrightnessValue() => _brightnessValue.Text =
        string.Format(CultureInfo.CurrentCulture, Strings.BrightnessValue, _brightness.Value);

    /// <summary>
    /// Live-dims the switch while the slider is being dragged, before the value is committed to
    /// the controller: <see cref="Render"/> already does the same dimming after every real
    /// change, this just previews it a knob-drag early. Skipped for a firmware effect
    /// (<see cref="AuraPreset.UsesColour"/> false): those four cannot be dimmed at all, because
    /// the controller generates their colours itself, and a preview that ignored that would lie. Reads
    /// only fields <see cref="Render"/> already set: no store, no measurement, so the call
    /// <see cref="Render"/> itself makes when it assigns <see cref="_brightness"/>.Value below
    /// stays harmless: it previews with the very values Render just painted.
    /// </summary>
    private void PreviewBrightness()
    {
        if (AuraPresets.ByMode(_paintedMode)?.UsesColour != true)
        {
            return;
        }

        (byte red, byte green, byte blue) =
            AuraState.Dim(_paintedColour.R, _paintedColour.G, _paintedColour.B, (byte)_brightness.Value);
        _toggle.Show(_displayed.On, _paintedMode, Color.FromArgb(red, green, blue));
    }

    /// <summary>
    /// Paints the knob and the number at once. Windows only gets round to painting when no input
    /// is waiting, and a fast mouse always has the next move ready: left to that, the number stood
    /// still for as long as the knob was moved quickly. The big button costs many times as much,
    /// so it follows in steps; the timer paints the last one when the knob stops in between.
    /// </summary>
    private void PaintAdjustment()
    {
        _brightness.Update();
        _brightnessValue.Update();

        if (System.Diagnostics.Stopwatch.GetElapsedTime(_dimmedAt).TotalMilliseconds < DimStepMs)
        {
            _dimTimer.Start();
            return;
        }

        _dimTimer.Stop();
        PreviewBrightness();
        _toggle.Update();
        _dimmedAt = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    private const int DimStepMs = 33;

    private readonly System.Windows.Forms.Timer _dimTimer = new() { Interval = DimStepMs };

    private long _dimmedAt;

    /// <summary>
    /// Sent once the knob is released, for whatever the selector points at: one channel, one
    /// controller or the whole board, which is also what hands single channels back to the
    /// board-wide brightness.
    /// </summary>
    private void OnBrightnessCommitted(object? sender, EventArgs e)
    {
        (byte percent, string? deviceKey, int channel) = _chosenBrightness;
        _ = Run(() => Program.SetBrightness(percent, deviceKey, channel), quiet: true);
    }

    /// <summary>
    /// Pressing the gear while the panel is open takes the focus from it, so it has already closed by
    /// the time the button is let go, however long that takes. What the click means is settled here.
    /// </summary>
    private void OnGearDown(object? sender, MouseEventArgs e) =>
        _gearCloses = _settingsPopup != null || _settingsGuard.PressClosedIt();

    /// <summary>
    /// Opens the settings panel. It is not modal, so clicking anywhere else dismisses it.
    /// </summary>
    private void OnSettingsClick(object? sender, EventArgs e)
    {
        if (_settingsPopup != null)
        {
            _settingsPopup.Close();
            return;
        }

        if (_gearCloses)
        {
            return;
        }

        // Fresh from disk: renaming or deleting a preset can change the start action behind this
        // window's back, and a panel opened on the cached copy would show and save the old one.
        _settings = AuraSettings.Load();
        SettingsPopup popup = SettingsPanel();
        popup.Refill(_settings);
        _settingsPopup = popup;

        // Drops from under the gear, but its right edge follows the window's: a few pixels inside
        // it, not the gear's own. The big toggle button underneath runs the full content width, so
        // an edge lined up with the gear left a strip of the button showing next to the panel; from
        // the window's edge inward the panel covers it completely and still keeps a hairline of
        // window visible on the right. SettingsPopup.Open keeps this exact gap rather than adding
        // its own screen-edge margin on top of it.
        var anchor = new Point(
            this.RectangleToScreen(this.ClientRectangle).Right - this.Scaled(SettingsEdgeGap),
            _gear.PointToScreen(new Point(0, _gear.Height + this.Scaled(6))).Y);
        popup.Open(anchor, this, _gear);
    }

    /// <summary>A switch in the settings panel was flipped and is stored already.</summary>
    private void OnSettingsChanged(object? sender, AuraSettings settings)
    {
        bool languageChanged = settings.Language != _settings.Language;
        bool hotkeyChanged = settings.HotkeyEnabled != _settings.HotkeyEnabled || settings.Hotkey != _settings.Hotkey;
        AuraSettings previous = _settings;
        _settings = settings;
        _toggle.Animate = settings.Animate;

        // Assigning TopMost, even to the value it already holds, makes WinForms reissue
        // SetWindowPos(HWND_TOPMOST/HWND_NOTOPMOST) without SWP_NOACTIVATE, which activates
        // this window and, with it, closes the settings panel sitting on top of it. Every
        // other option's Changed handler runs whether or not that option actually changed, so
        // this guard is what keeps the panel open for all of them, not just this one.
        if (TopMost != settings.AlwaysOnTop)
        {
            TopMost = settings.AlwaysOnTop;
        }

        if (languageChanged)
        {
            Strings.Override = settings.Language;
            RefreshTexts();
        }

        if (hotkeyChanged)
        {
            ApplyHotkeySetting(_builtSettings, previous);
        }
    }

#if REVIEW
    /// <summary>
    /// Review mode only: opens the settings panel the same way a real gear click does, then keeps
    /// it open past the deactivation that would otherwise close it immediately: with nothing else
    /// on screen to hold focus first, anything else stealing it (another window, another process)
    /// counts as one.
    /// </summary>
    internal void OpenSettingsForReview()
    {
        OnSettingsClick(this, EventArgs.Empty);
        if (_settingsPopup != null)
        {
            _settingsPopup.KeepOpenOnDeactivate = true;
        }
    }

    /// <summary>Surface tool only: the effect list, opened the way a click on it does.</summary>
    internal void OpenEffectsForReview() => _effects.OpenForReview();

    /// <summary>Surface tool only: a plain click on the effect list, closing on deactivate as usual.</summary>
    internal void ClickEffectsForReview() => _effects.ClickForReview();

    /// <summary>Surface tool only: where the effect list's drop down sits on screen.</summary>
    internal Rectangle EffectsOnScreenForReview => _effects.RectangleToScreen(_effects.ClientRectangle);

    /// <summary>Surface tool only: where the free-choice colour chip sits on screen.</summary>
    internal Rectangle CustomChipOnScreenForReview => _colours.CustomChipOnScreenForReview;

    /// <summary>Surface tool only: the channel list, opened the way a click on it does.</summary>
    internal void OpenChannelsForReview() => _channel.OpenForReview();

    /// <summary>Surface tool only: the tray menu with its effect list open, placed over the
    /// window so a window shot takes it in: the real one opens at the notification area.</summary>
    internal static IEnumerable<ToolStripDropDown> ReviewMenus =>
        Application.OpenForms.OfType<ToggleForm>()
            .SelectMany(f => new ToolStripDropDown?[] { f._tray.ContextMenuStrip, f._trayEffects.DropDown })
            .OfType<ToolStripDropDown>();

    internal void OpenTrayMenuForReview()
    {
        if (_tray.ContextMenuStrip is ContextMenuStrip menu)
        {
            menu.Show(this, new Point(this.Scaled(16), this.Scaled(16)));
            _trayEffects.Select();
            _trayEffects.ShowDropDown();
        }
    }

    /// <summary>Surface tool only: the editor for a new preset, as its list row opens it.</summary>
    internal void OpenEditorForReview() => OpenPresetEditor(null);

    /// <summary>Surface tool only: the colour picker, as the custom chip opens it.</summary>
    internal void OpenColourPickerForReview() => _colours.OpenPickerForReview();

    /// <summary>Surface tool only: the rename popup of the first channel, as its pencil opens it.</summary>
    internal void OpenRenameForReview()
    {
        AuraDeviceSummary device = _devices[0];
        AuraChannel channel = device.Channels[0];
        OpenChannelRename(new SelectItem(
            ChannelPrefix + AuraFiles.ChannelKey(device.Key, channel.Index),
            ChannelLabels.For(device, channel, _devices.Count > 1, AuraChannelNames.All()),
            null, Renamable: true));
    }

    /// <summary>Surface tool only: the settings panel with its start lighting list open.</summary>
    internal void OpenStartActionsForReview()
    {
        OpenSettingsForReview();
        _settingsPopup?.OpenStartActionsForReview();
    }

    /// <summary>Review mode only: see <see cref="SettingsPopup.RefitForReview"/>.</summary>
    internal void RefitSettingsForReview(int percent) => _settingsPopup?.RefitForReview(percent);

    /// <summary>
    /// Review mode only: closes the settings panel synchronously if one is open, so a review can
    /// force a fresh <see cref="OpenSettingsForReview"/> at each simulated display scale instead of
    /// reading the stale position of a panel that has been open since before the simulated move:
    /// this popup is an owned top-level window, not a child, so it never follows the main window on
    /// its own.
    /// </summary>
    internal void CloseSettingsForReview()
    {
        _settingsPopup?.Close();
    }
#endif

#if REVIEW
    /// <summary>
    /// The settings panel's placement against the window edge, the gear and the big toggle button
    /// it opened from. It checks two conditions: a strip of the button left visible
    /// next to the panel (anything but a positive <c>panel.Right - toggle.Right</c>), and the panel
    /// landing nowhere near the gear at all (the multi-monitor case where
    /// <see cref="SettingsPopup.Open"/> clamped against the wrong monitor's bounds; a gap far
    /// wider than <see cref="SettingsEdgeGap"/> is that, not rounding).
    /// </summary>
    internal string DescribeSettingsAnchor()
    {
        if (_settingsPopup == null)
        {
            return "no settings panel open";
        }

        Rectangle gear = _gear.RectangleToScreen(_gear.ClientRectangle);
        Rectangle toggle = _toggle.RectangleToScreen(_toggle.ClientRectangle);
        Rectangle window = this.RectangleToScreen(this.ClientRectangle);
        Rectangle panel = _settingsPopup.Bounds;
        Rectangle screen = Screen.FromControl(this).WorkingArea;
        int edge = panel.Right - window.Right;
        int expectedEdge = -this.Scaled(SettingsEdgeGap);
        int cover = panel.Right - toggle.Right;

        var lines = new List<string>
        {
            $"gear                        {gear}",
            $"toggle                      {toggle}",
            $"window                      {window}",
            $"panel                       {panel}",
            $"screen                      {screen}",
            $"panel.Right - window.Right  {edge}  (expected {expectedEdge})",
            $"panel.Right - toggle.Right  {cover}",
            $"panel.Left - toggle.Left    {panel.Left - toggle.Left}",
            $"panel.Top - gear.Bottom     {panel.Top - gear.Bottom}",
        };

        // Only a fault while there was room for the whole panel below the gear: on a window low on
        // a short display it has nowhere else to go than up over it.
        if (panel.Top < gear.Bottom && gear.Bottom + panel.Height <= screen.Bottom)
        {
            lines.Add($"COVERS gear: panel starts {gear.Bottom - panel.Top} px above the gear's bottom edge");
        }

        if (edge > 0)
        {
            lines.Add($"OVERFLOW window: panel reaches {edge} px past the window's right edge");
        }
        else if (cover <= 0)
        {
            lines.Add($"CLIPPED toggle: {-cover} px strip of the button left visible on its right");
        }
        else if (Math.Abs(edge - expectedEdge) > this.Scaled(2))
        {
            lines.Add($"CLIPPED toggle: gap is {edge} px, expected {expectedEdge} px - panel drifted from the window edge");
        }

        return string.Join(Environment.NewLine, lines);
    }
#endif

    /// <summary>
    /// (Re-)registers the hotkey to match <see cref="_settings"/>, called on startup and every
    /// time the settings panel reports a change to either the switch or the combination. A
    /// combination already claimed by another application fails the registration silently at the
    /// Win32 level. A change made in the panel is then rolled back to <paramref name="previous"/>
    /// (and that one registered again), so the panel never shows a combination that does nothing.
    /// At startup, or after a reset, there is no panel and no previous setting: the failure is
    /// only logged, and the stored switch and combination stay as they are: the other program may
    /// simply not be up yet, and a saved "off" would silently throw the user's choice away.
    /// </summary>
    private void ApplyHotkeySetting(SettingsPopup? popup, AuraSettings? previous = null)
    {
        HotKey.Unregister(Handle);

        if (!_settings.HotkeyEnabled || HotKey.Register(Handle, _settings.Hotkey))
        {
            return;
        }

        AuraLog.Info("Hotkey already in use elsewhere, not registered.");
        if (popup == null || previous == null)
        {
            return;
        }

        // Re-read under the lock rather than saving the cached copy: that one can predate a
        // preset rename or a window-position save and would write them back out.
        using (AuraFiles.Lock())
        {
            _settings = AuraSettings.Load() with { HotkeyEnabled = previous.HotkeyEnabled, Hotkey = previous.Hotkey };
            _settings.Save();
        }

        if (_settings.HotkeyEnabled)
        {
            HotKey.Register(Handle, _settings.Hotkey);
        }

        popup.ShowHotkeyConflict(_settings.HotkeyEnabled, _settings.Hotkey);
    }

    /// <summary>
    /// How many times <see cref="SettleAfterDpiChange"/> re-measures before it gives up. The
    /// measurement it repeats is right on the first pass (the stale layout is refreshed in
    /// <see cref="ResizeToContent"/>), so this is a backstop rather than the fix:
    /// a few spaced-out attempts cost nothing, and the log says so if one is ever needed.
    /// </summary>
    private const int MaxDpiSettleAttempts = 5;

    /// <summary>Re-reads every piece of text, so a language change shows up straight away.</summary>
    private void RefreshTexts()
    {
        _effects.AccessibleName = Strings.PresetAccessibleName;
        _channel.AccessibleName = Strings.ChannelAccessibleName;
        _gear.AccessibleName = Strings.SettingsAccessibleName;
        _toggle.AccessibleName = Strings.ButtonAccessibleName;
        _colours.AccessibleName = Strings.ColourAccessibleName;
        _brightnessLabel.Text = Strings.SettingBrightness;
        _brightness.AccessibleName = Strings.SettingBrightness;
        UpdateNotice();

        RefreshEffectItems();
        if (_devices.Count > 0)
        {
            SetUpChannelSelector();
            Text = Strings.WindowTitle;
        }
        else
        {
            // The "no controller" title is a translated string too, so it has to follow a
            // language change like everything else on the window.
            Text = $"{Strings.WindowTitle} - {Strings.StatusControllerMissing}";
        }

        if (_tray.ContextMenuStrip is ContextMenuStrip menu)
        {
            foreach (ToolStripItem item in menu.Items)
            {
                if (item.Tag is string tag)
                {
                    item.Text = tag == "open" ? Strings.TrayOpen : Strings.TrayExit;
                }
            }
        }

        // Windows of their own keep the language they were built in unless told.
        _builtEditor?.Relocalise();

        foreach (ErrorDialog dialog in Application.OpenForms.OfType<ErrorDialog>())
        {
            dialog.Relocalise();
        }

        Render();
    }

    /// <summary>
    /// Reloads every stored file after <see cref="SettingsPopup"/> has deleted all five, so the
    /// window comes back to first-run defaults without a restart. Nothing here touches a
    /// controller: what is on record for each channel changes, not what the hardware is doing,
    /// which is exactly what a plain repaint after <see cref="RefreshTexts"/> already handles.
    /// </summary>
    private void ResetToDefaults()
    {
        _settings = AuraSettings.Load();

        // The lighting on the board is not touched by a reset, so what the window knows about it
        // is written back: loading the freshly deleted file would show first-run defaults while
        // the controller keeps running something else. The custom presets are gone, so the name
        // of the running one goes with them: the effect itself carries on.
        // The write goes to a worker: the hardware lock can be held for seconds by a burst.
        AuraState before = _state;
        _state = _state with { CustomPreset = "" };
        AuraState toSave = _state;
        _stateWrite = Task.Run(() =>
        {
            using IDisposable hardware = AuraFiles.HardwareLock();
            using IDisposable guard = AuraFiles.Lock();

            // The reset deleted the file, so one that is there with something else in it comes
            // from a switch made since and is newer than what the window knew at the reset.
            if (!System.IO.File.Exists(AuraFiles.PathTo(AuraState.FileName)) || AuraState.Load() == before)
            {
                toSave.Save();
            }
        });

        _toggle.Animate = _settings.Animate;
        TopMost = _settings.AlwaysOnTop;

        // Reset can clear the hotkey, and a combination already registered with Windows keeps
        // switching the lighting until it is handed back: the setting alone does not do that.
        ApplyHotkeySetting(popup: null);

        Strings.Override = _settings.Language;
        RefreshTexts();
    }

    private void Render()
    {
        Trace($"Render toggle={_toggle.RectangleToScreen(_toggle.ClientRectangle)}");
        _displayed = Displayed;
        (byte mode, Color colour, bool on, byte brightness) = _displayed;
        bool wholeBoard = Target.DeviceKey == null;
        string customPreset = _shownEffect is { DeviceKey: null } picked ? picked.Preset : _state.CustomPreset;

        string effectKey;
        bool usesColour;

        // What the button paints. The same as what the rest of the window shows, except for a
        // custom preset, where the board-wide mode is only whatever was last picked before the
        // preset took over and would animate the button as something the board is not running.
        byte painted = mode;
        Color paintedColour = colour;
        byte paintedBrightness = brightness;

        // A custom preset is a bundle across channels, so it only names itself while the
        // selector is on "all channels"; with one channel picked, that channel's effect is
        // the honest thing to show.
        if (wholeBoard && customPreset.Length > 0)
        {
            effectKey = CustomKey(customPreset);
            usesColour = false;

            if (_customPresets.Get().Find(p => p.Name == customPreset) is CustomPreset active &&
                MostUsed(active) is CustomPresetEntry common)
            {
                painted = common.Mode;
                paintedColour = Color.FromArgb(common.Red, common.Green, common.Blue);
                paintedBrightness = common.Brightness > 0 ? common.Brightness : brightness;
            }
        }
        else
        {
            AuraPreset preset = AuraPresets.ByMode(mode) ?? AuraPresets.All[0];
            effectKey = preset.Key;
            usesColour = preset.UsesColour;
        }

        // An effect with a brightness of its own is on at full light from its first picture. Faded
        // over from a dimmed colour it would start out as dark as that was.
        bool wasDimmed = _toggle.Showing.Colour.ToArgb() != _paintedColour.ToArgb();
        bool fade = !(wasDimmed && AuraPresets.IsFirmwareMode(painted));
        if (AuraPresets.IsFirmwareMode(painted))
        {
            paintedBrightness = AuraState.MaxBrightness;
        }

        _paintedMode = painted;
        _paintedColour = paintedColour;

        (byte red, byte green, byte blue) =
            AuraState.Dim(paintedColour.R, paintedColour.G, paintedColour.B, paintedBrightness);

        _toggle.Animate = _settings.Animate;

        // A step of the slider still waiting to be painted is out of date now.
        _dimTimer.Stop();

        // The button previews what the lighting actually looks like, brightness included; the
        // chips and the list icons keep showing the pure colour, because that is the choice.
        // Before the new word is set: the old one is still needed for rolling out.
        _toggle.Show(on, painted, Color.FromArgb(red, green, blue), fade);
        _toggle.Text = on ? Strings.ButtonStateOn : Strings.ButtonStateOff;

        _effects.Colour = colour;

        // Includes a pick still waiting for its turn, see _shownEffect.
        _effects.ShowSelection(effectKey);

        _colours.Colour = colour;
        _colours.Invalidate();

        // Brightness scales the colour before it is sent, so the four
        // firmware-generated effects cannot be dimmed at all and the slider would be a control
        // that visibly does nothing. It follows the effect the button is actually animating,
        // which under a custom preset is that preset's most-used channel rather than the
        // board-wide mode the preset replaced: the same test PreviewBrightness makes. Also hidden
        // while what the selector points at is off: a dimmer for lights that are dark has nothing
        // to show, and a stored value is not worth a control that looks live but does nothing.
        bool showBrightness = on && (AuraPresets.ByMode(_paintedMode)?.UsesColour ?? false);

        // A knob the user is holding stays where it is, and so does what the button previews.
        if (_brightness.Adjusting && (_chosenBrightness.DeviceKey, _chosenBrightness.Channel) == Target)
        {
            PreviewBrightness();
        }
        else
        {
            _settingBrightnessFromRender = true;
            _brightness.Value = brightness;
            _settingBrightnessFromRender = false;
        }

        ShowBrightnessValue();

        // Everything in the notification area speaks for the whole board, never for whatever
        // single channel the selector happens to point at: the entry there switches the board
        // (same blunt gesture as the hotkey), so its label has to describe the board too.
        string boardEffect = _state.CustomPreset.Length > 0
            ? _state.CustomPreset
            : (AuraPresets.ByMode(_state.Mode) ?? AuraPresets.All[0]).DisplayName;

        _trayLighting.Text = _state.On ? Strings.ButtonStateOn : Strings.ButtonStateOff;
        _trayLighting.Checked = _state.On;
        UpdateTrayEffectChecks();

        // NotifyIcon.Text throws past 128 characters: AuraFiles.Caption already keeps a stored
        // preset name (at most 40) well under that, but a long translated WindowTitle plus a
        // near-40-character preset name could still add up past it. Capped here at well under
        // half of 128, hard, so no combination of the two ever can.
        _tray.Text = AuraFiles.Caption(
            $"{Strings.WindowTitle} - {(_state.On ? boardEffect : Strings.ButtonStateOff)}", 63);
        _tray.Icon = _state.On ? (_iconOnTray ?? Icon) : (_iconOff ?? Icon);

        ResizeToContent(usesColour, showBrightness);
    }

    /// <summary>
    /// The entry a custom preset repeats most across its channels: the effect the board is mostly
    /// running while that preset is on, which is what the button animates instead of the
    /// board-wide mode the preset replaced. The entry itself is returned rather than just the
    /// mode, so the button can take its colour and brightness from the same channel rather than
    /// pairing an effect with a colour no channel actually has. A tie goes to whichever comes
    /// first, which is the order the editor lists the channels in.
    /// </summary>
    private static CustomPresetEntry? MostUsed(CustomPreset preset)
    {
        var counted = new Dictionary<byte, int>();
        CustomPresetEntry? best = null;
        int most = 0;

        foreach (CustomPresetEntry entry in preset.Entries)
        {
            counted.TryGetValue(entry.Mode, out int seen);
            counted[entry.Mode] = ++seen;

            if (seen > most)
            {
                most = seen;
                best = entry;
            }
        }

        // The winning mode's first entry, not the one that happened to push the count over: with
        // three channels breathing and the third one a different colour, the button should show
        // the colour the run of them starts with.
        return best == null ? null : preset.Entries.Find(entry => entry.Mode == best.Mode);
    }

}
