using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;

namespace AuraToggle;

/// <summary>Switching, effects, brightness and presets on the controllers, shared by the window and the command line.</summary>
internal static partial class Program
{
    /// <summary>
    /// Applies the stored effect or switches every channel off. Nothing is written to the
    /// controller flash, so a reboot always brings the mainboard lighting back.
    /// </summary>
    /// <param name="deviceKey">
    /// Limits the switch to one controller, matched by <see cref="AuraDevice.Key"/>. Null or
    /// empty means every controller: the default, and the only option on the command line.
    /// A remembered custom preset always targets every controller it names, so it is only
    /// re-applied when switching every device on at once.
    /// </param>
    /// <param name="channel">One channel of that controller, or -1 for all of them.</param>
    public static AuraState Switch(bool on, string? deviceKey = null, int channel = -1) =>
        Switch(on, deviceKey, channel, null);

    /// <param name="open">Controllers the caller already discovered and disposes itself; null discovers here.</param>
    internal static AuraState Switch(bool on, string? deviceKey, int channel, List<AuraDevice>? open)
    {
        // Locked around the whole read-modify-write: a command-line switch and one from the
        // window running at the same time would otherwise each save their own copy of
        // state.json and one change would vanish. Re-entrant on the same thread; the calls this
        // makes into AuraChannelStates and AuraChannelNames take the files lock under it.
        using IDisposable guard = AuraFiles.HardwareLock();

        AuraState state = AuraState.Load();
        bool presetUnmatched = false;

        if (on && string.IsNullOrEmpty(deviceKey) && state.CustomPreset.Length > 0)
        {
            CustomPreset? preset = AuraCustomPresets.Load().Find(p => p.Name == state.CustomPreset);
            if (preset == null)
            {
                // Deleted, or renamed by hand in presets.json, since it was applied: there is
                // nothing left to run, so it is dropped from the state just like an unmatched one.
                // Not when presets.json could not be read this time (locked, damaged): the
                // preset may well still be there, so only this switch falls back to the restore.
                presetUnmatched = !AuraFiles.IsUnreadable(AuraCustomPresets.FileName);
            }
            else
            {
                // Null when the preset names none of the attached controllers: the plain restore
                // below brings the board back instead of failing on a stale device path.
                AuraState? applied = ApplyCustomPresetCore(preset, null, restoreOthers: true);
                if (applied != null)
                {
                    return applied;
                }

                presetUnmatched = true;
            }
        }

        // The board counts as on while any single channel still is, so switching one header off
        // does not make the tray claim the whole board went dark.
        bool anyOn = on
            // Each channel comes back to its own last look, not to one colour smeared across the
            // board, and without rewriting what is remembered, which a plain Send would do.
            ? Restore(state, deviceKey, channel, open)
            : Send(AuraState.ModeOff, state, deviceKey, channel, open);

        // An unmatched preset is dropped from the state: the board runs the plain records, and
        // the window must not claim the preset is active (nor warn again on the next switch).
        AuraState next = state with { On = anyOn, CustomPreset = presetUnmatched ? "" : state.CustomPreset };
        next.Save();
        return next;
    }

    /// <summary>
    /// Puts every channel back to the effect and colour it was last set to, falling back to the
    /// board-wide state for channels that have never been set on their own. Reads the record
    /// rather than writing it, so switching off and on again cannot flatten it.
    /// </summary>
    /// <returns>Whether any channel on the machine is on afterwards.</returns>
    internal static bool Restore(AuraState state, string? deviceKey, int channel, List<AuraDevice>? open)
    {
        List<AuraDevice> devices = open ?? AuraDevice.DiscoverAll();

        try
        {
            List<(string, int)> switched = ApplyMix(devices, deviceKey, channel, state, look: null);
            AuraChannelStates.SetPower(switched, on: true, BoardWide(state), Attached(devices));

            // Something was just switched on, so the board is lit without having to re-read.
            return switched.Count > 0;
        }
        finally
        {
            if (open == null)
            {
                Close(devices);
            }
        }
    }

    /// <summary>The lighting the board as a whole is set to, for channels that have no own record.</summary>
    internal static ChannelLighting BoardWide(AuraState state) =>
        new(state.Mode, state.Red, state.Green, state.Blue);

    /// <summary>A channel's own brightness, or the board-wide one while it has none of its own.</summary>
    internal static byte Brightness(ChannelLighting? look, AuraState state) =>
        look is { Brightness: not 0 } own ? own.Brightness : state.Brightness;

    /// <summary>One header of a controller as the engine sharing sees it.</summary>
    /// <param name="Channel">The channel index.</param>
    /// <param name="Chosen">The caller named this channel.</param>
    /// <param name="Record">What the channel was last set to, or null when it never was.</param>
    internal readonly record struct EngineChannel(int Channel, bool Chosen, ChannelLighting? Record);

    /// <summary>What goes out to one controller, and the records that have to follow it.</summary>
    internal sealed record EngineShare(List<ChannelLook> Looks, List<(int Channel, ChannelLighting Look)> Records);

    /// <summary>
    /// The controller has one engine for the firmware-generated modes: a second channel of the
    /// same burst in a different one would be sent after the chosen channel and win, so the choice
    /// would silently be lost. The first chosen channel (lowest index) on one of those modes
    /// therefore decides, and every other channel of the burst on a firmware mode takes it.
    /// </summary>
    /// <param name="spreadToAll">
    /// A mode was picked: the channels that are on a colour mode, switched off or without a record
    /// follow too. A dark channel stays dark but its record carries the mode; a channel with no
    /// record gets a look from <paramref name="boardWide"/>, the one place channels the user never
    /// set are written, since the hardware runs the engine on them anyway. Off, only the channels
    /// already on a firmware mode follow (a preset, a replay, a brightness change).
    /// </param>
    /// <returns>The looks to send and the records of every channel whose mode was changed.</returns>
    internal static EngineShare ShareEngine(IReadOnlyList<EngineChannel> channels, IReadOnlyList<ChannelLook> looks,
        bool spreadToAll, ChannelLighting boardWide, byte boardBrightness)
    {
        var sent = looks.ToList();
        var records = new List<(int Channel, ChannelLighting Look)>();
        var chosen = channels.Where(c => c.Chosen).Select(c => c.Channel).ToHashSet();

        int engine = -1;
        for (int i = 0; i < sent.Count; i++)
        {
            if (chosen.Contains(sent[i].Channel) && AuraPresets.IsFirmwareMode(sent[i].Mode) &&
                (engine < 0 || sent[i].Channel < sent[engine].Channel))
            {
                engine = i;
            }
        }

        if (engine < 0)
        {
            return new EngineShare(sent, records);
        }

        byte engineMode = sent[engine].Mode;

        for (int i = 0; i < sent.Count; i++)
        {
            ChannelLook current = sent[i];
            if (current.Mode == engineMode || (!spreadToAll && !AuraPresets.IsFirmwareMode(current.Mode)))
            {
                continue;
            }

            // A dark channel is not lit by the engine, but its record still carries the mode so
            // switching it back on joins the others.
            if (current.Mode != AuraState.ModeOff)
            {
                sent[i] = current with { Mode = engineMode };
            }

            ChannelLighting? own = channels.FirstOrDefault(c => c.Channel == current.Channel).Record;
            records.Add((current.Channel, (own ?? boardWide) with { Mode = engineMode }));
        }

        if (spreadToAll)
        {
            foreach (EngineChannel channel in channels)
            {
                if (channel.Record != null || sent.Any(l => l.Channel == channel.Channel))
                {
                    continue;
                }

                (byte red, byte green, byte blue) =
                    AuraState.Dim(boardWide.Red, boardWide.Green, boardWide.Blue, boardBrightness);
                sent.Add(new ChannelLook(channel.Channel, engineMode, red, green, blue));
                records.Add((channel.Channel, boardWide with { Mode = engineMode }));
            }
        }

        return new EngineShare(sent, records);
    }

    /// <summary>What <see cref="MixDevice"/> works out for one controller.</summary>
    internal sealed record DeviceMix(List<ChannelLook> Looks, List<int> Named,
        List<(int Channel, ChannelLighting Look)> Records);

    /// <summary>
    /// The pure half of <see cref="ApplyMix"/> for one controller: the looks to send, the channels
    /// that were named, and the records that follow from sharing the firmware engine. No hardware,
    /// no files, so the review build can run fixed cases against it.
    /// </summary>
    internal static DeviceMix MixDevice(IReadOnlyList<int> channels, Func<int, ChannelLighting?> recordOf,
        int channel, AuraState state, ChannelLighting? look, byte? brightness, bool keepPower)
    {
        var looks = new List<ChannelLook>();
        var named = new List<int>();
        var infos = new List<EngineChannel>();

        foreach (int index in channels)
        {
            ChannelLighting? own = recordOf(index);
            bool chosen = channel < 0 || index == channel;
            infos.Add(new EngineChannel(index, chosen, own));

            ChannelLighting? apply = chosen ? look ?? own ?? BoardWide(state) : own;
            if (apply == null)
            {
                continue;
            }

            // A new effect or colour carries no brightness, so the one this channel was given
            // keeps applying: the same rule the stored record follows.
            (byte red, byte green, byte blue) = AuraState.Dim(apply.Red, apply.Green, apply.Blue,
                chosen && brightness.HasValue ? brightness.Value : Brightness(apply.Brightness != 0 ? apply : own, state));

            // A named channel takes the mode it was given, even when its record says it was
            // off: being named is what switches it back on. An untouched one keeps its own
            // state, off included. A caller that only changes how bright a channel is
            // (keepPower) is not asking for it to come on, so there the record decides for
            // named channels too.
            byte mode = (chosen && !keepPower) || apply.On ? apply.Mode : AuraState.ModeOff;
            looks.Add(new ChannelLook(index, mode, red, green, blue));

            if (chosen)
            {
                named.Add(index);
            }
        }

        // Picking a firmware mode switches the whole controller to it; anything else only keeps
        // the firmware channels in line with each other.
        EngineShare shared = ShareEngine(infos, looks, spreadToAll: look != null, BoardWide(state),
            Brightness(null, state));
        return new DeviceMix(shared.Looks, named, shared.Records);
    }

    /// <summary>
    /// Writes a controller's channels in one go: the channels the caller named get
    /// <paramref name="look"/> (or their own record, when it is null) and every other channel
    /// of the same controller is written again exactly as it already stands.
    /// </summary>
    /// <remarks>
    /// Re-asserting the untouched channels is what makes a mix survive. The controller applies a
    /// new effect across its channels unless every one of them is named in the same burst, which
    /// is why a static header next to an animated one would end up running the same effect as its
    /// neighbour. Channels that have never been set on their own are left alone, since there
    /// is nothing to re-assert and guessing would overwrite the BIOS lighting: except when a
    /// firmware mode is picked, which the hardware runs on every channel anyway
    /// (<see cref="ShareEngine"/>).
    /// </remarks>
    /// <param name="keepPower">
    /// Named channels keep the power their record has instead of being switched on by the naming.
    /// Only the brightness path sets it: a dimmer must never light a header the user switched off.
    /// </param>
    /// <returns>The channels that were named, for the caller to record.</returns>
    internal static List<(string DeviceKey, int Channel)> ApplyMix(List<AuraDevice> devices, string? deviceKey,
        int channel, AuraState state, ChannelLighting? look, byte? brightness = null, bool keepPower = false,
        Func<AuraDevice, bool>? only = null)
    {
        List<AuraDevice> targets = ResolveDevices(devices, deviceKey);
        if (only != null)
        {
            targets = targets.FindAll(device => only(device));
        }

        // Read once, then indexed per channel, rather than re-parsing the whole file for every
        // single channel.
        Dictionary<string, ChannelLighting> remembered = AuraChannelStates.All();
        var named = new List<(string, int)>();
        var unified = new List<(string, int, ChannelLighting)>();
        IOException? failure = null;
        bool delivered = false;

        foreach (AuraDevice device in targets)
        {
            DeviceMix mix = MixDevice(device.Channels.Select(c => c.Index).ToList(),
                index => AuraChannelStates.Get(remembered, device.Key, index), channel, state, look, brightness,
                keepPower);
            List<ChannelLook> looks = mix.Looks;
            var deviceNamed = mix.Named.Select(index => (device.Key, index)).ToList();
            unified.AddRange(mix.Records.Select(r => (device.Key, r.Channel, r.Look)));

            try
            {
                // Every channel of this controller in one burst: sending them one at a time
                // would leave the onboard zone lit and settled a dozen reports before the last
                // header caught up, which reads as the board coming on in stages.
                device.Apply(looks);
                named.AddRange(deviceNamed);
                delivered = true;
            }
            catch (IOException ex)
            {
                // One controller dropping a report must not undo what every other controller in
                // this mix already received, and must not leave this device's own channels
                // unrecorded either: the write and the record are the same burst, so part of what
                // was named here may well have reached the hardware before it gave up.
                AuraLog.Error($"Apply: {device.Name} ({looks.Count} channel(s))", ex);
                failure = ex;
                named.AddRange(deviceNamed);
            }
        }

        // Whether anything actually got through, which is not the same question as whether any
        // channel was named: the naming above happens either way, so counting names would call
        // a controller that failed on every single report a success and quietly save the state the
        // user asked for over the one the board is really in.
        if (failure != null && !delivered)
        {
            throw failure;
        }

        // Only now: a switch reported as failed must not replace what the channels had.
        if (unified.Count > 0)
        {
            AuraChannelStates.Remember(unified, Attached(devices));
        }

        return named;
    }

    /// <summary>
    /// Whether one controller counts as on, the way the window shows it: any of its channels whose
    /// record is on, or without a record while the board is. The board-wide flag alone stays true
    /// as long as any other controller is lit, which would make a toggle aimed at a dark controller
    /// switch it off again and never on. An unlisted controller falls back to the board-wide flag,
    /// and the switch that follows reports why it cannot be reached.
    /// </summary>
    internal static bool ControllerIsOn(string deviceKey, List<AuraDeviceSummary> listed)
    {
        AuraDeviceSummary? summary = listed.Find(d => d.Key == deviceKey);
        AuraState state = AuraState.Load();

        if (summary == null)
        {
            return state.On;
        }

        Dictionary<string, ChannelLighting> remembered = AuraChannelStates.All();

        foreach (AuraChannel own in summary.Channels)
        {
            if (AuraChannelStates.Get(remembered, deviceKey, own.Index)?.On ?? state.On)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>One controller by key, or every controller when none is named. Shared by every
    /// caller that resolves "-device" against an already-open device list.</summary>
    internal static List<AuraDevice> ResolveDevices(List<AuraDevice> devices, string? deviceKey)
    {
        List<AuraDevice> targets = string.IsNullOrEmpty(deviceKey)
            ? devices
            : devices.FindAll(device => device.Key == deviceKey);

        if (targets.Count == 0)
        {
            // The selected controller was unplugged since the window last saw it.
            throw new AuraNotFoundException(Strings.ErrorControllerNotFound, 3);
        }

        return targets;
    }

    /// <summary>
    /// The keys of the controllers found this run, handed to the channel records so an attached
    /// controller's look is never aged out.
    /// </summary>
    internal static string[] Attached(List<AuraDevice> devices)
    {
        IEnumerable<string> keys = devices.Select(d => d.Key);

        // A controller that was busy or unreachable in this sweep is still attached: its
        // remembered channels must not age out just because it did not answer this once.
        return (devices is AuraDevice.DiscoveredDevices discovered ? keys.Concat(discovered.PresentPaths) : keys)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static void Close(List<AuraDevice> devices)
    {
        foreach (AuraDevice device in devices)
        {
            device.Dispose();
        }
    }

    /// <summary>
    /// Whether at least one channel of the controllers already open is on. A channel with no
    /// record has never been switched on its own, which means it is following the board, and
    /// <paramref name="boardOn"/> says whether that is on.
    /// </summary>
    internal static bool AnyChannelOn(List<AuraDevice> devices, bool boardOn)
    {
        Dictionary<string, ChannelLighting> remembered = AuraChannelStates.All();

        foreach (AuraDevice device in devices)
        {
            foreach (AuraChannel channel in device.Channels)
            {
                if (AuraChannelStates.Get(remembered, device.Key, channel.Index)?.On ?? boardOn)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Switches to a lighting effect and remembers it as the state to restore.</summary>
    public static AuraState ApplyPreset(AuraPreset preset, Color? colour = null, string? deviceKey = null,
        int channel = -1) => ApplyPreset(preset, colour, deviceKey, channel, null);

    /// <param name="open">Controllers the caller already discovered and disposes itself; null discovers here.</param>
    internal static AuraState ApplyPreset(AuraPreset preset, Color? colour, string? deviceKey, int channel,
        List<AuraDevice>? open)
    {
        using IDisposable guard = AuraFiles.HardwareLock();

        AuraState state = AuraState.Load();
        bool wholeBoard = string.IsNullOrEmpty(deviceKey) && channel < 0;

        byte red = colour?.R ?? state.Red;
        byte green = colour?.G ?? state.Green;
        byte blue = colour?.B ?? state.Blue;

        Send(preset.Mode, state with { Red = red, Green = green, Blue = blue }, deviceKey, channel, open);

        // Mode and colour only move into the board-wide record when the whole board was the
        // target: a single channel or controller picking its own effect must not silently
        // become what every other, untouched channel falls back to the next time nothing else
        // names them (BoardWide(state) is exactly that fallback).
        AuraState next = wholeBoard
            ? state with { On = true, Mode = preset.Mode, Red = red, Green = green, Blue = blue, CustomPreset = "" }
            : state with { On = true, CustomPreset = "" };

        next.Save();
        return next;
    }

    /// <summary>
    /// Changes the brightness and re-sends the running effect so it takes hold at once.
    /// </summary>
    /// <param name="deviceKey">
    /// One controller, or null for the whole board, which is the only option on the command
    /// line, and also what clears any brightness a single channel was given of its own.
    /// </param>
    /// <param name="channel">One channel of that controller, or -1 for all of them.</param>
    /// <remarks>
    /// The controller has no brightness register: this scales the colour that the effect
    /// command carries. Effects the firmware colours itself (the spectrum and rainbow modes)
    /// therefore cannot be dimmed at all, and the window hides the slider for them.
    /// </remarks>
    public static AuraState SetBrightness(byte percent, string? deviceKey = null, int channel = -1) =>
        SetBrightness(percent, deviceKey, channel, null);

    /// <param name="open">Controllers the caller already discovered and disposes itself; null discovers here.</param>
    internal static AuraState SetBrightness(byte percent, string? deviceKey, int channel, List<AuraDevice>? open)
    {
        using IDisposable guard = AuraFiles.HardwareLock();

        percent = Math.Clamp(percent, AuraState.MinBrightness, AuraState.MaxBrightness);

        AuraState state = AuraState.Load();
        // Same formula ApplyPreset uses for the same concept: every real caller currently only
        // ever pairs an empty deviceKey with channel < 0, but the check should say so itself
        // rather than assume it.
        bool wholeBoard = string.IsNullOrEmpty(deviceKey) && channel < 0;

        // The board-wide value is the one every channel without a brightness of its own follows.
        if (wholeBoard)
        {
            state = state with { Brightness = percent };
        }

        List<AuraDevice> devices = open ?? AuraDevice.DiscoverAll();

        try
        {
            // Only a preset that names something attached: one whose controller moved to another
            // port has nothing to apply, and the board is then dimmed from its plain records.
            if (wholeBoard && state.On && state.CustomPreset.Length > 0 &&
                AuraCustomPresets.Load().Find(p => p.Name == state.CustomPreset) is CustomPreset preset &&
                devices.Any(d => d.Channels.Any(c => ResolveEntry(preset.Entries, d.Key, c.Index) != null)))
            {
                // The whole-board slider is a blunt "every channel to this value" control: a preset
                // entry's own baked-in brightness must not survive it, or dragging "all" would visibly
                // do nothing to whichever channels the preset happens to dim on its own.
                return ApplyCustomPresetCore(preset, percent, restoreOthers: false, devices, state)!;
            }

            // The new value goes to the named channels as an override of what their records say, and
            // is written into the records only once the controller has taken it: a brightness the
            // board never received must not be what the window shows afterwards. Setting it
            // board-wide hands the channels back to the board-wide value instead of leaving each one
            // pinned to what it was given individually.
            if (state.On)
            {
                ApplyMix(devices, deviceKey, channel, state, look: null, brightness: percent, keepPower: true);
            }

            AuraChannelStates.SetBrightness(Channels(devices, deviceKey, channel), wholeBoard ? (byte)0 : percent,
                BoardWide(state) with { On = state.On }, Attached(devices));
        }
        finally
        {
            if (open == null)
            {
                Close(devices);
            }
        }

        state.Save();
        return state;
    }

    /// <summary>Every channel the caller named, as the pairs the stored records are keyed by.</summary>
    internal static List<(string DeviceKey, int Channel)> Channels(List<AuraDevice> devices, string? deviceKey,
        int channel)
    {
        List<AuraDevice> targets = ResolveDevices(devices, deviceKey);
        var named = new List<(string, int)>();

        foreach (AuraDevice device in targets)
        {
            foreach (AuraChannel affected in device.Channels)
            {
                if (channel < 0 || affected.Index == channel)
                {
                    named.Add((device.Key, affected.Index));
                }
            }
        }

        return named;
    }

    /// <summary>
    /// The entry of a preset that decides one channel: one written for that channel wins over one
    /// that covers the whole controller, and between two of the same kind the later one wins. The
    /// preview and the real apply both read it from here, so the editor shows what Save sends.
    /// </summary>
    internal static CustomPresetEntry? ResolveEntry(List<CustomPresetEntry> entries, string deviceKey, int channel) =>
        entries.FindLast(e => e.DeviceKey == deviceKey && e.Channel == channel) ??
        entries.FindLast(e => e.DeviceKey == deviceKey && e.Channel < 0);

    /// <summary>
    /// Splits the attached controllers into those a preset names and those it leaves out. A
    /// controller's key is its device path, which changes when the header lands on another port,
    /// so a preset can name none of the controllers that are there.
    /// </summary>
    internal static (List<string> Named, List<string> Left) SplitControllers(
        CustomPreset preset, IEnumerable<string> attached)
    {
        var named = new List<string>();
        var left = new List<string>();

        foreach (string key in attached)
        {
            (preset.Entries.Exists(e => e.DeviceKey == key) ? named : left).Add(key);
        }

        return (named, left);
    }

    /// <summary>
    /// Applies a named bundle of per-device effects. The remembered state mirrors the first
    /// entry that is not off, which is what the button and the effect list show while the preset is active.
    /// </summary>
    public static AuraState ApplyCustomPreset(CustomPreset preset) =>
        ApplyCustomPresetCore(preset, null, restoreOthers: false)!;

    /// <summary>What <see cref="ApplyCustomPreset"/>, the switch and the brightness slider share.</summary>
    /// <param name="brightnessOverride">
    /// Set only by the whole-board brightness slider: every channel the preset touches takes
    /// this value regardless of what the preset entry or the channel's own record says, since
    /// "all channels to this brightness" would otherwise visibly do nothing to a channel the
    /// preset dims on its own. Null for every other caller, where each entry's own brightness,
    /// or the channel's own record when the entry carries none, keeps applying.
    /// </param>
    /// <param name="open">Controllers the caller already discovered and disposes itself; null discovers here.</param>
    /// <param name="current">The state to build on when the caller changed it without saving; null loads it.</param>
    /// <param name="restoreOthers">
    /// Switching the board on: the controllers the preset does not name come back to their own
    /// records too, and a preset that names none of the attached ones gives null instead of
    /// throwing, so the caller can restore everything.
    /// </param>
    private static AuraState? ApplyCustomPresetCore(CustomPreset preset, byte? brightnessOverride, bool restoreOthers,
        List<AuraDevice>? open = null, AuraState? current = null)
    {
        if (preset.Entries.Count == 0)
        {
            throw new AuraNotFoundException(Strings.ErrorControllerNotFound, 3);
        }

        using IDisposable guard = AuraFiles.HardwareLock();

        AuraState state = current ?? AuraState.Load();
        List<AuraDevice> devices = open ?? AuraDevice.DiscoverAll();
        var applied = new List<(string DeviceKey, int Channel, ChannelLighting Look)>();
        var named = new HashSet<(string DeviceKey, int Channel)>();
        IOException? failure = null;
        bool delivered = false;

        // Every entry and every gap-filled channel lands here first, then each controller gets
        // one Apply() call for its whole mix: one call per channel would leave the onboard
        // zone lit and settled a dozen reports before the last header caught up.
        var perDevice = new Dictionary<string, List<ChannelLook>>();

        void AddLook(string deviceKey, int channelIndex, byte mode, byte red, byte green, byte blue)
        {
            if (!perDevice.TryGetValue(deviceKey, out List<ChannelLook>? looks))
            {
                looks = new List<ChannelLook>();
                perDevice[deviceKey] = looks;
            }

            looks.Add(new ChannelLook(channelIndex, mode, red, green, blue));
        }

        try
        {
            Dictionary<string, ChannelLighting> remembered = AuraChannelStates.All();

            foreach (AuraDevice device in devices)
            {
                foreach (AuraChannel affected in device.Channels)
                {
                    if (ResolveEntry(preset.Entries, device.Key, affected.Index) is not CustomPresetEntry entry)
                    {
                        continue;
                    }

                    // A brightness override means "forget every per-channel brightness", so it is
                    // recorded as 0 (follow the board) rather than the transient override value:
                    // the same "0 means follow the board" rule channel-state.json follows everywhere
                    // else.
                    // Dimming is not switching: a channel that was turned off on its own while the
                    // preset runs stays off.
                    ChannelLighting? record = AuraChannelStates.Get(remembered, device.Key, affected.Index);
                    bool lit = !brightnessOverride.HasValue || record is not { On: false };

                    // An entry that keeps its channel dark is recorded as off with the look the
                    // channel had, so switching it back on has something to return to.
                    ChannelLighting look = entry.Mode == AuraState.ModeOff
                        ? (record ?? BoardWide(state)) with { On = false }
                        : new ChannelLighting(entry.Mode, entry.Red, entry.Green, entry.Blue, On: lit);
                    look = look with { Brightness = brightnessOverride.HasValue ? (byte)0 : entry.Brightness };

                    // Each channel is dimmed to its own brightness: a preset carries an effect and
                    // a colour, not a brightness, so what the channel was given keeps applying.
                    // The preset's own brightness for that channel, or (when it carries none)
                    // whatever the channel is already dimmed to.
                    byte percent = brightnessOverride ?? (entry.Brightness != 0
                        ? entry.Brightness
                        : Brightness(record, state));

                    (byte red, byte green, byte blue) =
                        AuraState.Dim(entry.Red, entry.Green, entry.Blue, percent);

                    AddLook(device.Key, affected.Index, lit ? entry.Mode : AuraState.ModeOff, red, green, blue);
                    applied.Add((device.Key, affected.Index, look));
                    named.Add((device.Key, affected.Index));
                }
            }

            // A preset only has to name the channels its own look applies to: the controller
            // still applies an effect across every channel of a controller in one burst unless
            // the whole mix arrives together, so anything left out on a
            // controller the preset touches is re-asserted from its own record here, the same
            // rule ApplyMix enforces for the plain switch path.
            //
            // A brightness override additionally reaches every OTHER controller too, named by
            // the preset or not: "all channels to this brightness" has to mean literally every
            // channel, matching what the plain (non-preset) whole-board slider already does via
            // AuraChannelStates.SetBrightness. Without this, a channel the preset does not
            // mention (on the same controller or a second one entirely) would keep whatever
            // brightness it already had while everything the preset does name jumped to the new
            // value, and the slider would look as if it did nothing.
            var gapFillDevices = brightnessOverride.HasValue
                ? devices
                : devices.FindAll(d => named.Any(n => n.DeviceKey == d.Key));

            foreach (AuraDevice device in gapFillDevices)
            {
                foreach (AuraChannel channel in device.Channels)
                {
                    if (named.Contains((device.Key, channel.Index)) ||
                        AuraChannelStates.Get(remembered, device.Key, channel.Index) is not ChannelLighting own)
                    {
                        continue;
                    }

                    byte percent = brightnessOverride ?? Brightness(own, state);
                    (byte red, byte green, byte blue) = AuraState.Dim(own.Red, own.Green, own.Blue, percent);
                    AddLook(device.Key, channel.Index, own.On ? own.Mode : AuraState.ModeOff, red, green, blue);

                    if (brightnessOverride.HasValue)
                    {
                        // Recorded like the named channels: 0 means follow the board from here
                        // on, so the record does not diverge from what the hardware was just
                        // sent.
                        applied.Add((device.Key, channel.Index, own with { Brightness = 0 }));
                    }
                }
            }

            foreach (AuraDevice device in devices)
            {
                if (!perDevice.TryGetValue(device.Key, out List<ChannelLook>? looks))
                {
                    continue;
                }

                // One engine for the firmware-generated modes per controller, same rule as
                // ApplyMix: within one controller the first entry (lowest channel index) that
                // carries one of those modes decides, and every other channel of the burst that is
                // on a firmware mode of its own takes it: the later of two such entries would
                // otherwise win on the board while the first one's record claims otherwise. Colour
                // entries stay as they are, and the records follow what is sent.
                var infos = device.Channels.Select(c => new EngineChannel(c.Index,
                    named.Contains((device.Key, c.Index)),
                    applied.FindLast(a => a.DeviceKey == device.Key && a.Channel == c.Index).Look ??
                        AuraChannelStates.Get(remembered, device.Key, c.Index))).ToList();
                EngineShare shared = ShareEngine(infos, looks, spreadToAll: false, BoardWide(state),
                    Brightness(null, state));
                looks = shared.Looks;

                foreach ((int index, ChannelLighting follow) in shared.Records)
                {
                    bool recorded = false;
                    for (int r = 0; r < applied.Count; r++)
                    {
                        if (applied[r].DeviceKey == device.Key && applied[r].Channel == index)
                        {
                            applied[r] = (device.Key, index, applied[r].Look with { Mode = follow.Mode });
                            recorded = true;
                        }
                    }

                    if (!recorded)
                    {
                        applied.Add((device.Key, index, follow));
                    }
                }

                try
                {
                    // Every channel of this controller in one burst, same as ApplyMix, and the
                    // same reasoning for catching per device: one controller dropping a report
                    // must not undo what every other controller in this preset already received.
                    device.Apply(looks);
                    delivered = true;
                }
                catch (IOException ex)
                {
                    AuraLog.Error($"Apply: {device.Name} ({looks.Count} channel(s))", ex);
                    failure = ex;
                }
            }

            // Controllers the preset leaves out would stay dark after the board was off.
            if (restoreOthers && !brightnessOverride.HasValue && applied.Count > 0)
            {
                List<string> left = SplitControllers(preset, devices.Select(d => d.Key)).Left;

                if (left.Count > 0)
                {
                    try
                    {
                        List<(string, int)> switched = ApplyMix(devices, null, -1, state, look: null,
                            only: device => left.Contains(device.Key));
                        AuraChannelStates.SetPower(switched, on: true, BoardWide(state), Attached(devices));
                    }
                    catch (IOException ex)
                    {
                        AuraLog.Error("Restore of controllers outside the preset", ex);
                    }
                }
            }
        }
        finally
        {
            if (open == null)
            {
                Close(devices);
            }
        }

        // Whether anything actually got through, not the same question as whether any channel
        // was named: see ApplyMix for why this has to be its own check.
        if (failure != null && !delivered)
        {
            throw failure;
        }

        if (applied.Count == 0)
        {
            // Every controller the preset names has gone, although others are attached (none at
            // all has already thrown above). A controller's key is its device path, which can
            // change when the header lands on another port, so the preset needs saving again and
            // no amount of waiting at logon will fix that.
            AuraLog.Warn("A custom preset names no attached controller, re-save it in the window.");

            if (restoreOthers)
            {
                return null;
            }

            throw new AuraNotFoundException(Strings.ErrorControllerNotFound, 3, worthRetrying: false);
        }

        // A preset sets each channel individually, so each one remembers its own look: written
        // in one pass instead of once per entry. A brightness override's 0 means "follow the
        // board" and has to land as written, not be read back as "unset" and swapped for the
        // channel's previous value, which would make the whole-board slider do nothing.
        AuraChannelStates.Remember(applied, Attached(devices), keepBrightness: !brightnessOverride.HasValue);

        // A preset that keeps every channel dark leaves the board's own look for later.
        CustomPresetEntry? first = preset.Entries.Find(e => e.Mode != AuraState.ModeOff);
        AuraState next = state with
        {
            On = true,
            Mode = first?.Mode ?? state.Mode,
            Red = first?.Red ?? state.Red,
            Green = first?.Green ?? state.Green,
            Blue = first?.Blue ?? state.Blue,
            CustomPreset = preset.Name,
        };

        next.Save();
        return next;
    }

    /// <returns>Whether any channel on the machine is on afterwards.</returns>
    internal static bool Send(byte mode, AuraState state, string? deviceKey, int channel,
        List<AuraDevice>? open = null)
    {
        List<AuraDevice> devices = open ?? AuraDevice.DiscoverAll();

        try
        {
            // The colour is recorded as chosen rather than as dimmed, so that picking one channel
            // in the window shows the colour that was set for it.
            var look = new ChannelLighting(mode, state.Red, state.Green, state.Blue, On: mode != AuraState.ModeOff);
            List<(string, int)> switched = ApplyMix(devices, deviceKey, channel, state, look);

            if (mode == AuraState.ModeOff)
            {
                // Switching off only clears the power flag: the effect and colour stay on record
                // so that switching back on has its own look to return to. A channel with no
                // record yet keeps the board's current look rather than a made-up one.
                AuraChannelStates.SetPower(switched, on: false, BoardWide(state), Attached(devices));
            }
            else
            {
                AuraChannelStates.Remember(switched, look, Attached(devices));
            }

            return AnyChannelOn(devices, state.On);
        }
        finally
        {
            if (open == null)
            {
                Close(devices);
            }
        }
    }

    /// <summary>
    /// Lights one channel white at full brightness and takes every other channel on the board
    /// (every controller, not just the one the channel belongs to) to a static black. One lit
    /// header against an otherwise dark board leaves nothing to work out.
    /// <para>
    /// Black here means the static mode carrying the colour 0,0,0, which is what the brightness
    /// model already produces for a channel set to black: the controller has no brightness of its
    /// own, colours are scaled before they are sent. Mode off is not used: on boards whose headers
    /// share one bus, an off neighbour can still catch stray colour. A static black holds the
    /// channel dark. If a board ever does show a glow on a neighbour, the answer is a faint white
    /// on the others, not a blink, because toggling a channel in a loop runs into the dynamic-lighting
    /// limit that silently drops the colour command past a certain channel index, so it never
    /// blinks at all.
    /// </para>
    /// Runs until <paramref name="token"/> is cancelled, then puts every channel it touched back
    /// to what <c>channel-state.json</c> already says it should be: nothing is written here, this
    /// only replays what was already on record.
    /// </summary>
    /// <remarks>
    /// Each controller's dark channels and its white one go out in the same burst, not as separate
    /// operations. Sending every black first and the target channel's colour last, as its own later
    /// call, hit the same dropped-command limit on the higher-indexed headers: arriving well
    /// behind a run of other reports is exactly the pattern that trips it.
    /// </remarks>
    public static void Identify(string deviceKey, int channel, CancellationToken token)
    {
        // The controller talks to one caller at a time: the discovery and the lighting burst
        // below each hold the hardware lock, the open-ended wait between them deliberately does not,
        // because a rename popup can stay open for minutes and nothing else may be shut out for that.
        List<AuraDevice> devices;
        using (AuraFiles.HardwareLock())
        {
            devices = AuraDevice.DiscoverAll();
        }

        try
        {
            if (!devices.Exists(d => d.Key == deviceKey))
            {
                // Unplugged since the window last saw it: nothing to light, and no reason to
                // darken the controllers that are still there.
                return;
            }

            // Recorded before each controller is written, not after: a controller that throws
            // half way through its burst has still been changed and has to be put back.
            var touched = new List<AuraDevice>();

            try
            {
                using (AuraFiles.HardwareLock())
                {
                    foreach (AuraDevice device in devices)
                    {
                        var looks = new List<ChannelLook>();

                        foreach (AuraChannel other in device.Channels)
                        {
                            looks.Add(device.Key == deviceKey && other.Index == channel
                                ? new ChannelLook(other.Index, AuraState.ModeStatic, 0xFF, 0xFF, 0xFF)
                                : new ChannelLook(other.Index, AuraState.ModeStatic, 0, 0, 0));
                        }

                        touched.Add(device);
                        device.Apply(looks);
                    }
                }

                token.WaitHandle.WaitOne(Timeout.Infinite);
            }
            finally
            {
                // Even when lighting the target channel itself failed, whatever this did turn dark
                // still needs to go back to its own record: a failure here must not leave a
                // controller stuck dark with channel-state.json still describing it as lit.
                using (AuraFiles.HardwareLock())
                {
                    // Read now, not before the wait: the lock was free all that time, so the
                    // command line or a start action may have changed what the records say.
                    AuraState state = AuraState.Load();
                    Dictionary<string, ChannelLighting> remembered = AuraChannelStates.All();

                    ReplayAll(touched, state, remembered);
                }
            }
        }
        finally
        {
            Close(devices);
        }
    }

    /// <summary>
    /// Shows a preset on the hardware without recording any of it: for the editor's live
    /// preview, where the lighting has to follow every change but nothing is committed until
    /// Save. Channels the preset does not name are held dark, so what is on the board is exactly
    /// what the preset describes.
    /// </summary>
    public static void Preview(CustomPreset preset)
    {
        using IDisposable guard = AuraFiles.HardwareLock();

        var devices = AuraDevice.DiscoverAll();

        try
        {
            AuraState state = AuraState.Load();
            IOException? failure = null;

            foreach (AuraDevice device in devices)
            {
                var looks = new List<ChannelLook>();

                foreach (AuraChannel channel in device.Channels)
                {
                    CustomPresetEntry? entry = ResolveEntry(preset.Entries, device.Key, channel.Index);

                    if (entry == null)
                    {
                        looks.Add(new ChannelLook(channel.Index, AuraState.ModeOff, 0, 0, 0));
                        continue;
                    }

                    (byte red, byte green, byte blue) = AuraState.Dim(entry.Red, entry.Green, entry.Blue,
                        entry.Brightness != 0 ? entry.Brightness : state.Brightness);
                    looks.Add(new ChannelLook(channel.Index, entry.Mode, red, green, blue));
                }

                // Shown the way Save would apply it: one firmware engine per controller, the
                // lowest channel on one of those modes decides.
                var infos = device.Channels.Select(c => new EngineChannel(c.Index, true, null)).ToList();

                try
                {
                    device.Apply(ShareEngine(infos, looks, spreadToAll: false, BoardWide(state), Brightness(null, state)).Looks);
                }
                catch (IOException ex)
                {
                    // The other controllers still follow the preview.
                    AuraLog.Error($"Preview: {device.Name}", ex);
                    failure ??= ex;
                }
            }

            if (failure != null)
            {
                ExceptionDispatchInfo.Throw(failure);
            }
        }
        finally
        {
            Close(devices);
        }
    }

    /// <summary>
    /// Puts every channel back to what the stored records already say it should be, undoing a
    /// preview without writing anything of its own.
    /// </summary>
    public static void RestoreFromRecords()
    {
        using IDisposable guard = AuraFiles.HardwareLock();

        var devices = AuraDevice.DiscoverAll();

        try
        {
            AuraState state = AuraState.Load();
            Dictionary<string, ChannelLighting> remembered = AuraChannelStates.All();
            ReplayAll(devices, state, remembered);
        }
        finally
        {
            Close(devices);
        }
    }

    /// <summary>
    /// Replays every controller even when one of them drops a report, so a single failing device
    /// cannot leave the others dark or still showing a preview. The first failure is rethrown once
    /// all of them had their turn.
    /// </summary>
    internal static void ReplayAll(IEnumerable<AuraDevice> devices, AuraState state,
        Dictionary<string, ChannelLighting> remembered)
    {
        IOException? failure = null;

        foreach (AuraDevice device in devices)
        {
            try
            {
                Replay(device, state, remembered);
            }
            catch (IOException ex)
            {
                AuraLog.Error($"Replay: {device.Name}", ex);
                failure ??= ex;
            }
        }

        if (failure != null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
    }

    /// <summary>Re-sends every channel of one controller exactly as the records describe it.</summary>
    private static void Replay(AuraDevice device, AuraState state,
        Dictionary<string, ChannelLighting> remembered)
    {
        var looks = new List<ChannelLook>();

        foreach (AuraChannel affected in device.Channels)
        {
            ChannelLighting look = AuraChannelStates.Get(remembered, device.Key, affected.Index) ??
                BoardWide(state) with { On = state.On };
            (byte red, byte green, byte blue) =
                AuraState.Dim(look.Red, look.Green, look.Blue, Brightness(look, state));
            looks.Add(new ChannelLook(affected.Index, look.On ? look.Mode : AuraState.ModeOff, red, green, blue));
        }

        // Records written before the engine was shared can disagree; the board runs one.
        var infos = device.Channels.Select(c => new EngineChannel(c.Index, true,
            AuraChannelStates.Get(remembered, device.Key, c.Index))).ToList();
        device.Apply(ShareEngine(infos, looks, spreadToAll: false, BoardWide(state), Brightness(null, state)).Looks);
    }

    private static bool _consoleAttached;
}
