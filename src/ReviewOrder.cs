#if REVIEW
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AuraToggle;

internal static partial class Program
{
    /// <summary>
    /// "order": quick choices in the main window while earlier ones are still being sent to a
    /// stand-in controller, every combination started from a static colour. The last choice has to
    /// win, on the board and in the window, and the controls that go with an effect have to follow
    /// the pick at once. Reports to <c>%TEMP%\aura-order.txt</c>.
    /// </summary>
    private static int ReviewOrder()
    {
        ApplicationConfiguration.Initialize();
        AuraDevice.ReviewDiscover = StandInController;

        var form = new ToggleForm();
        var lines = new List<string>();
        int exitCode = 0;

        form.Shown += async (_, _) =>
        {
            form.TopMost = true;
            await Task.Delay(2500);

            Color red = Color.FromArgb(255, 0, 0), green = Color.FromArgb(0, 255, 0);
            var cases = new (string Name, bool Channel, Action[] Steps, string Expected)[]
            {
                ("effect alone", false, [() => form.PickForReview("rainbow")], "5"),
                ("effect after two colours", false,
                    [() => form.ColourForReview(red), () => form.ColourForReview(green), () => form.PickForReview("rainbow")], "5"),
                ("tray effect after two colours", false,
                    [() => form.ColourForReview(red), () => form.ColourForReview(green), () => form.TrayEffectForReview("rainbow")], "5"),
                ("colour after an effect still waiting", false,
                    [() => form.ColourForReview(red), () => form.PickForReview("breathing"), () => form.ColourForReview(green)], "2 green"),
                ("effect after brightness", false,
                    [() => form.BrightnessForReview(), () => form.PickForReview("rainbow")], "5"),
                ("brightness after effect", false,
                    [() => form.PickForReview("rainbow"), () => form.BrightnessForReview()], "5"),
                ("effect after two colours, one channel", true,
                    [() => form.ColourForReview(red), () => form.ColourForReview(green), () => form.PickForReview("rainbow")], "5"),
                ("three effects", false,
                    [() => form.PickForReview("rainbow"), () => form.PickForReview("breathing"), () => form.PickForReview("rainbow")], "5"),
                ("switched off after a waiting effect", false,
                    [() => form.ColourForReview(red), () => form.ColourForReview(green), () => form.PickForReview("rainbow"), form.ClickToggleForReview], "5 off"),
                ("effect after a waiting switch-off", false,
                    [() => form.ColourForReview(red), () => form.ColourForReview(green), form.ClickToggleForReview, () => form.PickForReview("rainbow")], "5"),
            };

            foreach ((string name, bool channel, Action[] steps, string expected) in cases)
            {
                form.SelectChannelForReview(channel);
                form.PickForReview("static");
                await form.SettledForReview();

                foreach (Action step in steps)
                {
                    step();
                    await Task.Delay(40);
                }

                // Effects the firmware colours have no use for the chips and the slider.
                bool chips = !expected.StartsWith('5');
                string early = form.ShownForReview();
                await form.SettledForReview();
                string late = form.ShownForReview();
                string wanted = $"{expected.Split(' ')[0]} chips {chips} slider {chips}";
                bool ok = early == wanted && late == wanted && form.BoardForReview(expected.EndsWith("green"), on: !expected.EndsWith("off"));
                exitCode |= ok ? 0 : 1;
                lines.Add($"{(ok ? "PASS" : "FAIL")} {name}: wanted {wanted}, at once {early}, settled {late}");
            }

            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "aura-order.txt"), lines);
            Environment.Exit(exitCode);
        };

        Application.Run(form);
        return exitCode;
    }

    /// <summary>A mainboard controller that is a file, as slow to answer as a real one.</summary>
    private static List<AuraDevice> StandInController()
    {
        Thread.Sleep(300);
        string file = Path.Combine(Path.GetTempPath(), "aura-stand-in.bin");
        var info = new HidInfo("review-stand-in", 0x18F3, 0xFF72, 65, 65, "Mainboard");
        var table = new byte[60];
        table[0x02] = 3;
        table[0x1B] = 4;
        var stream = new HidStream(File.OpenHandle(file, FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.ReadWrite, FileOptions.Asynchronous), info);
        return [new AuraDevice(stream, table) { Name = "Mainboard" }];
    }
}
#endif
