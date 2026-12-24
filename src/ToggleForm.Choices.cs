using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace AuraToggle;

/// <summary>The effect list with its custom presets, and the channel list with renaming and identifying.</summary>
internal sealed partial class ToggleForm
{
    /// <summary>
    /// Every built-in effect plus every saved custom preset, in one list. Called again after
    /// the custom preset editor reports a change, so a new or deleted preset shows up at once.
    /// </summary>
    private void RefreshEffectItems()
    {
        string? selected = _effects.Selected?.Key;

        // All effects are always offered, even with a single channel selected. The controller
        // still runs its own firmware-generated modes across every channel of that controller at
        // once, so picking one here still affects the others; the hint row below is what tells
        // the user that, not a missing list entry.
        bool oneChannel = Target.Channel >= 0;

        var effects = AuraPresets.All
            .Select(p => new SelectItem(p.Key, p.DisplayName, p.Mode, Hint: p.HintText))
            .ToList();

        if (oneChannel)
        {
            effects.Add(new SelectItem(ChannelEffectHintKey, Strings.ChannelEffectHint, null, IsHint: true));
        }

        IEnumerable<SelectItem> custom = AuraCustomPresets.Load().Select(p => new SelectItem(
            CustomKey(p.Name), p.Name, null,
            p.Entries.Select(e => Color.FromArgb(e.Red, e.Green, e.Blue)).ToArray(),
            Editable: true));

        // The last row creates a preset, so the feature lives where the presets themselves are
        // rather than behind the gear.
        var create = new SelectItem(NewPresetKey, Strings.ButtonNewCustomPreset, null, IsAction: true);

        _effects.SetItems(effects.Concat(custom).Append(create));

        if (selected != null)
        {
            _effects.ShowSelection(selected);
        }

        FitEffectList();
        RefreshTrayEffects();
    }

    private static string CustomKey(string name) => CustomPrefix + name;

    private static CustomPreset? FindCustomPreset(string name) =>
        AuraCustomPresets.Load().Find(p => p.Name == name);

    /// <summary>Opens the editor for a new preset, or for the one the pencil was clicked on.</summary>
    private void OpenPresetEditor(CustomPreset? preset)
    {
        // One editor at a time: a second would preview over the first and both would save.
        if (OwnedForms.OfType<CustomPresetEditor>().FirstOrDefault() is { } open)
        {
            open.Activate();
            return;
        }

        var editor = new CustomPresetEditor(preset, _devices, _state);
        editor.PresetsChanged += (_, _) =>
        {
            RefreshEffectItems();
            Render();
        };

        // The editor shows its rows on the real hardware while they are being put together, and
        // hands the lighting back when it closes without saving. Neither writes anything, so the
        // window's own state does not change and does not need re-rendering.
        editor.PreviewRequested += (_, shown) => QueuePreview(() => Program.Preview(shown));
        editor.PreviewEnded += (_, _) => QueuePreview(Program.RestoreFromRecords);

        // Save committed the preview to disk as a preset: applying it now is what makes the
        // hardware, state.json and channel-state.json agree on it, instead of the board showing
        // the new preset while every record still describes the old one. Queued rather than
        // dropped when busy: a Save that lands while the last live preview is still running would
        // otherwise write the preset and never apply it.
        editor.Saved += (_, saved) => _ = Run(() => Program.ApplyCustomPreset(saved), queue: true, quiet: true);
        editor.Deleted += (_, name) => ClearActiveCustomPreset(name);

        editor.FormClosed += (_, _) => editor.Dispose();

        editor.Open(new Point(Right + this.Scaled(8), Top), this);
    }

    /// <summary>
    /// Deletes a preset the drop down asked to remove. The list there has already made the
    /// user confirm it.
    /// </summary>
    private void DeleteCustomPreset(string name)
    {
        bool written;
        using (IDisposable guard = AuraFiles.Lock())
        {
            List<CustomPreset> presets = AuraCustomPresets.Load();
            if (presets.RemoveAll(p => p.Name == name) == 0)
            {
                return;
            }

            written = AuraCustomPresets.Save(presets);
            if (written)
            {
                AuraSettings.FollowPresetRename(name, null);
            }
        }

        if (!written)
        {
            // The preset is still on disk, so the start action, the active state and the list stay as they are.
            ShowError(new IOException(Strings.ErrorSaveFailed), "Delete preset");
            return;
        }

        ClearActiveCustomPreset(name);
        RefreshEffectItems();
        Render();
    }

    /// <summary>
    /// Copies a preset under "&lt;name&gt; (2)", counting up on a collision, then opens the copy
    /// in the editor straight away: the list that offered Duplicate is already closed by the
    /// time this runs, so there is nothing left to interrupt. Cancelling out of the editor leaves
    /// the copy in place; it was saved the moment it was created, same as the original.
    /// </summary>
    private void DuplicateCustomPreset(string name)
    {
        CustomPreset copy;

        using (IDisposable guard = AuraFiles.Lock())
        {
            List<CustomPreset> presets = AuraCustomPresets.Load();
            if (presets.Find(p => p.Name == name) is not CustomPreset original)
            {
                return;
            }

            var existingNames = presets.Select(p => p.Name).ToHashSet();
            string copyName;
            int suffix = 2;
            do
            {
                // A name already at AuraFiles.MaxPresetName leaves no room for the suffix:
                // AuraCustomPresets.Load re-caps every name to that length on the next read, which
                // silently drops the suffix back off and leaves two presets sharing one name.
                // AuraFiles.Caption, not a raw range: a plain cut can land inside a surrogate
                // pair (an emoji in the name) and hand Utf8JsonWriter half of one on save.
                string suffixText = $" ({suffix})";
                string baseName = AuraFiles.Caption(name, Math.Max(0, AuraFiles.MaxPresetName - suffixText.Length));
                copyName = $"{baseName}{suffixText}";
                suffix++;
            }
            while (existingNames.Contains(copyName));

            copy = new CustomPreset(copyName, new List<CustomPresetEntry>(original.Entries));
            presets.Add(copy);
            if (!AuraCustomPresets.Save(presets))
            {
                ShowError(new IOException(AuraCustomPresets.SaveFailedText(presets)), "Duplicate preset");
                return;
            }
        }

        RefreshEffectItems();
        OpenPresetEditor(copy);
    }

    /// <summary>
    /// Forgets a preset name from the active state if it was the one running: the lighting
    /// keeps running, but it is no longer a named preset. Shared by both places a preset can be
    /// deleted from: the effect list's own drop down, and the editor's delete button.
    /// </summary>
    private async void ClearActiveCustomPreset(string name)
    {
        // Locked and re-read, like every other read-modify-write of state.json: the cached copy
        // here can be older than what a command line switch wrote a moment ago, and saving it
        // back would undo that. A switch keeps state.json between its read and its save under
        // the hardware lock alone, so that lock is taken first: on a worker, because a burst
        // can hold it for seconds and the window must keep painting meanwhile.
        AuraState? cleared = await Task.Run(() =>
        {
            using IDisposable hardware = AuraFiles.HardwareLock();
            using IDisposable guard = AuraFiles.Lock();

            AuraState state = AuraState.Load();
            if (state.CustomPreset != name)
            {
                return null;
            }

            AuraState next = state with { CustomPreset = "" };
            next.Save();
            return next;
        });

        if (cleared is null || IsDisposed)
        {
            return;
        }

        _state = cleared;
        Render();
    }

    /// <summary>
    /// Every switchable target: all channels together, then (on machines with more than one
    /// controller) each controller as a whole, then every single channel. One controller with
    /// four channels is exactly the case a per-controller list has nothing to offer.
    /// </summary>
    private void SetUpChannelSelector()
    {
        string? selected = _channel.Selected?.Key;
        bool several = _devices.Count > 1;

        var items = new List<SelectItem> { new(ChannelAll, Strings.ChannelAll, null) };

        if (several)
        {
            items.AddRange(_devices.Select(d => new SelectItem(DevicePrefix + d.Key, d.Name, null)));
        }

        // Read once for the whole list rather than per channel.
        Dictionary<string, string> chosen = AuraChannelNames.All();

        foreach (AuraDeviceSummary device in _devices)
        {
            items.AddRange(device.Channels.Select(channel => new SelectItem(
                ChannelPrefix + AuraFiles.ChannelKey(device.Key, channel.Index),
                ChannelLabels.For(device, channel, several, chosen),
                null, Renamable: true)));
        }

        _channel.SetItems(items);
        _channel.ShowSelection(selected ?? ChannelAll);
        _channelShown = items.Count > 2;
        _channel.Visible = _channelShown;

        // Measured from the actual labels: channels can be renamed to anything, and on a
        // multi-controller board the name is prefixed too, so a fixed width would clip them.
        if (_channelShown)
        {
            // Kept as narrow as its own longest label: the effect list takes the rest of the row,
            // and that is where a long preset name would otherwise be cut off. The list it opens
            // is exactly as wide as its longest row, pencil included: a fixed minimum would leave a
            // short list of channels sitting in a panel far wider than anything in it. The bounds
            // are scaled because what they bound is not: the measured label width grows with the
            // display, so a limit written for 96 dpi would clip every name on a 150 % screen.
            _channel.Width = Math.Clamp(_channel.PreferredWidthForItems(withIcon: false) + this.Scaled(6),
                this.Scaled(92), this.Scaled(190));
            _channel.PopupWidth = Math.Min(_channel.PreferredPopupWidth(), this.Scaled(340));
        }

        FitEffectList();
    }

    /// <summary>
    /// The effect list takes whatever the row has left. Its own entries are translated, so the
    /// drop down is opened at least as wide as the longest of them even when the closed control
    /// has to be narrower.
    /// </summary>
    private void FitEffectList() =>
        _effects.PopupWidth = Math.Clamp(_effects.PreferredWidthForItems() + this.Scaled(52),
            this.Scaled(252), this.Scaled(340));

    /// <summary>Splits a "ch:&lt;deviceKey&gt;|&lt;index&gt;" key back into its two parts.</summary>
    private static (string DeviceKey, int Channel)? ParseChannelKey(string key)
    {
        if (!key.StartsWith(ChannelPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        string rest = key[ChannelPrefix.Length..];
        int separator = rest.LastIndexOf('|');
        if (separator > 0 && int.TryParse(rest[(separator + 1)..],
                NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
        {
            return (rest[..separator], index);
        }

        return null;
    }

    /// <summary>
    /// What the next switch applies to: no key means every controller, a channel of -1 means
    /// every channel of the one named.
    /// </summary>
    private (string? DeviceKey, int Channel) Target
    {
        get
        {
            if (!_channelShown || _channel.Selected?.Key is not string key || key == ChannelAll)
            {
                return (null, -1);
            }

            if (key.StartsWith(DevicePrefix, StringComparison.Ordinal))
            {
                return (key[DevicePrefix.Length..], -1);
            }

            return ParseChannelKey(key) is (string deviceKey, int channel) ? (deviceKey, channel) : (null, -1);
        }
    }

    /// <summary>Opens the small popup that gives one channel a name of its own.</summary>
    private void OpenChannelRename(SelectItem item)
    {
        if (ParseChannelKey(item.Key) is not (string deviceKey, int channelIndex))
        {
            return;
        }

        // Created here rather than inside RunIdentify: that method may sit waiting for another
        // hardware call to finish before it ever reaches its own assignment, and closing the popup
        // during that wait would cancel a field that was still null. The identify then started
        // anyway with nothing left able to stop it, parked on an infinite wait, and held the busy
        // flag (and with it every control) for the rest of the session.
        var cts = new CancellationTokenSource();

        // Seeded with the channel's own name, never the controller-qualified label the list shows.
        AuraDeviceSummary? device = _devices.Find(d => d.Key == deviceKey);
        AuraChannel? channel = device?.Channels.Find(c => c.Index == channelIndex);
        string seed = item.Text;
        string defaultName = "";
        if (device != null && channel != null)
        {
            seed = ChannelLabels.For(device, channel, false, AuraChannelNames.All());
            defaultName = ChannelLabels.For(device, channel, false, new Dictionary<string, string>());
        }

        var popup = new RenamePopup(seed);
        popup.Renamed += (_, name) =>
        {
            // The default label is stored as no name at all, so a later language change still
            // relabels the channel.
            if (name == seed)
            {
                return;
            }

            AuraChannelNames.Set(deviceKey, channelIndex, name == defaultName ? "" : name);
            SetUpChannelSelector();
            Render();
        };
        popup.FormClosed += (_, _) =>
        {
            // This handler owns the source: RunIdentify only borrows it. A run that ends on its
            // own (the controller went away) must not take the source with it, or this Cancel
            // would be the call on a disposed source.
            cts.Cancel();
            DisposeIdentifySource(cts);
            popup.Dispose();
        };
        popup.Open(_channel.PointToScreen(new Point(0, _channel.Height + this.Scaled(4))), this);

#if REVIEW
        // Stand-in controllers: there is no channel on a board to light.
        if (ReviewDevices != null)
        {
            return;
        }
#endif

        _ = RunIdentify(deviceKey, channelIndex, cts);
    }

    /// <summary>
    /// Disposes the source of a rename popup once the run using its token has ended: disposing it
    /// under a live <see cref="Program.Identify"/> would make that wait throw. Always called after
    /// the source was cancelled, which is what <see cref="CancelIdentify"/> relies on.
    /// </summary>
    private void DisposeIdentifySource(CancellationTokenSource cts)
    {
        Task? run = ReferenceEquals(_identifyCts, cts) ? _identifyTask : null;

        if (run == null || run.IsCompleted)
        {
            cts.Dispose();
            return;
        }

        run.ContinueWith(_ => cts.Dispose(), CancellationToken.None, TaskContinuationOptions.None,
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Cancels the current identify run, if any. A source whose popup closed is cancelled before
    /// it is disposed, so one that is already cancelled is left alone rather than touched again.
    /// </summary>
    private void CancelIdentify()
    {
        if (_identifyCts is { IsCancellationRequested: false } cts)
        {
            cts.Cancel();
        }
    }

    /// <summary>
    /// Lights the channel being renamed so its header is easy to find, holding the controller
    /// quietly for as long as it runs: nothing else may write to it at the same time, and a
    /// switch asked for meanwhile waits until the name box closes. Stopped by cancelling
    /// <see cref="_identifyCts"/>, which <see cref="Program.Identify"/> answers by putting every
    /// channel of that controller back to its own record before returning.
    /// </summary>
    private async Task RunIdentify(string deviceKey, int channelIndex, CancellationTokenSource cts)
    {
        // The channel selector's own popup stays open across a switch (it is a window of its
        // own, not disabled by SetBusy), so the pencil can be clicked while _busy is already
        // held elsewhere: the hotkey, the toggle button. Waiting it out here is what every other
        // hardware path already does; without it two DiscoverAll sweeps raced each other and this
        // method's own SetBusy(true) below re-enabled controls out from under a switch mid-flight.
        while (_busy && !IsDisposed)
        {
            await Task.Delay(50);
        }

        if (IsDisposed)
        {
            return;
        }

        // A rename opened while a previous one is still running (the popup closes on
        // deactivation, but its own Program.Identify keeps holding the controller for a moment
        // after Cancel() until it notices) has to wait that moment out: starting the new
        // AuraDevice.DiscoverAll straight away would race the old run's still-open handles on
        // the same controller.
        if (_identifyCts != null)
        {
            CancelIdentify();
            try
            {
                if (_identifyTask != null)
                {
                    await _identifyTask;
                }
            }
            catch (Exception ex)
            {
                // Same widened catch as the one below, and for the same reason: a refused
                // command throws InvalidOperationException, which would fall through here
                // uncaught and take the newly requested rename down with the previous run's own
                // failure. Every awaiter of the same Task sees this independently, so it is
                // logged again even though the failing run's own RunIdentify call already logged
                // it once.
                AuraLog.Error("Identify", ex);
            }
        }

        // Awaiting the previous run above yielded the thread again, so a hotkey or a toggle click
        // may have taken the flag in the meantime. Without this second wait, the SetBusy(false)
        // in this method's finally would re-enable every control in the middle of that switch.
        while (_busy && !IsDisposed)
        {
            await Task.Delay(50);
        }

        if (IsDisposed)
        {
            return;
        }

        // The popup owning this request may have been dismissed while the waits above ran, in
        // which case there is nothing left to point at a header for and the controller must not
        // be touched at all.
        if (cts.IsCancellationRequested)
        {
            return;
        }

        // The field is only taken now, at the point this run actually owns the controller, so the
        // block above cancels the previous run rather than this one. Kept in a local too: a second
        // rename starting before this continuation resumes moves the field on, and clearing it
        // blind in the finally would disarm the newer run instead.
        _identifyCts = cts;
        Task identify = Task.Run(() => Program.Identify(deviceKey, channelIndex, cts.Token));
        _identifyTask = identify;

        // Quiet: while the name box is open the window keeps showing the lighting as it is.
        // Dimming the big button for as long as the channel is lit would make it look as if the
        // rename had changed the lighting itself.
        SetBusy(true, quiet: true);
        try
        {
            await identify;
        }
        catch (Exception ex)
        {
            // Nothing awaits this task (OpenChannelRename fires it with a discarded "_ ="), so
            // an unhandled fault here would vanish as an unobserved task exception instead of
            // reaching the user or the log: the same reasoning ToggleForm.Run already follows
            // for its own fire-and-forget switches. Catching every exception rather than only the
            // two expected ones for exactly that reason: a refused command throws
            // InvalidOperationException, which would disappear without a trace.
            AuraLog.Error("Identify", ex);
        }
        finally
        {
            if (!IsDisposed)
            {
                SetBusy(false);
            }

            if (ReferenceEquals(_identifyCts, cts))
            {
                _identifyCts = null;
            }
        }
    }
}
