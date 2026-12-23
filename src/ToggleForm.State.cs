using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;

namespace AuraToggle;

/// <summary>
/// How the window keeps its picture of the lighting in step with the files on disk. The command
/// line (the two shipped shortcuts, a script, a scheduled task) switches the board without the
/// window being told, so nothing here trusts the copy held in <c>_state</c> for a decision.
/// </summary>
internal sealed partial class ToggleForm
{
    private System.Threading.Tasks.Task? _stateWrite;

    /// <summary>
    /// A data file read once and read again only when it changes on disk. The command line and
    /// other windows write these files too, so the file's own stamp and length decide, not an
    /// event of this window.
    /// </summary>
    private sealed class FileCache<T>
    {
        private readonly string _name;
        private readonly Func<T> _load;
        private T? _value;
        private DateTime _stamp;
        private long _length = -2;
        private uint _hash;

        // A file over the read ceiling is not hashed; the stamp and length alone decide for it.
        private const long HashLimit = AuraFiles.MaxPresetFileBytes;

        public FileCache(string name, Func<T> load)
        {
            _name = name;
            _load = load;
        }

        public T Get()
        {
            var file = new FileInfo(AuraFiles.PathTo(_name));
            DateTime stamp = file.Exists ? file.LastWriteTimeUtc : DateTime.MinValue;
            long length = file.Exists ? file.Length : -1;

            // The stamp follows the system clock tick, so two writes of the same length within
            // one tick look alike; the content hash tells them apart.
            uint hash = length is >= 0 and <= HashLimit ? HashOf(file.FullName) : 0;

            // Stamped before the read: a write landing in between leaves a stale stamp, which
            // only costs one more read next time.
            if (_length != length || _stamp != stamp || _hash != hash)
            {
                _value = _load();
                _stamp = stamp;
                _length = length;
                _hash = hash;
            }

            return _value!;
        }

        /// <summary>FNV-1a over the file's bytes; 0 when the file cannot be read right now.</summary>
        private static uint HashOf(string path)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                uint hash = 2166136261;
                int next;
                while ((next = stream.ReadByte()) >= 0)
                {
                    hash = (hash ^ (uint)next) * 16777619;
                }

                return hash;
            }
            catch (Exception ex) when (AuraFiles.IsExpected(ex))
            {
                return 0;
            }
        }
    }

    private readonly FileCache<List<CustomPreset>> _customPresets = new(AuraCustomPresets.FileName, AuraCustomPresets.Load);
    private readonly FileCache<Dictionary<string, ChannelLighting>> _channelStates =
        new(AuraChannelStates.FileName, AuraChannelStates.All);

    /// <summary>
    /// <see cref="Displayed"/> worked out from the given state and records instead of the cached
    /// ones. <paramref name="remembered"/> only matters when a controller or channel is named.
    /// <paramref name="devices"/> is passed in so a worker thread works on a snapshot taken on the
    /// UI thread instead of reading the field.
    /// </summary>
    private static (byte Mode, Color Colour, bool On, byte Brightness) DisplayedFor(
        AuraState state, Dictionary<string, ChannelLighting> remembered, List<AuraDeviceSummary> devices,
        string? deviceKey, int channel)
    {
        var board = (state.Mode, Color.FromArgb(state.Red, state.Green, state.Blue), state.On, state.Brightness);

        if (deviceKey == null)
        {
            return board;
        }

        if (channel >= 0)
        {
            return AuraChannelStates.Get(remembered, deviceKey, channel) is ChannelLighting one
                ? Look(one, state)
                : board;
        }

        // A whole controller counts as on while any of its channels is, and shows the look of
        // the first channel that has one of its own.
        ChannelLighting? first = null;
        var anyOn = false;

        foreach (AuraChannel own in devices.Find(d => d.Key == deviceKey)?.Channels ?? new List<AuraChannel>())
        {
            if (AuraChannelStates.Get(remembered, deviceKey, own.Index) is not ChannelLighting look)
            {
                // Never set on its own, so it is following the board, which is lit.
                anyOn = true;
                continue;
            }

            first ??= look;
            anyOn |= look.On;
        }

        return first == null ? board : Look(first with { On = anyOn }, state);
    }

    /// <summary>One channel's record as the window shows it, brightness resolved.</summary>
    private static (byte Mode, Color Colour, bool On, byte Brightness) Look(ChannelLighting look, AuraState state) => (
        look.Mode,
        Color.FromArgb(look.Red, look.Green, look.Blue),
        look.On,
        look.Brightness == 0 ? state.Brightness : look.Brightness);

    /// <summary>
    /// The power the board shows right now, read from disk. The tray entry, the tray click and
    /// the hotkey all flip it, and a flip based on the copy from the last time the window looked
    /// switches nothing visible when a shortcut already did the same in between. Called on the
    /// worker thread inside <see cref="Run"/>, so the small read never touches the UI thread.
    /// </summary>
    private static bool BoardIsOn() => AuraState.Load().On;

    /// <summary>
    /// Takes in whatever the command line changed behind the window and repaints, so the button,
    /// the tray icon and the tray entry show the real state. Skipped while a switch is running
    /// (its result replaces the state anyway) and before the first reveal.
    /// </summary>
    private void RefreshFromDisk()
    {
        // A reset writes the state back on a worker; until that lands, the file on disk is the
        // deleted one and would read as a first run.
        if (_busy || _waitingRuns.Count > 0 || !_revealed || IsDisposed || _stateWrite is { IsCompleted: false })
        {
            return;
        }

        AuraState fresh = AuraState.Load();
        (string? deviceKey, int channel) = Target;
        var shown = DisplayedFor(
            fresh, deviceKey == null ? new() : AuraChannelStates.All(), _devices, deviceKey, channel);

        if (fresh != _state || shown != _displayed)
        {
            _state = fresh;
            Render();
        }
    }

    protected override void OnActivated(System.EventArgs e)
    {
        base.OnActivated(e);
        RefreshFromDisk();
    }
}
