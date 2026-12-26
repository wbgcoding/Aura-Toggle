using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// The two panels with many controls, the settings and the preset editor: built while nothing else is
/// going on and kept from then on, so a click only has to show them.
/// </summary>
internal sealed partial class ToggleForm
{
    /// <summary>Time for the window itself to settle before anything is built behind it.</summary>
    private const int BuildAheadDelayMs = 300;

    private const int BuildAheadStepMs = 15;

    private SettingsPopup? _builtSettings;
    private CustomPresetEditor? _builtEditor;
    private System.Windows.Forms.Timer? _buildTimer;
    private IEnumerator<Control>? _building;

    /// <summary>
    /// Builds whatever of the two is missing or no longer fits, a control at a time. Called whenever
    /// that may have become the case; with nothing to do it costs nothing.
    /// </summary>
    private void BuildPopupsAhead()
    {
        if (!_revealed || !Visible || IsDisposed)
        {
            return;
        }

        if (_buildTimer == null)
        {
            _buildTimer = new System.Windows.Forms.Timer();
            _buildTimer.Tick += (_, _) => BuildStep();
        }

        _building?.Dispose();
        _building = Missing().GetEnumerator();
        _buildTimer.Interval = BuildAheadDelayMs;
        _buildTimer.Start();
    }

    private void BuildStep()
    {
        if (_building == null || !Visible)
        {
            _buildTimer!.Stop();
            return;
        }

        // Never in the way of anything that moves or is being used.
        if (_rows.Moving || MouseButtons != MouseButtons.None || OwnedForms.Any(form => form.Visible))
        {
            _buildTimer!.Interval = BuildAheadDelayMs;
            return;
        }

        _buildTimer!.Interval = BuildAheadStepMs;
        if (!_building.MoveNext())
        {
            _buildTimer.Stop();
            _building.Dispose();
            _building = null;
        }
    }

    private IEnumerable<Control> Missing()
    {
        // The rows under the button, for the first time one of them comes out.
        foreach (Control built in PopupForm.BuildInside(_layout))
        {
            yield return built;
        }

        foreach (Control built in SettingsPanel().BuildAhead(this))
        {
            yield return built;
        }

        // Without a controller there is nothing to make a preset for.
        if (_devices.Count > 0)
        {
            foreach (Control built in PresetEditor().BuildAhead(this))
            {
                yield return built;
            }
        }
    }

    private void StopBuildingAhead()
    {
        _buildTimer?.Dispose();
        _buildTimer = null;
        _building?.Dispose();
        _building = null;
    }

    /// <summary>Whether a panel built earlier can still be used: built for the display the window is on now.</summary>
    private bool StillFits(PopupForm built) =>
        !built.IsDisposed && (built.IsOpen || !built.IsHandleCreated || built.DeviceDpi == DeviceDpi);

    /// <summary>The settings panel, built now if need be. What it shows is only settled by
    /// <see cref="SettingsPopup.Refill"/>.</summary>
    private SettingsPopup SettingsPanel()
    {
        if (_builtSettings is { } built)
        {
            if (StillFits(built))
            {
                return built;
            }

            built.Dispose();
        }

        var popup = new SettingsPopup(_settings) { Kept = true };
        _builtSettings = popup;
        popup.Changed += OnSettingsChanged;
        popup.Reset += (_, _) => ResetToDefaults();
        popup.Arriving += (_, _) => _gear.Turned = true;
        popup.Departed += (_, _) =>
        {
            _settingsPopup = null;
            _settingsGuard.NoteClosed();
            _gear.Turned = false;
        };
        return popup;
    }

    /// <summary>The preset editor for the controllers there are, built now if need be. What it shows is
    /// only settled by <see cref="CustomPresetEditor.Refill"/>.</summary>
    private CustomPresetEditor PresetEditor()
    {
        if (_builtEditor is { } built)
        {
            if (StillFits(built) && ReferenceEquals(built.Devices, _devices))
            {
                return built;
            }

            built.Dispose();
        }

        var editor = new CustomPresetEditor(null, _devices, _state) { Kept = true };
        _builtEditor = editor;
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
        return editor;
    }
}
