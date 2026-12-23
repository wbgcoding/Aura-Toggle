#if REVIEW
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AuraToggle;

internal static partial class Program
{
    [DllImport("user32.dll", EntryPoint = "SetCursorPos")]
    private static extern bool ReviewMoveCursor(int x, int y);

    [DllImport("user32.dll", EntryPoint = "mouse_event")]
    private static extern void ReviewMouse(uint flags, int dx, int dy, uint data, UIntPtr extra);

    /// <summary>
    /// "drag": drags the brightness slider back and forth with the real mouse, a move about
    /// every millisecond, with a short release between two drags so the switch of one ends in the middle of the
    /// next. Reports to <c>%TEMP%\aura-drag.txt</c> how long the read-out and the knob stood still
    /// while the mouse kept moving: for a static effect, an animated one, several quick drags
    /// that all fall into one long switch, and drags while the start lighting is still being sent.
    /// </summary>
    private static int ReviewDrag()
    {
        ApplicationConfiguration.Initialize();
        ToggleForm.ReviewDevices = ReviewControllers();
        (AuraSettings.Load() with { Animate = true }).Save();

        var form = new ToggleForm();
        var lines = new List<string>();
        int exitCode = 0;

        form.Shown += async (_, _) =>
        {
            form.TopMost = true;
            await Task.Delay(1500);

            foreach ((string name, byte mode, int switchMs, int dragMs) in new[]
                     {
                         ("static", AuraState.ModeStatic, 350, 900),
                         ("breathing", (byte)2, 350, 900),
                         ("quick drags", AuraState.ModeStatic, 900, 400),
                         ("start light", AuraState.ModeStatic, 1500, 400),
                     })
            {
                (Slider slider, Label value) = form.PrepareDragForReview(mode, switchMs);
                await Task.Delay(700);

                var changes = new List<long>();
                var knob = new List<long>();
                var text = new List<long>();
                double slowest = 0;
                EventHandler changed = (_, _) => changes.Add(Stopwatch.GetTimestamp());
                PaintEventHandler knobPainted = (_, _) => knob.Add(Stopwatch.GetTimestamp());
                PaintEventHandler textPainted = (_, _) => text.Add(Stopwatch.GetTimestamp());
                slider.ValueChanged += changed;
                slider.Paint += knobPainted;
                value.Paint += textPainted;
                form.ReviewRenderMs = ms => slowest = Math.Max(slowest, ms);

                Rectangle track = slider.RectangleToScreen(slider.ClientRectangle);
                if (name == "start light")
                {
                    form.StartLightingForReview();
                }

                List<(long From, long To)> drags = await Task.Run(() => DragForReview(track, dragMs));
                await Task.Delay(800);

                slider.ValueChanged -= changed;
                slider.Paint -= knobPainted;
                value.Paint -= textPainted;
                form.ReviewRenderMs = null;

                lines.Add($"{name,-11} values {changes.Count}  knob paints {knob.Count}  text paints {text.Count}  slowest end of switch {slowest:0.0} ms");
                foreach ((string what, List<long> times) in new[] { ("value", changes), ("knob", knob), ("text", text) })
                {
                    double[] gaps = drags.SelectMany(drag => Gaps(times, drag.From, drag.To)).OrderBy(gap => gap).ToArray();
                    double p95 = gaps[(int)(gaps.Length * 0.95)];
                    lines.Add($"  {what,-6} gap avg {gaps.Average(),5:0.0}  p95 {p95,5:0.0}  max {gaps[^1],5:0.0} ms  over 50 ms {gaps.Count(gap => gap > 50)}");
                    exitCode |= gaps[^1] > 80 ? 1 : 0;
                }
            }

            lines.Add(exitCode == 0 ? "PASS" : "FAIL");
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "aura-drag.txt"), lines);
            Environment.Exit(exitCode);
        };

        Application.Run(form);
        return exitCode;
    }

    /// <summary>Time between two updates inside a drag, its start and end included, so an update that never came counts.</summary>
    private static IEnumerable<double> Gaps(List<long> times, long from, long to)
    {
        long last = from;
        foreach (long at in times.Where(at => at > from && at < to).Append(to))
        {
            yield return Stopwatch.GetElapsedTime(last, at).TotalMilliseconds;
            last = at;
        }
    }

    private static List<(long From, long To)> DragForReview(Rectangle track, double lengthMs)
    {
        const uint down = 0x0002, up = 0x0004;
        var drags = new List<(long From, long To)>();
        int left = track.Left + (track.Width / 10);
        int span = track.Width * 8 / 10;
        int y = track.Top + (track.Height / 2);

        for (int drag = 0; drag < 8; drag++)
        {
            bool forward = drag % 2 == 0;
            ReviewMoveCursor(forward ? left : left + span, y);
            Thread.Sleep(20);
            ReviewMouse(down, 0, 0, 0, UIntPtr.Zero);
            long from = Stopwatch.GetTimestamp();

            // As often as a gaming mouse reports: about every millisecond, which Sleep cannot do.
            double at;
            while ((at = Stopwatch.GetElapsedTime(from).TotalMilliseconds) < lengthMs)
            {
                int offset = (int)(span * at / lengthMs);
                ReviewMoveCursor(forward ? left + offset : left + span - offset, y);
                long moved = Stopwatch.GetTimestamp();
                while (Stopwatch.GetElapsedTime(moved).TotalMilliseconds < 1)
                {
                    Thread.SpinWait(50);
                }
            }

            drags.Add((from, Stopwatch.GetTimestamp()));
            ReviewMouse(up, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(60);
        }

        return drags;
    }
}
#endif
