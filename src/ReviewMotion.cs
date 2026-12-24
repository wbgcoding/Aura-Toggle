#if REVIEW
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AuraToggle;

internal static partial class Program
{
    /// <summary>
    /// "motion": every moving part once there, once back, once turned round halfway and once with
    /// movement switched off, where it has to arrive without a single step. Writes the course of
    /// each as <c>%TEMP%\aura-motion-*.frames.json</c>, one picture from the middle of the way as
    /// <c>.png</c>, and the verdicts to <c>%TEMP%\aura-motion.txt</c>.
    /// </summary>
    private static int ReviewMotion()
    {
        ApplicationConfiguration.Initialize();
        ToggleForm.ReviewDevices = ReviewControllers();
        Motion.AllowedForReview = true;

        string folder = Path.GetTempPath();
        var lines = new List<string>();
        int exitCode = 0;

        var form = new ToggleForm();
        var small = new Form
        {
            Text = "Parts",
            FormBorderStyle = FormBorderStyle.FixedToolWindow,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(20, 20),
            BackColor = Theme.Surface,
        };
        small.ClientSize = new Size(small.Scaled(400), small.Scaled(120));
        var knob = new ToggleSwitch { Location = new Point(30, 30) };
        small.Controls.Add(knob);

        // A strip of its own: the one in the window goes back to the real colour once the stand-in
        // controllers refuse the change.
        var strip = new ColourStrip { Location = new Point(small.Scaled(10), small.Scaled(70)) };
        small.Controls.Add(strip);

        form.Shown += async (_, _) =>
        {
            form.TopMost = true;
            small.Show(form);
            small.TopMost = true;
            await Task.Delay(2500);

            EffectButton button = form.ToggleForReview;
            GlyphButton gear = Parts(form).OfType<GlyphButton>().First();
            Select list = Parts(form).OfType<Select>().First();
            Color violet = Color.FromArgb(140, 80, 255);

            void Word(bool on)
            {
                button.Show(on, 5, violet);
                button.Text = on ? Strings.ButtonStateOn : Strings.ButtonStateOff;
            }

            var cases = new (string Name, Control Owner, string Part, Action There, Action Back)[]
            {
                ("light", button, "light", () => Word(false), () => Word(true)),
                ("picture", button, "picture", () => button.Show(true, 2, violet), () => button.Show(true, 5, violet)),
                ("rows", form, "rows", () => form.RowsForReview(false), () => form.RowsForReview(true)),
                ("highlight", gear, "highlight",
                    () => CallPart(gear, "OnMouseEnter", EventArgs.Empty), () => CallPart(gear, "OnMouseLeave", EventArgs.Empty)),
                ("gear", gear, "turn", () => gear.Turned = true, () => gear.Turned = false),
                ("chevron", list, "turn", () => TurnPart(list, 1), () => TurnPart(list, 0)),
                ("ring", strip, "ring", () => CallPart(strip, "Choose", 1), () => CallPart(strip, "Choose", 7)),
                ("switch", knob, "knob", () => knob.Checked = true, () => knob.Checked = false),
            };

            Word(true);
            form.RowsForReview(true);
            CallPart(strip, "Choose", 7);
            await Task.Delay(600);

            foreach ((string name, Control owner, string part, Action there, Action back) in cases)
            {
                var steps = new List<(double At, float Value)>();
                long started = 0;
                bool photo = false;
                Rectangle before = button.Bounds;
                bool stoodStill = true;
                Glide.SteppedForReview = (glide, control) =>
                {
                    if (control != owner || glide.Name != part)
                    {
                        return;
                    }

                    double at = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    // The rows run from where they are, so their share is what has to flow.
                    steps.Add((at, name == "rows" ? form.RowsShareForReview : name == "gear" ? glide.Value / 90 : glide.Value));
                    stoodStill &= button.Bounds == before;
                    if (photo && at > 50)
                    {
                        photo = false;
                        using var picture = new Bitmap(owner.Width, owner.Height);
                        owner.DrawToBitmap(picture, new Rectangle(Point.Empty, owner.Size));
                        picture.Save(Path.Combine(folder, $"aura-motion-{name}.png"));
                    }
                };

                async Task<List<(double At, float Value)>> Run(Action act, Action? turn = null)
                {
                    steps.Clear();
                    started = Stopwatch.GetTimestamp();
                    act();
                    if (turn != null)
                    {
                        await Task.Delay(80);
                        turn();
                    }

                    await Task.Delay(600);
                    return steps.ToList();
                }

                List<(double At, float Value)> open = await Run(there);
                List<(double At, float Value)> close = await Run(back);
                List<(double At, float Value)> turned = await Run(there, back);

                // Its own run: taking the picture costs a frame or two and would spoil the timing.
                photo = true;
                await Run(there);
                await Run(back);

                Motion.AllowedForReview = false;
                List<(double At, float Value)> still = await Run(there);
                await Run(back);
                Motion.AllowedForReview = true;

                // The picture fade starts over at each change, holding the mixture it had reached.
                bool restarts = name == "picture";
                float jump = turned.Zip(turned.Skip(1), (a, b) => Math.Abs(b.Value - a.Value)).DefaultIfEmpty().Max();
                float whole = open.Count == 0 ? 0 : Math.Abs(open[^1].Value - open[0].Value);
                bool ok = open.Count >= 5 && close.Count >= 5 && still.Count == 0 && whole > 0.9f &&
                    (restarts || jump < whole * 0.5f) && stoodStill;
                exitCode |= ok ? 0 : 1;
                lines.Add($"{(ok ? "PASS" : "FAIL")} {name}: {open.Count} frames in {(open.Count == 0 ? 0 : open[^1].At):0} ms, "
                    + $"back {close.Count}, turned round {turned.Count} (largest step {jump:0.00} of {whole:0.00}), movement off {still.Count}{(stoodStill ? "" : ", the button MOVED")}");

                // The ring counts in chips, so its way is written in pixels; the rest run from 0 to 1.
                float unit = name == "ring" ? strip.Width / 10f : 100;

                object Phase(string phase, List<(double At, float Value)> run) => new
                {
                    name = phase,
                    frames = run.Select(step => new
                    {
                        t = step.At,
                        boxes = new Dictionary<string, float[]> { [part] = [step.Value * unit, 0, 10, 10] },
                    }),
                };

                File.WriteAllText(Path.Combine(folder, $"aura-motion-{name}.frames.json"), JsonSerializer.Serialize(new
                {
                    surface = name,
                    size = $"{form.DeviceDpi} dpi",
                    trigger = part,
                    restores = !restarts,
                    elements = new Dictionary<string, object> { [part] = new { name = part, parent = "", interactive = false } },
                    phases = new[] { Phase("open", open), Phase("close", close) },
                }));
            }

            Glide.SteppedForReview = null;
            exitCode |= await ReviewUnroll(form, "list", form.ClickEffectsForReview, folder, lines);
            exitCode |= await ReviewUnroll(form, "settings", form.OpenSettingsForReview, folder, lines);
            File.WriteAllLines(Path.Combine(folder, "aura-motion.txt"), lines);
            Environment.Exit(exitCode);
        };

        Application.Run(form);
        return exitCode;
    }

    /// <summary>
    /// A popup rolled out and back in, opened again while it still rolls in, and opened with movement
    /// switched off, where it has to stand there without a single step.
    /// </summary>
    private static async Task<int> ReviewUnroll(ToggleForm form, string name, Action open, string folder, List<string> lines)
    {
        var steps = new List<(double At, float Value, bool Opening)>();
        long started = 0;
        Unroll.SteppedForReview = (unroll, value) =>
            steps.Add((Stopwatch.GetElapsedTime(started).TotalMilliseconds, value, unroll.OpeningForReview));

        PopupForm? Shown() => Application.OpenForms.OfType<PopupForm>().FirstOrDefault(popup => popup.Visible);

        async Task<List<(double At, float Value, bool Opening)>> Run(Action act, int wait = 700)
        {
            steps.Clear();
            started = Stopwatch.GetTimestamp();
            act();
            await Task.Delay(wait);
            return steps.ToList();
        }

        form.Activate();
        List<(double At, float Value, bool Opening)> there = await Run(open);
        Size size = Shown()?.Size ?? Size.Empty;

        // The window is kept in front here, which its popups have to be as well or they open behind it.
        bool inFront = Shown() is { } shown && Unroll.TopMostOf(form.Handle) == Unroll.TopMostOf(shown.Handle);
        List<(double At, float Value, bool Opening)> back = await Run(() => Shown()?.Close());

        await Run(open);
        await Run(() => Shown()?.Close(), 90);
        List<(double At, float Value, bool Opening)> turned = (await Run(open)).Where(step => step.Opening).ToList();
        await Run(() => Shown()?.Close());

        Motion.AllowedForReview = false;
        List<(double At, float Value, bool Opening)> still = await Run(open);
        Size without = Shown()?.Size ?? Size.Empty;
        still.AddRange(await Run(() => Shown()?.Close()));
        Motion.AllowedForReview = true;
        Unroll.SteppedForReview = null;

        float jump = there.Zip(there.Skip(1)).Concat(back.Zip(back.Skip(1)))
            .Select(pair => Math.Abs(pair.Second.Value - pair.First.Value)).DefaultIfEmpty(1).Max();

        bool continued = turned.Count > 0 && turned[0].Value > 0.1f;
        bool ok = there.Count >= 5 && back.Count >= 5 && there[^1].Value == 1 && back[^1].Value == 0
            && jump < 0.5f && continued && still.Count == 0
            && size == without && !size.IsEmpty && inFront;
        lines.Add($"{(ok ? "PASS" : "FAIL")} unroll {name}: {there.Count} frames in {there.LastOrDefault().At:0} ms, "
            + $"back {back.Count} in {back.LastOrDefault().At:0} ms (largest step {jump:0.00}), opened again "
            + $"{(turned.Count == 0 ? "not at all" : $"from {turned[0].Value:0.00}")}, movement off {still.Count}, size {size.Width}x{size.Height} and {without.Width}x{without.Height}, "
            + (inFront ? "in front" : "BEHIND the window"));

        object Phase(string phase, List<(double At, float Value, bool Opening)> run) => new
        {
            name = phase,
            frames = run.Select(step => new
            {
                t = step.At,
                boxes = new Dictionary<string, float[]> { ["popup"] = [0, 0, size.Width, step.Value * size.Height] },
            }),
        };

        File.WriteAllText(Path.Combine(folder, $"aura-motion-unroll-{name}.frames.json"), JsonSerializer.Serialize(new
        {
            surface = "unroll-" + name,
            size = $"{form.DeviceDpi} dpi",
            trigger = "popup",
            restores = false,
            elements = new Dictionary<string, object> { ["popup"] = new { name = "popup", parent = "", interactive = false } },
            phases = new[] { Phase("open", there), Phase("close", back) },
        }));
        return ok ? 0 : 1;
    }

    private static IEnumerable<Control> Parts(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(child => Parts(child).Prepend(child));

    private const BindingFlags AnyPart = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static void CallPart(Control control, string method, object argument) =>
        control.GetType().GetMethod(method, AnyPart, [argument.GetType()])!.Invoke(control, [argument]);

    private static void TurnPart(Select list, float target) =>
        ((Glide)typeof(Select).GetField("_turn", AnyPart)!.GetValue(list)!).To(target, Motion.Move);
}
#endif
