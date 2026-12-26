using System;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;

namespace AuraToggle;

/// <summary>
/// User preferences. Kept next to the remembered lighting state, in
/// <c>%LOCALAPPDATA%\aura-toggle\settings.json</c>.
/// </summary>
internal sealed record AuraSettings(
    bool MinimiseOnClose,
    string StartAction,
    bool CloseAfterStart,
    bool Animate,
    bool AlwaysOnTop,
    string Language,
    bool HotkeyEnabled,
    int Hotkey,
    int? WindowX,
    int? WindowY,
    int? WindowWidth)
{
    /// <summary>Leave the lighting untouched when the tool starts.</summary>
    public const string StartActionNone = "";

    /// <summary>Switch the lighting off when the tool starts.</summary>
    public const string StartActionOff = "off";

    /// <summary>
    /// Start action prefix for a custom preset, followed by the preset's exact name. Built-in
    /// effect keys never contain a colon, so the two can never be mistaken for each other.
    /// </summary>
    public const string StartActionCustomPrefix = "custom:";

    public static string CustomStartAction(string presetName) => StartActionCustomPrefix + presetName;

    /// <summary>The custom preset a start action names, or null for any other action.</summary>
    public static string? CustomStartPreset(string action) =>
        action.StartsWith(StartActionCustomPrefix, StringComparison.Ordinal)
            ? action[StartActionCustomPrefix.Length..]
            : null;

    /// <summary>Follow the Windows display language.</summary>
    public const string LanguageAuto = "";

    public static readonly AuraSettings Default = new(
        MinimiseOnClose: false,
        StartAction: StartActionNone,
        CloseAfterStart: false,
        Animate: true,
        AlwaysOnTop: false,
        Language: LanguageAuto,
        HotkeyEnabled: false,
        Hotkey: HotKey.Default,
        WindowX: null,
        WindowY: null,
        WindowWidth: null);

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "AuraToggle";

    /// <summary>
    /// Where Task Manager's startup tab keeps its enabled/disabled mark per Run value. A value
    /// marked disabled there stays in the Run key, but Windows no longer starts it at logon.
    /// </summary>
    private const string StartupApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    /// <summary>
    /// Whether the Run entry was switched off in Task Manager. The first byte of the mark is even
    /// for enabled and odd for disabled; a missing mark means enabled.
    /// </summary>
    private static bool DisabledInWindows()
    {
        using RegistryKey? approved = Registry.CurrentUser.OpenSubKey(StartupApprovedKey);
        return approved?.GetValue(RunValue) is byte[] { Length: > 0 } mark && (mark[0] & 1) != 0;
    }

    /// <summary>
    /// Passed by the Run key entry. Only a start by Windows may open straight into the
    /// notification area; starting the tool by hand always shows the window.
    /// </summary>
    public const string AutoStartArgument = "-autostart";

    internal const string FileName = "settings.json";

    public static AuraSettings Load()
    {
        // A damaged or unreadable settings file must not stop the tool from switching lights,
        // and this runs before anything else in Main, so throwing here means never starting.
        using JsonDocument? document = AuraFiles.Read(FileName, JsonValueKind.Object);
        if (document == null)
        {
            return Default;
        }

        try
        {
            JsonElement root = document.RootElement;
            int storedHotkey = AuraFiles.JsonNumber(root, "hotkey", Default.Hotkey);
            int hotkey = ValidHotkey(storedHotkey);

            return new AuraSettings(
                MinimiseOnClose: AuraFiles.JsonFlag(root, "minimiseOnClose", Default.MinimiseOnClose),
                StartAction: ValidStartAction(AuraFiles.JsonText(root, "startAction", StartActionNone)),
                CloseAfterStart: AuraFiles.JsonFlag(root, "closeAfterStart", Default.CloseAfterStart),
                Animate: AuraFiles.JsonFlag(root, "animate", Default.Animate),
                AlwaysOnTop: AuraFiles.JsonFlag(root, "alwaysOnTop", Default.AlwaysOnTop),
                Language: AuraFiles.JsonText(root, "language", LanguageAuto),
                // A combination that is no longer accepted (Shift and a letter up to 1.7.3) leaves
                // the hotkey off: the default taking its place was never chosen by the user.
                HotkeyEnabled: hotkey == storedHotkey &&
                    AuraFiles.JsonFlag(root, "hotkeyEnabled", Default.HotkeyEnabled),
                Hotkey: hotkey,
                WindowX: AuraFiles.JsonNumberOrNull(root, "windowX"),
                WindowY: AuraFiles.JsonNumberOrNull(root, "windowY"),
                WindowWidth: AuraFiles.JsonNumberOrNull(root, "windowWidth"));
        }
        catch (Exception ex) when (AuraFiles.IsExpected(ex))
        {
            return Default;
        }
    }

    /// <summary>
    /// The start action is applied at logon without anyone looking, so only what the settings
    /// panel could have stored counts: nothing, off, the exact key of a built-in effect, or a
    /// custom preset by name. Anything else (a typo, an old or hand-edited value) reads as
    /// "leave the lighting alone" instead of quietly matching a nearby effect by forgiving name.
    /// </summary>
    private static string ValidStartAction(string action) =>
        action == StartActionNone || action == StartActionOff ||
        action.StartsWith(StartActionCustomPrefix, StringComparison.Ordinal) ||
        AuraPresets.All.Any(preset => preset.Key == action)
            ? action
            : StartActionNone;

    /// <summary>
    /// A hand-edited or corrupted <c>settings.json</c> could carry a packed hotkey the recorder
    /// itself would never produce (<see cref="HotKey.IsUsable"/> holds for both).
    /// Registering a bare key globally would swallow ordinary typing system-wide,
    /// and registering no key at all fails outright and switches the setting back off with no
    /// explanation, so anything malformed falls back to the default combination instead.
    /// </summary>
    private static int ValidHotkey(int packed)
    {
        const int knownModifiers = HotKey.ModControl | HotKey.ModAlt | HotKey.ModShift | HotKey.ModWin;
        int modifiers = HotKey.Modifiers(packed) & knownModifiers;
        int key = HotKey.VirtualKey(packed);

        return HotKey.IsUsable(modifiers, key) ? HotKey.Pack(modifiers, key) : HotKey.Default;
    }

    public void Save() => AuraFiles.Write(FileName, writer =>
    {
        writer.WriteStartObject();
        writer.WriteBoolean("minimiseOnClose", MinimiseOnClose);
        writer.WriteString("startAction", StartAction);
        writer.WriteBoolean("closeAfterStart", CloseAfterStart);
        writer.WriteBoolean("animate", Animate);
        writer.WriteBoolean("alwaysOnTop", AlwaysOnTop);
        writer.WriteString("language", Language);
        writer.WriteBoolean("hotkeyEnabled", HotkeyEnabled);
        writer.WriteNumber("hotkey", Hotkey);

        if (WindowX.HasValue && WindowY.HasValue)
        {
            writer.WriteNumber("windowX", WindowX.Value);
            writer.WriteNumber("windowY", WindowY.Value);
        }

        if (WindowWidth.HasValue)
        {
            writer.WriteNumber("windowWidth", WindowWidth.Value);
        }

        writer.WriteEndObject();
    });

    /// <summary>
    /// Keeps a custom preset chosen as the start action pointing at the right preset: a rename
    /// carries the new name over, a delete (<paramref name="newName"/> null) falls back to leaving
    /// the lighting alone. Without this a renamed preset would silently stop applying at logon.
    /// </summary>
    public static void FollowPresetRename(string oldName, string? newName)
    {
        if (oldName == newName)
        {
            return;
        }

        using IDisposable guard = AuraFiles.Lock();

        AuraSettings settings = Load();
        if (CustomStartPreset(settings.StartAction) != oldName)
        {
            return;
        }

        (settings with { StartAction = newName == null ? StartActionNone : CustomStartAction(newName) }).Save();
    }

#if REVIEW
    private static bool _reviewAutoStart = true;
#endif

    /// <summary>
    /// The exe a Run value starts, or null for a value this type could not have written. Hand-edited
    /// values do not start with a quote the way the setter below always writes one: treated as
    /// belonging to someone else, not matched.
    /// </summary>
    private static string? RunTarget(string value)
    {
        if (value.Length == 0 || value[0] != '"')
        {
            return null;
        }

        int closingQuote = value.IndexOf('"', 1);
        return closingQuote < 0 ? null : value[1..closingQuote];
    }

    /// <summary>
    /// Whether Windows starts the tool at logon. Backed by the per-user Run key, so no
    /// administrator rights and no scheduled task are involved, and removing it is one click.
    /// </summary>
    public static bool AutoStart
    {
        get
        {
#if REVIEW
            if (AuraFiles.ReviewStore)
            {
                return _reviewAutoStart;
            }
#endif

            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);

                // A portable copy moved or deleted after the Run entry was written leaves the
                // entry itself behind: Windows starts nothing from it, so its mere presence
                // must not read as "on". Compared against the path actually running now: only a
                // value this copy itself could have written counts.
                if (key?.GetValue(RunValue) is not string value || Environment.ProcessPath is not string exe)
                {
                    return false;
                }

                return string.Equals(RunTarget(value), exe, StringComparison.OrdinalIgnoreCase) &&
                    !DisabledInWindows();
            }
            catch (Exception ex) when (AuraFiles.IsExpected(ex))
            {
                return false;
            }
        }

        set
        {
#if REVIEW
            // The surface tool's switch flips for real but never reaches the registry.
            if (AuraFiles.ReviewStore)
            {
                _reviewAutoStart = value;
                return;
            }
#endif

            try
            {
                // Without a path to point the Run entry at there is nothing to write, and
                // falling through to DeleteValue would silently turn autostart off instead.
                if (value && Environment.ProcessPath == null)
                {
                    return;
                }

                using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value && Environment.ProcessPath is string exe)
                {
                    key.SetValue(RunValue, $"\"{exe}\" {AutoStartArgument}");
                }
                else if (key.GetValue(RunValue) is string stored &&
                    string.Equals(RunTarget(stored), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                {
                    key.DeleteValue(RunValue, throwOnMissingValue: false);
                }
                else
                {
                    // The entry belongs to another copy of the tool, an installed one say, whose
                    // autostart a portable copy must not switch off.
                    return;
                }

                // Turning autostart on here is the user's own explicit choice, so an older
                // "disabled" mark from Task Manager must not keep overruling it; turning it off
                // leaves nothing behind either.
                using RegistryKey? approved = Registry.CurrentUser.OpenSubKey(StartupApprovedKey, writable: true);
                approved?.DeleteValue(RunValue, throwOnMissingValue: false);
            }
            catch (Exception ex) when (AuraFiles.IsExpected(ex))
            {
                // A locked down machine may forbid the Run key. The rest of the tool works.
            }
        }
    }
}
