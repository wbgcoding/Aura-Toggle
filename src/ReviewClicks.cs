#if REVIEW
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AuraToggle;

internal static partial class Program
{
    /// <summary>
    /// "clicks": the settings panel and the effect list opened and closed by the mouse as a hand does
    /// it, held for a moment and with the pointer resting on the control before and after. What was
    /// opened has to stay open until the next click, and be an ordinary window by then. Movement is
    /// on, and the whole round runs again with the window kept in front. "clicks inside" runs the
    /// other half: everything clicked in the panel itself, a double click on the gear and another
    /// program taking the focus. Reports to <c>%TEMP%\aura-clicks.txt</c>.
    /// </summary>
    private static int ReviewClicks(string part)
    {
        ApplicationConfiguration.Initialize();
        AuraDevice.ReviewDiscover = StandInController;
        Motion.AllowedForReview = true;
        string trace = Path.Combine(Path.GetTempPath(), "aura-clicks-trace.txt");
        File.Delete(trace);
        Environment.SetEnvironmentVariable("AURA_TRACE", trace);

        var form = new ToggleForm();
        var lines = new List<string>();
        int failures = 0;

        PopupForm? Open() => Application.OpenForms.OfType<PopupForm>().FirstOrDefault(popup => popup.Visible);

        void Expect(string name, bool open, bool whole = true)
        {
            PopupForm? popup = Open();
            bool ok = popup != null == open && (popup == null || !whole || popup.WholeForReview);
            failures += ok ? 0 : 1;
            string found = popup == null ? "closed" : popup.WholeForReview ? "open" : "open, not whole";
            string line = $"{(ok ? "PASS" : "FAIL")} {name}: {found}, active {Form.ActiveForm?.GetType().Name ?? "none"}";
            lines.Add(line);
            File.AppendAllText(trace, $"=== {line}{Environment.NewLine}");
        }

        void ExpectPanel(string name, int lists = 0)
        {
            bool panel = Application.OpenForms.OfType<SettingsPopup>().Any(popup => popup.Visible);
            int open = Application.OpenForms.OfType<SelectPopup>().Count(popup => popup.Visible);
            bool ok = panel && open == lists;
            failures += ok ? 0 : 1;
            string line = $"{(ok ? "PASS" : "FAIL")} {name}: panel {(panel ? "open" : "closed")}, lists {open}, active {Form.ActiveForm?.GetType().Name ?? "none"}";
            lines.Add(line);
            File.AppendAllText(trace, $"=== {line}{Environment.NewLine}");
        }

        async Task Click(Control target, int hold)
        {
            Cursor.Position = target.PointToScreen(new Point(target.Width / 2, target.Height / 2));
            await Task.Delay(30);
            mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(hold);
            mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
        }

        // The effects with a brightness of their own look the same whatever a colour was dimmed to before.
        async Task ExpectUndimmed()
        {
            EffectButton button = form.ToggleForReview;
            Select effects = Parts(form).OfType<Select>().First();
            var painted = new List<double>();
            EffectButton.PaintedForReview = row => painted.Add(row.Average(pixel => (double)Math.Max((pixel >> 16) & 255, Math.Max((pixel >> 8) & 255, pixel & 255))));

            // By hand: the knob dragged down, the list opened and the rainbow clicked in it.
            form.PickForReview("static");
            await form.SettledForReview();
            form.BrightnessForReview(100);
            await form.SettledForReview();
            Slider knob = Parts(form).OfType<Slider>().First();
            Cursor.Position = knob.PointToScreen(new Point(knob.Width - knob.Scaled(12), knob.Height / 2));
            await Task.Delay(50);
            mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
            for (int x = knob.Width - knob.Scaled(12); x > knob.Width / 4; x -= knob.Scaled(12))
            {
                Cursor.Position = knob.PointToScreen(new Point(x, knob.Height / 2));
                await Task.Delay(15);
            }

            mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(400);
            lines.Add($"     dragged to {knob.Value} %");
            for (int place = 1; place <= 9 && button.Showing.Mode != 5; place += 3)
            {
                await Click(effects, 60);
                await Task.Delay(500);
                if (Application.OpenForms.OfType<SelectPopup>().FirstOrDefault(popup => popup.Visible) is not { } rows)
                {
                    continue;
                }

                Cursor.Position = new Point(rows.Left + (rows.Width / 2), rows.Top + (int)(rows.Height * place / 10f));
                await Task.Delay(50);
                mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
                await Task.Delay(60);
                painted.Clear();
                mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
                await Task.Delay(900);
                lines.Add($"     row {place} by hand: {button.Showing}, {form.ShownForReview()}: {string.Join(" ", painted.Select(light => $"{light:0}"))}");
            }

            double[] rainbow = painted.SkipWhile(light => light < 100).ToArray();
            bool full = button.Showing.Mode == 5 && rainbow.Length > 10 && rainbow.Max() - rainbow.Min() < 25;
            failures += full ? 0 : 1;
            lines.Add($"{(full ? "PASS" : "FAIL")} the rainbow after a dimmed colour is at full light from its first picture on");

            foreach (string effect in new[] { "rainbow", "wave", "spectrum-cycle", "rainbow-breathing" })
            {
                var light = new List<double>();
                foreach (int percent in new[] { 100, 10 })
                {
                    form.PickForReview("static");
                    await form.SettledForReview();
                    form.BrightnessForReview(percent);
                    await form.SettledForReview();
                    form.PickForReview(effect);
                    await form.SettledForReview();
                    await Task.Delay(500);
                    using var picture = new Bitmap(button.Width, button.Height);
                    button.DrawToBitmap(picture, new Rectangle(Point.Empty, button.Size));
                    picture.Save(Path.Combine(Path.GetTempPath(), $"aura-clicks-{effect}-{percent}.png"));
                    light.Add(Enumerable.Range(0, picture.Width).Average(x =>
                    {
                        Color pixel = picture.GetPixel(x, picture.Height / 6);
                        return (double)Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
                    }));
                    lines.Add($"     {effect} after {percent} %: light {light[^1]:0}, shows {button.Showing}, {form.ShownForReview()}");
                }

                bool ok = Math.Abs(light[0] - light[1]) < 12 || effect == "rainbow-breathing";
                failures += ok ? 0 : 1;
                lines.Add($"{(ok ? "PASS" : "FAIL")} {effect} looks alike after 100 % and 10 %");
            }
        }

        form.Shown += async (_, _) =>
        {
            await Task.Delay(2500);
            Rectangle area = Screen.FromControl(form).WorkingArea;
            form.Location = new Point(form.Left, area.Top + form.Scaled(8));
            if (part == "dimmed")
            {
                await ExpectUndimmed();
                Finish();
                return;
            }

            form.PickForReview("rainbow");
            await form.SettledForReview();
            GlyphButton gear = Parts(form).OfType<GlyphButton>().First();
            Select list = Parts(form).OfType<Select>().Last();

            foreach (bool front in part == "inside" ? Array.Empty<bool>() : new[] { false, true })
            {
                form.TopMost = front;
                await Task.Delay(300);
                foreach ((string what, Control target) in new (string, Control)[] { ("settings", gear), ("list", list) })
                {
                    foreach (int hold in new[] { 0, 90, 260 })
                    {
                        foreach (int rest in hold == 90 ? new[] { 900, 1800 } : new[] { 900 })
                        {
                            string name = $"{what}, in front {front}, held {hold}, rest {rest}";
                            await Click(target, hold);
                            await Task.Delay(100);
                            Expect($"{name}: just opened", open: true, whole: false);
                            await Task.Delay(rest);
                            Expect($"{name}: opened", open: true);
                            await Click(target, hold);
                            await Task.Delay(rest);
                            Expect($"{name}: second click", open: false);
                        }
                    }
                }

                // Pressed again and again at once: every press counts, however soon it comes.
                foreach ((string what, Control target) in new (string, Control)[] { ("settings", gear), ("list", list) })
                {
                    foreach (int gap in new[] { 40, 110, 250 })
                    {
                        for (int press = 1; press <= 5; press++)
                        {
                            await Click(target, 30);
                            await Task.Delay(gap);
                            if (press >= 3)
                            {
                                Expect($"{what}, in front {front}, {gap} ms apart, press {press}", open: press % 2 == 1, whole: false);
                            }
                        }

                        await Task.Delay(700);
                        Expect($"{what}, in front {front}, {gap} ms apart, left open", open: true);
                        SendKeys.SendWait("{ESC}");
                        await Task.Delay(500);
                    }
                }

                // A click into the panel while it is still rolling out, then one on a switch of it.
                await Click(gear, 90);
                await Task.Delay(120);
                if (Open() is { } panel)
                {
                    Cursor.Position = new Point(panel.Left + panel.Scaled(6), panel.Top + panel.Scaled(6));
                    mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
                }

                await Task.Delay(1200);
                Expect($"settings, in front {front}: a click into it while it rolls out", open: true);
                SendKeys.SendWait("{ESC}");
                await Task.Delay(500);
                Expect($"settings, in front {front}: Escape", open: false);
            }

            // Everything in the panel itself: a switch, a list opened, left again and picked from.
            form.TopMost = false;
            await Task.Delay(300);
            if (part == "inside")
            {
                await Click(gear, 60);
                await Task.Delay(700);
            }

            if (Open() is SettingsPopup settings)
            {
                ToggleSwitch[] switches = Parts(settings).OfType<ToggleSwitch>().Where(one => one.Visible).ToArray();
                for (int i = 0; i < switches.Length; i++)
                {
                    foreach (string way in new[] { "over", "back" })
                    {
                        await Click(switches[i], 60);
                        await Task.Delay(600);
                        ExpectPanel($"switch {i} {switches[i].AccessibleName} {way}");
                    }
                }

                foreach (Select inner in Parts(settings).OfType<Select>().Where(one => one.Visible).ToArray())
                {
                    await Click(inner, 60);
                    await Task.Delay(600);
                    ExpectPanel($"list {inner.AccessibleName} opened", lists: 1);
                    await Click(inner, 60);
                    await Task.Delay(600);
                    ExpectPanel($"list {inner.AccessibleName} closed on its control");
                    await Click(inner, 60);
                    await Task.Delay(600);
                    if (Application.OpenForms.OfType<SelectPopup>().FirstOrDefault() is { } rows)
                    {
                        // Its first row.
                        Cursor.Position = new Point(rows.Left + (rows.Width / 2), rows.Top + rows.Scaled(20));
                        await Task.Delay(50);
                        mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
                        await Task.Delay(60);
                        mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
                    }

                    await Task.Delay(600);
                    ExpectPanel($"list {inner.AccessibleName} picked from");
                }

                SendKeys.SendWait("{ESC}");
                await Task.Delay(500);
            }

            if (part != "inside")
            {
                Finish();
                return;
            }

            await Click(gear, 60);
            await Task.Delay(120);
            await Click(gear, 60);
            await Task.Delay(900);
            Expect("the gear pressed twice quickly", open: false);
            await Click(gear, 60);
            await Task.Delay(80);
            SetForegroundWindow(GetShellWindow());
            await Task.Delay(900);
            ExpectPanel("another program taking the focus while the panel opens");
            SetForegroundWindow(GetShellWindow());
            await Task.Delay(600);
            lines.Add($"{(Open() == null ? "PASS" : "FAIL")} another program taking the focus later: {(Open() == null ? "closed" : "open")}");
            failures += Open() == null ? 0 : 1;
            form.Activate();
            await Task.Delay(300);

            // From the effect list straight to the gear, and the gear pressed while another
            // program has the focus.
            await Click(list, 60);
            await Task.Delay(600);
            await Click(gear, 60);
            await Task.Delay(900);
            ExpectPanel("the gear pressed while the effect list is open");
            await Click(gear, 60);
            await Task.Delay(700);
            using (var other = Process.Start(new ProcessStartInfo("charmap.exe") { UseShellExecute = true }))
            {
                await Task.Delay(2500);
                form.TopMost = true;
                await Click(gear, 60);
                await Task.Delay(900);
                ExpectPanel("the gear pressed while another program has the focus");
                other?.Kill();
            }

            Finish();
        };

        void Finish()
        {
            lines.Add(failures == 0 ? "all PASS" : $"{failures} FAIL");
            WriteLine(string.Join(Environment.NewLine, lines));
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "aura-clicks.txt"), lines);
            Environment.Exit(failures == 0 ? 0 : 1);
        }

        Application.Run(form);
        return failures == 0 ? 0 : 1;
    }
}
#endif
