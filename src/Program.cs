using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;

// The tool's own P/Invoke calls load their libraries from System32 only, so a hid.dll or dwmapi.dll
// planted beside a portable exe is never picked up by them.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace AuraToggle;

internal static partial class Program
{
    private const int AttachParentProcess = -1;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private static readonly IntPtr Broadcast = new(0xFFFF);

    /// <summary>Asks an already running window to come back from the notification area.</summary>
    public static readonly uint ShowWindowMessage = RegisterWindowMessage("AuraToggle.Show");

    /// <summary>True when Windows started the tool at logon rather than the user.</summary>
    public static bool LaunchedAtStartup { get; private set; }

    /// <summary>
    /// Set once the main window exists, so a fatal exception on a worker thread (where
    /// <see cref="Application.MessageLoop"/> reads false, that property being per-thread rather
    /// than per-process) still has somewhere to marshal the error dialog to instead of falling
    /// through to a silent <see cref="Environment.Exit"/>.
    /// </summary>
    private static ToggleForm? _mainForm;

    /// <summary>
    /// The version as the release carries it: "1.1.0", not the four part assembly version
    /// "1.1.0.0", so what the tool reports matches the tag and the setup's file name.
    /// </summary>
    internal static string VersionText =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0]
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "?";

    [STAThread]
    private static int Main(string[] args)
    {
        // First of all, before anything that reads a file: a profile folder that cannot be read
        // makes the two lines below throw, and without the handlers already in place that is a
        // raw .NET crash box instead of this tool's own error dialog.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => HandleFatal(e.Exception, "UI thread");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            HandleFatal(e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString()), "Unhandled");

#if REVIEW
        // Before anything reads or writes the data folder: the surface tool swaps it for a
        // throwaway one first. Exists only in the review build.
        if (args.Length >= 1 && Normalise(args[0]) is "review" or "shot")
        {
            return RunSurfaceTool(args);
        }
#endif

        // The language choice also governs usage and error output on the command line.
        AuraSettings launchSettings = AuraSettings.Load();
        Strings.Override = launchSettings.Language;
        AuraLog.Info($"Start {VersionText}");

        LaunchedAtStartup = args.Length == 1 && args[0] == AuraSettings.AutoStartArgument;

        // Set the start lighting and leave again, without a window or a tray icon. Done before
        // the single-instance check on purpose: holding that lock while waiting for a controller
        // that is still coming up at logon would make opening the tool by hand in those seconds
        // do nothing at all.
        if (LaunchedAtStartup && launchSettings is { CloseAfterStart: true } &&
            launchSettings.StartAction != AuraSettings.StartActionNone)
        {
            return ApplyStartActionAndExit(launchSettings.StartAction);
        }

        if (args.Length == 0 || LaunchedAtStartup)
        {
            return RunWindow();
        }

        try
        {
            return Run(args);
        }
        catch (AuraNotFoundException ex)
        {
            AuraLog.Error("CLI", ex);
            WriteError(ex.Message);
            return ex.ExitCode;
        }
        catch (IOException ex)
        {
            AuraLog.Error("CLI", ex);
            WriteError(ex.Message);
            return 5;
        }
    }

    /// <summary>The window path: one instance at a time, until the window closes.</summary>
    private static int RunWindow()
    {
        // A second start hands over to the instance already running, which may be sitting
        // in the notification area with no window to click.
        using var single = CreateSingleInstanceMutex(out bool first);
        if (!first)
        {
            PostMessage(Broadcast, ShowWindowMessage, IntPtr.Zero, IntPtr.Zero);
            return 0;
        }

        ApplicationConfiguration.Initialize();
#pragma warning disable WFO5001 // colour mode support is still marked experimental
        Application.SetColorMode(SystemColorMode.System);
#pragma warning restore WFO5001
        var form = new ToggleForm();
        _mainForm = form;
        Application.Run(form);
        GC.KeepAlive(single);
        return 0;
    }

    // A custom preset's name is the user's own text and the log ends up pasted into public
    // issues, so it is logged by kind only.
    private static string LogName(string action) =>
        action.StartsWith(AuraSettings.StartActionCustomPrefix, StringComparison.Ordinal) ? "custom preset" : action;

    /// <summary>
    /// The headless half of autostart. A controller can still be enumerating when the logon
    /// launch arrives, so a missing one is retried for a while before giving up; the outcome is
    /// written to the log, the only place a run without a window can report to.
    /// </summary>
    private static int ApplyStartActionAndExit(string action)
    {
        const int attempts = 20;
        const int pauseMs = 3000;

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                string snapshot;
                using (AuraFiles.HardwareLock())
                {
                    if (ApplyStartAction(action) == null)
                    {
                        AuraLog.Info($"Start action \"{LogName(action)}\" names nothing that exists any more, left the lighting alone.");
                        return 0;
                    }

                    // Taken under the same lock as the apply, so nothing written in between can
                    // end up as the baseline the re-asserting compares against.
                    snapshot = LightingRecords();
                }

                AuraLog.Info($"Start action \"{LogName(action)}\" applied.");
                foreach (int pause in ReassertPausesMs)
                {
                    Thread.Sleep(pause);
                    if (ReassertStartAction(action, ref snapshot) == null)
                    {
                        break;
                    }
                }

                AuraLog.Info("Start action settled, exiting without a window.");
                return 0;
            }
            catch (AuraNotFoundException ex) when (!ex.WorthRetrying)
            {
                // The reason is already in the log, from where it was found out.
                return ex.ExitCode;
            }
            catch (Exception ex) when (ex is AuraNotFoundException or IOException)
            {
                if (attempt == attempts)
                {
                    AuraLog.Error("Start action", ex);
                    return ex is AuraNotFoundException notFound ? notFound.ExitCode : 5;
                }

                Thread.Sleep(pauseMs);
            }
        }
    }

    /// <summary>
    /// How long after the start lighting it is sent again, one pause before each round. The
    /// controller answers and takes the burst as soon as it enumerates, but the board can still
    /// reset its lighting after that (the USB hub settling, a fast-startup resume, another
    /// lighting service starting up) and leave every header dark, so it is sent a few more times
    /// during the first minute after logon.
    /// </summary>
    public static readonly int[] ReassertPausesMs = [5000, 10000, 15000, 30000];

    /// <summary>
    /// One round of sending the start lighting again. Re-sending what is already showing changes
    /// nothing visible. As soon as the lighting was changed from anywhere else since
    /// <paramref name="snapshot"/> (the window, the command line, the hotkey), the records on disk
    /// differ and this returns null without touching anything, so a choice the user just made is
    /// never undone; the caller stops there.
    /// </summary>
    /// <param name="snapshot">The records as last left by the start action, updated after the round.</param>
    /// <returns>The state afterwards, or null once the lighting was changed by someone else.</returns>
    public static AuraState? ReassertStartAction(string action, ref string snapshot)
    {
        using (AuraFiles.HardwareLock())
        {
            if (LightingRecords() != snapshot)
            {
                AuraLog.Info("Lighting changed since the start action, no longer re-asserting it.");
                return null;
            }

            AuraState state = AuraState.Load();
            try
            {
                // The lock is re-entrant on this thread, so the apply below holds it straight
                // through and nothing can slip in between the check and the write.
                state = ApplyStartAction(action) ?? state;
            }
            catch (Exception ex) when (ex is AuraNotFoundException or IOException)
            {
                // The controller dropping out for a moment is exactly what this is for: the
                // next round tries again.
                AuraLog.Warn($"Start action re-assert: {ex.GetType().Name}: {ex.Message}");
            }

            snapshot = LightingRecords();
            return state;
        }
    }

    /// <summary>The stored lighting records as raw text, to tell whether anyone changed them.</summary>
    public static string LightingRecords()
    {
        static string Text(string name)
        {
            try
            {
                return File.ReadAllText(AuraFiles.PathTo(name));
            }
            catch (Exception ex) when (AuraFiles.IsExpected(ex))
            {
                return "";
            }
        }

        return Text(AuraState.FileName) + "\n" + Text(AuraChannelStates.FileName);
    }

    /// <summary>
    /// Puts the lighting into the state a start action names: off, a built-in effect in the
    /// remembered colour, or a custom preset. Shared by the window and the headless autostart.
    /// Returns null when the action names a preset that no longer exists.
    /// </summary>
    public static AuraState? ApplyStartAction(string action)
    {
        if (action == AuraSettings.StartActionOff)
        {
            return Switch(on: false);
        }

        if (AuraSettings.CustomStartPreset(action) is string name)
        {
            return AuraCustomPresets.Load().Find(p => p.Name == name) is CustomPreset custom
                ? ApplyCustomPreset(custom)
                : null;
        }

        return action != AuraSettings.StartActionNone && AuraPresets.Find(action) is AuraPreset preset
            ? ApplyPreset(preset)
            : null;
    }

    /// <summary>
    /// A plain named <see cref="Mutex"/> lives in the caller's Terminal Services session, not the
    /// machine: two sessions of the same account (a physical logon plus a Remote Desktop one)
    /// would each see themselves as the first instance and both open the one physical controller.
    /// The "Global\" prefix makes it machine-wide instead, which is what "one instance" is meant
    /// to guarantee here. Falls back to a session-local name if creating a global object is
    /// denied: a locked-down policy blocking that is rare, and failing open (one instance per
    /// session) beats not starting at all.
    /// </summary>
    private static Mutex CreateSingleInstanceMutex(out bool first)
    {
        try
        {
            return new Mutex(initiallyOwned: true, @"Global\AuraToggle.SingleInstance", out first);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            AuraLog.Info("Global single-instance lock denied, falling back to per-session.");
            return new Mutex(initiallyOwned: true, "AuraToggle.SingleInstance", out first);
        }
    }

    /// <summary>
    /// The last line of defence: an exception nothing more specific caught. Logged always; shown
    /// in <see cref="ErrorDialog"/> whenever there is a UI thread left to paint it on: the
    /// command-line branch never starts one, so it falls through to stderr and exit code 5
    /// instead, matching how <see cref="AuraNotFoundException"/> and <see cref="IOException"/> are
    /// already reported there.
    /// </summary>
    /// <remarks>
    /// <see cref="Application.MessageLoop"/> is per-thread: it reads true on the UI thread (the
    /// common case, <see cref="Application.ThreadException"/>) but false for
    /// <see cref="AppDomain.UnhandledException"/> firing on a worker thread, even with the
    /// window very much still open: that would fall through to <see cref="Environment.Exit"/>
    /// with nothing shown at all. <see cref="_mainForm"/> covers that case by marshalling the
    /// dialog over with <see cref="Control.BeginInvoke(Delegate)"/> instead.
    /// </remarks>
    private static void HandleFatal(Exception ex, string context)
    {
        // Exiting only once the dialog itself closes: Application.Exit tears down every form on
        // the thread, so calling it right away closed the dialog before the user could read or
        // copy the one detail text describing what went wrong.
        if (Application.MessageLoop)
        {
            ErrorDialog.Report(ex, context, owner: null, onClosed: Application.Exit);
            return;
        }

        if (_mainForm is { IsDisposed: false, IsHandleCreated: true } form)
        {
            try
            {
                // BeginInvoke only queues the dialog: it does not wait for it, and this method
                // returning is exactly what AppDomain.UnhandledException treats as "handled",
                // after which the runtime tears the process down right away. Undoing that requires
                // actually blocking this (crashing) thread until the dialog closes, or the queued
                // Report() would never get a turn to run before the process is already gone.
                // Not disposed: the dialog may still set them after this thread gave up waiting.
                // A UI thread that never gets to the dialog is given up on after 30 seconds; once
                // it is showing, the process lives until the user closes it.
                var shown = new ManualResetEventSlim(false);
                var closed = new ManualResetEventSlim(false);
                form.BeginInvoke(() =>
                {
                    shown.Set();
                    ErrorDialog.Report(ex, context, owner: null, onClosed: () =>
                    {
                        Application.Exit();
                        closed.Set();
                    });
                });

                if (shown.Wait(TimeSpan.FromSeconds(30)))
                {
                    closed.Wait();
                    return;
                }
            }
            catch (InvalidOperationException)
            {
                // The handle died between the check above and the call: fall through to the
                // console/exit path below like there was never a window to use.
            }
        }

        AuraLog.Error(context, ex);
        WriteError(ex.Message);
        Environment.Exit(5);
    }

    internal static int Run(string[] args)
    {
        (List<string> rest, string? deviceArg, string? channelArg) = ExtractTargeting(args);
        if (rest.Count == 0)
        {
            return Usage();
        }

        string command = Normalise(rest[0]);

        // These four never look at deviceArg/channelArg at all: a custom preset names its own
        // channels, and the other three have nothing to target. Silently dropping a -device or
        // -channel typed alongside one of them read as "it worked" when it did nothing.
        if ((deviceArg != null || channelArg != null) &&
            command is "version" or "list" or "status" or "custom" or "help" or "h" or "?")
        {
            return Usage();
        }

        if (command is "help" or "h" or "?" && rest.Count == 1)
        {
            return PrintHelp();
        }

        if (command == "version" && rest.Count == 1)
        {
            WriteLine(VersionText);
            return 0;
        }

        if (command == "list" && rest.Count == 1)
        {
            return PrintList();
        }

        if (command == "status" && rest.Count == 1)
        {
            return PrintStatus(json: false);
        }

        if (command == "status" && rest.Count == 2 && Normalise(rest[1]) == "json")
        {
            return PrintStatus(json: true);
        }

        if (command == "custom" && rest.Count == 2)
        {
            // By name first, since that is unambiguous; a name has to lose to a number that
            // happens to also be a preset's name, but not the other way round: PrintList's own
            // numbering only stays valid for as long as nothing is added, removed or reordered.
            // The command line accepts forgiving spelling like -preset does; the name the program
            // itself remembers (state.CustomPreset) was written by us, so that stays exact-only.
            List<CustomPreset> presets = AuraCustomPresets.Load();
            CustomPreset? custom = presets.Find(p => p.Name == rest[1]) ??
                presets.Find(p => AuraPresets.Normalise(p.Name) == AuraPresets.Normalise(rest[1])) ??
                (int.TryParse(rest[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
                    && index >= 1 && index <= presets.Count ? presets[index - 1] : null);
            if (custom == null)
            {
                return Usage();
            }

            ApplyCustomPreset(custom);
            return 0;
        }

        if (ParseApply(command, rest) is not ApplyAction apply)
        {
            return Usage();
        }

        if (deviceArg == null && channelArg == null)
        {
            // Held around the whole command, not only the switch: a toggle reads the stored
            // state first, and a shortcut pressed twice in quick succession would otherwise let
            // both runs read the same state and switch the same way. The mutex is re-entrant,
            // so the lock Switch takes itself on this thread does not wait on this one.
            using IDisposable untargetedGuard = AuraFiles.HardwareLock();
            return apply(null, -1, null, null);
        }

        // A device number that is no number at all is a typo on every machine, so it gets the
        // usage error before the search instead of "no controller" where none is attached.
        if (deviceArg != null &&
            (!int.TryParse(deviceArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out int deviceNumber) ||
             deviceNumber < 1))
        {
            WriteError(Strings.ErrorDeviceNotFound);
            return 2;
        }

        // One discovery serves both the lookup of the named target and the action, under one
        // hardware lock, so the controllers are not handshaken again for every step.
        using IDisposable guard = AuraFiles.HardwareLock();
        if (!AuraDevice.TryDiscoverAll(out List<AuraDevice> devices, out int discoverError))
        {
            WriteError(ListErrorText(discoverError));
            return discoverError;
        }

        try
        {
            List<AuraDeviceSummary> summaries = AuraDevice.Summarize(devices);
            if (!TryResolveTarget(deviceArg, channelArg, summaries, out string? targetDevice,
                    out int targetChannel, out int targetingError))
            {
                return targetingError;
            }

            return apply(targetDevice, targetChannel, devices, summaries);
        }
        finally
        {
            Close(devices);
        }
    }

    /// <summary>
    /// One parsed on/off/toggle/preset/brightness command, run against its target.
    /// <c>devices</c> are the controllers a targeted call already opened (null for the whole
    /// board); the caller disposes them.
    /// </summary>
    internal delegate int ApplyAction(string? targetDevice, int targetChannel, List<AuraDevice>? devices,
        List<AuraDeviceSummary>? summaries);

    /// <summary>
    /// Checks the arguments of an on/off/toggle/preset/brightness command and returns what to run,
    /// or null when they are not a command this accepts. Kept apart from running it, so a typo is
    /// reported as one before a targeted call goes looking for controllers: otherwise the same
    /// wrong argument gave a usage error on one machine and "no controller" on another.
    /// </summary>
    internal static ApplyAction? ParseApply(string command, List<string> rest)
    {
        if (rest.Count == 1 && command is "on" or "off")
        {
            bool on = command == "on";
            return (targetDevice, targetChannel, devices, _) =>
            {
                Switch(on, targetDevice, targetChannel, devices);
                return 0;
            };
        }

        if (rest.Count == 1 && command == "toggle")
        {
            return (targetDevice, targetChannel, devices, summaries) =>
            {
                // A single channel decides by its own remembered state, not the board's: the whole
                // point of targeting one channel is that it can differ from the others. A channel
                // with no record of its own has never been switched on its own, so it still follows
                // whatever the board is doing.
                bool currentlyOn = targetChannel >= 0
                    ? AuraChannelStates.Get(AuraChannelStates.All(), targetDevice!, targetChannel)?.On
                        ?? AuraState.Load().On
                    : !string.IsNullOrEmpty(targetDevice)
                        ? ControllerIsOn(targetDevice, summaries!)
                        : AuraState.Load().On;

                Switch(!currentlyOn, targetDevice, targetChannel, devices);
                return 0;
            };
        }

        if (command == "preset" && rest.Count is 2 or 3)
        {
            AuraPreset? preset = AuraPresets.Find(rest[1]);
            if (preset == null)
            {
                return null;
            }

            Color? colour = null;
            if (rest.Count == 3)
            {
                if (!TryParseColour(rest[2], out Color parsed))
                {
                    return null;
                }

                colour = parsed;
            }

            return (targetDevice, targetChannel, devices, _) =>
            {
                ApplyPreset(preset, colour, targetDevice, targetChannel, devices);
                return 0;
            };
        }

        if (command == "brightness" && rest.Count == 2)
        {
            if (!byte.TryParse(rest[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte percent) ||
                percent > AuraState.MaxBrightness)
            {
                return null;
            }

            // Below the floor is clamped rather than rejected: "-brightness 0" reads as "as dim as
            // this tool goes", not a typo worth an error: unlike a value above the ceiling, which
            // is far more likely to be one.
            byte level = Math.Max(percent, AuraState.MinBrightness);
            return (targetDevice, targetChannel, devices, _) =>
            {
                SetBrightness(level, targetDevice, targetChannel, devices);
                return 0;
            };
        }

        return null;
    }

    /// <summary>
    /// Pulls <c>-device</c> and <c>-channel</c> out of the argument list wherever they appear,
    /// each consuming the token right after it; everything else stays in order for the existing
    /// positional parsing below to see unchanged.
    /// </summary>
    internal static (List<string> Positional, string? Device, string? Channel) ExtractTargeting(string[] args)
    {
        var rest = new List<string>();
        string? device = null;
        string? channel = null;

        for (int i = 0; i < args.Length; i++)
        {
            // Unlike -on/-off, which accept a bare word precisely because they take no value of
            // their own, these two consume whatever token follows, so a leading dash (or slash)
            // is required to tell the flag apart from a positional value that happens to spell
            // the same word, such as a channel or preset genuinely named "device" or "channel".
            bool flagLike = args[i].Length > 0 && (args[i][0] == '-' || args[i][0] == '/');
            string normalised = Normalise(args[i]);

            if (flagLike && normalised == "device" && i + 1 < args.Length)
            {
                device = args[++i];
            }
            else if (flagLike && normalised == "channel" && i + 1 < args.Length)
            {
                channel = args[++i];
            }
            else
            {
                rest.Add(args[i]);
            }
        }

        return (rest, device, channel);
    }

    /// <summary>
    /// Turns <c>-device</c>/<c>-channel</c> into the (deviceKey, channel) pair every apply method
    /// already takes, against the controllers the caller already discovered.
    /// </summary>
    internal static bool TryResolveTarget(string? deviceArg, string? channelArg,
        List<AuraDeviceSummary> devices, out string? deviceKey, out int channel, out int errorExitCode)
    {
        deviceKey = null;
        channel = -1;
        errorExitCode = 0;

        List<ChannelEntry> entries = FlattenChannels(devices);

        int? deviceNumber = null;
        if (deviceArg != null)
        {
            if (!int.TryParse(deviceArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ||
                number < 1 || number > devices.Count)
            {
                WriteError(Strings.ErrorDeviceNotFound);
                errorExitCode = 2;
                return false;
            }

            deviceNumber = number;
            deviceKey = devices[number - 1].Key;
        }

        if (channelArg == null)
        {
            return true;
        }

        List<ChannelEntry> pool = deviceNumber == null
            ? entries
            : entries.FindAll(e => e.DeviceNumber == deviceNumber.Value);

        ChannelEntry? resolved = ResolveChannelEntry(channelArg, pool, out List<string> candidates);
        if (resolved == null)
        {
            WriteError(Strings.ErrorChannelNotFound);
            foreach (string candidate in candidates)
            {
                WriteError(candidate);
            }

            errorExitCode = 2;
            return false;
        }

        deviceKey = resolved.DeviceKey;
        channel = resolved.ChannelIndex;
        return true;
    }

    /// <summary>One channel, numbered for <c>-list</c>/<c>-status</c> and <c>-channel</c>.</summary>
    internal sealed record ChannelEntry(string DeviceKey, int ChannelIndex, int DeviceNumber, int ChannelNumber,
        int FlatNumber, AuraChannel Channel);

    internal static List<ChannelEntry> FlattenChannels(List<AuraDeviceSummary> devices)
    {
        var list = new List<ChannelEntry>();
        int flat = 0;

        for (int d = 0; d < devices.Count; d++)
        {
            for (int c = 0; c < devices[d].Channels.Count; c++)
            {
                flat++;
                list.Add(new ChannelEntry(devices[d].Key, devices[d].Channels[c].Index, d + 1, c + 1, flat,
                    devices[d].Channels[c]));
            }
        }

        return list;
    }

    /// <summary>
    /// Matches, in order: the flat number from <c>-list</c>, the "controller.channel" form, the
    /// default channel name in either language, and a name of the user's own: the same forgiving
    /// compare (case, spaces, hyphens ignored) already used for preset names. Zero or more than
    /// one match is not resolved here; the caller reports it as unknown or ambiguous either way,
    /// with every entry in <paramref name="pool"/> listed as a possible target.
    /// </summary>
    internal static ChannelEntry? ResolveChannelEntry(string text, List<ChannelEntry> pool, out List<string> candidates)
    {
        candidates = new List<string>();

        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int flat) &&
            pool.Find(e => e.FlatNumber == flat) is ChannelEntry byFlat)
        {
            return byFlat;
        }

        string[] parts = text.Split('.');
        if (parts.Length == 2 &&
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int deviceNumber) &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int channelNumber) &&
            pool.Find(e => e.DeviceNumber == deviceNumber && e.ChannelNumber == channelNumber) is ChannelEntry byDotted)
        {
            return byDotted;
        }

        string wanted = AuraPresets.Normalise(text);
        Dictionary<string, string> customNames = AuraChannelNames.All();
        List<ChannelEntry> matches = pool.FindAll(e => ChannelNameMatches(e, wanted, customNames));

        if (matches.Count == 1)
        {
            return matches[0];
        }

        candidates = pool.ConvertAll(DescribeChannel);
        return null;
    }

    internal static bool ChannelNameMatches(ChannelEntry entry, string wanted, Dictionary<string, string> customNames)
    {
        if (AuraChannelNames.Get(customNames, entry.DeviceKey, entry.ChannelIndex) is string own &&
            AuraPresets.Normalise(own) == wanted)
        {
            return true;
        }

        return Strings.Codes.Any(language =>
            AuraPresets.Normalise(DefaultChannelName(entry.Channel, language)) == wanted);
    }

    internal static string DefaultChannelName(AuraChannel channel, string language) => channel.Onboard
        ? Strings.InLanguage("ChannelOnboard", language)
        : string.Format(CultureInfo.InvariantCulture, Strings.InLanguage("ChannelHeader", language), channel.Header);

    /// <summary>"&lt;flat&gt;\t&lt;device&gt;.&lt;channel&gt;\t&lt;name&gt;": the identifiers
    /// <c>-channel</c> accepts, always in English regardless of the display language so a script
    /// reading <c>-list</c> does not break when the user switches it.</summary>
    internal static string DescribeChannel(ChannelEntry entry) =>
        $"{entry.FlatNumber}\t{entry.DeviceNumber}.{entry.ChannelNumber}\t{DefaultChannelName(entry.Channel, "en")}";

    /// <summary>One "  &lt;name&gt;   &lt;description&gt;" line of the help, in one column layout.</summary>
    private static string Row(string name, string description) => "  " + name.PadRight(24) + description;

    /// <summary>
    /// The full reference for the command line. Deliberately English whatever the interface
    /// language is, for the same reason <c>-list</c> and <c>-status</c> are: this is what gets
    /// pasted into a script, a batch file or a bug report, and it should read the same for
    /// everyone. The short usage line the error paths print stays translated.
    /// </summary>
    internal static int PrintHelp()
    {
        WriteLine($"Aura Toggle {VersionText}");
        WriteLine("Switches ASUS Aura mainboard lighting. Nothing is written to the controller's");
        WriteLine("flash, so a reboot always restores the BIOS lighting.");
        WriteLine("");
        WriteLine("Usage: AuraToggle.exe [command] [options]");
        WriteLine("");
        WriteLine("Starting it with no command at all opens the window.");
        WriteLine("");
        WriteLine("Commands:");
        WriteLine("  -on                     Switch the lighting on, each channel to its own last look.");
        WriteLine("  -off                    Switch the lighting off.");
        WriteLine("  -toggle                 Switch on if it is off, off if it is on.");
        WriteLine("  -preset <effect> [rgb]  Apply an effect, optionally with a colour.");
        WriteLine(Row($"-brightness <{AuraState.MinBrightness}-{AuraState.MaxBrightness}>",
            "Set the brightness in percent. Does nothing for the"));
        WriteLine(Row("", "effects the firmware colours itself."));
        WriteLine("  -custom <name|number>   Apply a preset saved in the window, by name or by");
        WriteLine(Row("", "its number from -list."));
        WriteLine("  -list                   List every controller and channel with its identifiers.");
        WriteLine(Row("-status [--json]", "Print the effect, colour, brightness and state per"));
        WriteLine(Row("", "channel, as text or as one line of JSON."));
        WriteLine("  --version               Print the version number.");
        WriteLine("  -help                   Show this text.");
        WriteLine("");
        WriteLine("Options (for -on, -off, -toggle, -preset and -brightness):");
        WriteLine("  -device <n>             Limit to one controller, numbered as in -list.");
        WriteLine("  -channel <id>           Limit to one channel: its number from -list, the");
        WriteLine("                          \"controller.channel\" form, or its name.");
        WriteLine("");
        WriteLine($"Effects: {AuraPresets.Names}");
        WriteLine("Colours: #RRGGBB, RRGGBB or a common colour name such as \"red\".");
        WriteLine("");
        WriteLine("A command may be written with one dash, two, or a slash: -on, --on and /on are");
        WriteLine("the same. -device and -channel always need their leading dash, so a channel or");
        WriteLine("preset genuinely named \"device\" is not mistaken for the option.");
        WriteLine("");
        WriteLine("Exit codes: 0 success, 2 bad arguments, 3 no controller found,");
        WriteLine("            4 controller busy, 5 read or write failed.");
        WriteLine("");
        WriteLine("Examples:");
        WriteLine("  AuraToggle.exe -off");
        WriteLine("  AuraToggle.exe -preset static #FF0000");
        WriteLine("  AuraToggle.exe -preset breathing red -channel 2");
        WriteLine("  AuraToggle.exe -brightness 40 -device 1");
        return 0;
    }

    /// <summary>The message that goes with the exit code <see cref="AuraDevice.ListDevices(out int)"/> reports.</summary>
    internal static string ListErrorText(int exitCode) => exitCode switch
    {
        4 => Strings.ErrorControllerBusy,
        5 => Strings.ErrorWriteGeneric,
        _ => Strings.ErrorControllerNotFound,
    };

    internal static int PrintList()
    {
        List<AuraDeviceSummary> devices = AuraDevice.ListDevices(out int errorExitCode);
        if (devices.Count == 0)
        {
            WriteError(ListErrorText(errorExitCode));
            return errorExitCode;
        }

        WriteLine("Devices:");
        for (int d = 0; d < devices.Count; d++)
        {
            WriteLine($"{d + 1}\t{devices[d].Name}");
        }

        WriteLine("");
        WriteLine("Channels:");
        foreach (ChannelEntry entry in FlattenChannels(devices))
        {
            WriteLine(DescribeChannel(entry));
        }

        List<CustomPreset> presets = AuraCustomPresets.Load();
        if (presets.Count > 0)
        {
            WriteLine("");
            WriteLine("Presets:");
            for (int p = 0; p < presets.Count; p++)
            {
                WriteLine($"{p + 1}\t{presets[p].Name}");
            }
        }

        return 0;
    }

    internal static int PrintStatus(bool json)
    {
        List<AuraDeviceSummary> devices = AuraDevice.ListDevices(out int errorExitCode);
        if (devices.Count == 0)
        {
            WriteError(ListErrorText(errorExitCode));
            return errorExitCode;
        }

        AuraState state = AuraState.Load();
        Dictionary<string, ChannelLighting> remembered = AuraChannelStates.All();
        List<ChannelEntry> channels = FlattenChannels(devices);

        if (json)
        {
            WriteLine(StatusJson(state, remembered, channels));
            return 0;
        }

        WriteLine(FormatStatusLine("Board", state.On, state.Mode, state.Red, state.Green, state.Blue,
            state.Brightness.ToString(CultureInfo.InvariantCulture)));

        foreach (ChannelEntry entry in channels)
        {
            string label = DescribeChannel(entry);
            ChannelLighting? own = AuraChannelStates.Get(remembered, entry.DeviceKey, entry.ChannelIndex);

            WriteLine(own == null
                ? $"{label}\tfollows board"
                : FormatStatusLine(label, own.On, own.Mode, own.Red, own.Green, own.Blue,
                    own.Brightness == 0 ? "-" : own.Brightness.ToString(CultureInfo.InvariantCulture)));
        }

        return 0;
    }

    /// <summary>
    /// One line of JSON, machine-readable output for <c>-status --json</c>. A channel with no
    /// record of its own reports the board's own effect and colour (what it would actually run)
    /// with brightness 0, the same "follows the board" sentinel <c>channel-state.json</c> itself
    /// uses, rather than a null the caller would have to special-case.
    /// </summary>
    internal static string StatusJson(AuraState state, Dictionary<string, ChannelLighting> remembered,
        List<ChannelEntry> channels)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("on", state.On);
            writer.WriteString("effect", AuraPresets.ByMode(state.Mode)?.Key ?? "unknown");
            writer.WriteString("colour", $"#{state.Red:X2}{state.Green:X2}{state.Blue:X2}");
            writer.WriteNumber("brightness", state.Brightness);
            writer.WriteString("customPreset", state.CustomPreset);

            writer.WriteStartArray("channels");
            foreach (ChannelEntry entry in channels)
            {
                ChannelLighting? own = AuraChannelStates.Get(remembered, entry.DeviceKey, entry.ChannelIndex);
                bool on = own?.On ?? state.On;
                byte mode = own?.Mode ?? state.Mode;
                byte red = own?.Red ?? state.Red;
                byte green = own?.Green ?? state.Green;
                byte blue = own?.Blue ?? state.Blue;
                byte brightness = own?.Brightness ?? 0;

                writer.WriteStartObject();
                writer.WriteNumber("device", entry.DeviceNumber);
                writer.WriteNumber("channel", entry.ChannelNumber);
                writer.WriteString("name", DefaultChannelName(entry.Channel, "en"));
                writer.WriteString("effect", AuraPresets.ByMode(mode)?.Key ?? "unknown");
                writer.WriteString("colour", $"#{red:X2}{green:X2}{blue:X2}");
                writer.WriteNumber("brightness", brightness);
                writer.WriteBoolean("on", on);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    internal static string FormatStatusLine(string label, bool on, byte mode, byte red, byte green, byte blue,
        string brightness)
    {
        AuraPreset? preset = AuraPresets.ByMode(mode);
        string effectKey = preset?.Key ?? "unknown";
        string colour = preset?.UsesColour == true ? $"#{red:X2}{green:X2}{blue:X2}" : "-";

        return $"{label}\t{(on ? "on" : "off")}\t{effectKey}\t{colour}\tbrightness {brightness}";
    }

    /// <summary>Accepts #RRGGBB, RRGGBB and the common colour names.</summary>
    internal static bool TryParseColour(string value, out Color colour)
    {
        if (Theme.TryParseHex(value, out colour))
        {
            return true;
        }

        colour = Color.FromName(value.Trim());
        return colour.IsKnownColor && !colour.IsSystemColor && colour.A == 255;
    }

    internal static int Usage()
    {
        WriteError(Strings.UsageLine);
        WriteError(string.Format(CultureInfo.CurrentCulture, Strings.UsagePresets, AuraPresets.Names));
        return 2;
    }

    /// <summary>Accepts -on, --on, /on and on, in any casing.</summary>
    internal static string Normalise(string argument) => argument.TrimStart('-', '/').ToLowerInvariant();

    /// <summary>
    /// Attaching is idempotent by itself, but repeated calls still cost a kernel round trip:
    /// worth latching since <c>-list</c>/<c>-status</c> on a multi-controller board call this
    /// once per line.
    /// </summary>
    private static void EnsureConsole()
    {
        if (!_consoleAttached)
        {
            AttachConsole(AttachParentProcess);
            _consoleAttached = true;
        }
    }

    /// <summary>Reports to the console of the calling shell: this is a WinExe and owns none.</summary>
    private static void WriteError(string message)
    {
        EnsureConsole();
        Console.Error.WriteLine(message);
    }

    /// <summary>Same reasoning as <see cref="WriteError"/>, for <c>-list</c>/<c>-status</c>/<c>--version</c>.</summary>
    private static void WriteLine(string message)
    {
        EnsureConsole();
        Console.Out.WriteLine(message);
    }
}
