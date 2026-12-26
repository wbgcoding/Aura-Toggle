#if REVIEW
using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AuraToggle;

internal static partial class Program
{
    /// <summary>
    /// "flicker": opens the settings panel from the real window in the top left corner and flips its
    /// switches one after the other, half a second apart, for a recording of the VM's screen: between
    /// two flips the panel may only ever show the picture from before or the one from after.
    /// "flicker editor" does the same with the preset editor, whose rows come and go with the effect.
    /// "flicker brightness" moves the main window's slider while every switch takes 400 ms, as on a
    /// board with several channels. "flicker popups" opens and closes the effect list and the settings
    /// panel in turn, for a recording of how they roll out and back in; "flicker held" does it with every stage of the hand-over to the popup itself standing still for a moment; "flicker still" does it with movement off, for comparison.
    /// "flicker switch" turns the big button off and on with the rows under it sliding along.
    /// </summary>
    private static int ReviewFlicker(string what)
    {
        bool presetEditor = what == "editor";
        ApplicationConfiguration.Initialize();
#pragma warning disable WFO5001 // colour mode support is still marked experimental
        Application.SetColorMode(SystemColorMode.System);
#pragma warning restore WFO5001
        ToggleForm.ReviewDevices = ReviewControllers();

        // A running animation behind the panel would make every frame differ.
        (AuraSettings.Load() with { Animate = false, HotkeyEnabled = true }).Save();

        if (presetEditor)
        {
            var editor = new CustomPresetEditor(null, ReviewControllers(), AuraState.Load());
            editor.Shown += async (_, _) =>
            {
                await Task.Delay(3000);
                for (int i = 0; i < 12; i++)
                {
                    editor.ReviewPick(0, i % 2 == 0 ? "rainbow" : "static");
                    await Task.Delay(500);
                }
            };
            editor.FormClosed += (_, _) => Application.Exit();
            editor.Open(Point.Empty, owner: null);
            Application.Run();
            return 0;
        }

        var form = new ToggleForm();
        form.Shown += async (_, _) =>
        {
            form.TopMost = true;
            form.Location = Point.Empty;
            await Task.Delay(1500);
            if (what == "switch")
            {
                Motion.AllowedForReview = true;
                for (int i = 0; i < 6; i++)
                {
                    bool on = i % 2 == 1;
                    form.ToggleForReview.Show(on, AuraState.ModeStatic, Color.FromArgb(140, 80, 255));
                    form.ToggleForReview.Text = on ? Strings.ButtonStateOn : Strings.ButtonStateOff;
                    form.RowsForReview(on);
                    await Task.Delay(900);
                }

                return;
            }

            if (what == "brightness")
            {
                await Task.Delay(1500);
                for (int i = 0; i < 8; i++)
                {
                    form.StepBrightnessForReview();
                    await Task.Delay(1200);
                }

                return;
            }

            if (what is "popups" or "still" or "held")
            {
                Motion.AllowedForReview = what != "still";
                OpeningMarks.HoldStages = what == "held" ? 200 : 0;
                await Task.Delay(1500);
                Motion.AllowedForReview = true;
                for (int i = 0; i < 6; i++)
                {
                    if (i % 2 == 0)
                    {
                        form.ClickEffectsForReview();
                    }
                    else
                    {
                        form.OpenSettingsForReview();
                    }

                    await Task.Delay(what == "held" ? 1700 : 700);
                    Application.OpenForms.OfType<PopupForm>().FirstOrDefault(popup => popup.Visible)?.Close();
                    await Task.Delay(700);
                }

                return;
            }

            form.OpenSettingsForReview();
            await Task.Delay(1500);

            SettingsPopup panel = Application.OpenForms.OfType<SettingsPopup>().Single();
            string[] steps = { "autostart", "autostart", "hotkey", "hotkey", "minimise", "ontop" };
            foreach (string step in Enumerable.Repeat(steps, 3).SelectMany(round => round))
            {
                panel.FlipForReview(step);
                await Task.Delay(500);
            }
        };

        Application.Run(form);
        return 0;
    }
}
#endif
