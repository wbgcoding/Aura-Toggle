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

                // Nothing reached the slider. Windows refuses a made-up pointer while a program with
                // higher rights is in front, so a window left open by someone else shows up here.
                if (changes.Count == 0)
                {
                    bool moves = ReviewMoveCursor(track.Left, track.Top) && Cursor.Position == track.Location;
                    _ = ReviewWindowProcess(ReviewForeground(), out uint owner);
                    using Process front = Process.GetProcessById((int)owner);
                    lines.Add($"no input: pointer {(moves ? "moves" : "BLOCKED")}, in front {front.ProcessName}, "
                        + $"slider visible {slider.Visible} enabled {slider.Enabled}");
                }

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
                    
                    // The VM's pointer itself pauses for up to 90 ms now and then; a slider that was
                    // taken away mid-drag stands still for the rest of it, 400 ms or more here.
                    exitCode |= gaps[^1] > 200 ? 1 : 0;
                }
            }

            foreach ((string name, byte mode, double everyMs) in new[]
                     {
                         ("1000 Hz static", AuraState.ModeStatic, 1.0),
                         ("1000 Hz breathing", (byte)2, 1.0),
                         ("8000 Hz static", AuraState.ModeStatic, 0.125),
                         ("8000 Hz breathing", (byte)2, 0.125),
                     })
            {
                (Slider slider, Label value) = form.PrepareDragForReview(mode, switchMs: 350);
                await Task.Delay(500);
                exitCode |= await ReviewSweep(form, slider, value, name, everyMs, lines);
            }

            lines.Add(exitCode == 0 ? "PASS" : "FAIL");
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "aura-drag.txt"), lines);
            Environment.Exit(exitCode);
        };

        Application.Run(form);
        return exitCode;
    }

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern IntPtr ReviewForeground();

    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    private static extern uint ReviewWindowProcess(IntPtr window, out uint process);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool ReviewPost(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// One long drag to and fro without letting go, reported as often as a fast mouse does. The
    /// VM's own pointer only moves 60 times a second, so the moves are posted, a new one only once
    /// the last was taken: Windows merges moves the same way, and like real ones they go ahead of
    /// painting. Counts how far the painted number is behind the mouse.
    /// </summary>
    private static async Task<int> ReviewSweep(Form form, Slider slider, Label value, string name, double everyMs, List<string> lines)
    {
        const double sweepMs = 400, lengthMs = 4000;
        IntPtr window = slider.Handle;
        int width = slider.Width, y = slider.Height / 2;
        int taken = 1, moves = 0;
        var text = new List<long>();
        var knob = new List<long>();
        var button = new List<double>();
        var behind = new List<double>();
        long from = 0;

        int XAt(double ms)
        {
            double phase = ms / sweepMs % 2;
            return (int)(width * (0.1 + (0.8 * (phase < 1 ? phase : 2 - phase))));
        }

        MouseEventHandler moved = (_, _) => { moves++; Volatile.Write(ref taken, 1); };
        PaintEventHandler knobPainted = (_, _) => knob.Add(Stopwatch.GetTimestamp());
        PaintEventHandler textPainted = (_, _) =>
        {
            text.Add(Stopwatch.GetTimestamp());
            double fraction = Math.Clamp((XAt(Stopwatch.GetElapsedTime(from).TotalMilliseconds) - 12.0) / (width - 24), 0, 1);
            int wanted = slider.Minimum + (int)Math.Round(fraction * (slider.Maximum - slider.Minimum));
            if (int.TryParse(new string(value.Text.Where(char.IsDigit).ToArray()), out int shown))
            {
                behind.Add(Math.Abs(shown - wanted));
            }
        };
        slider.MouseMove += moved;
        slider.Paint += knobPainted;
        value.Paint += textPainted;
        ((ToggleForm)form).ToggleForReview.PaintTimedForReview = button.Add;

        TimeSpan cpu = Process.GetCurrentProcess().TotalProcessorTime;
        IntPtr At(int x) => (IntPtr)((y << 16) | (x & 0xFFFF));
        from = Stopwatch.GetTimestamp();
        ReviewPost(window, 0x0201, 1, At(XAt(0)));
        long to = await Task.Run(() =>
        {
            double ms;
            while ((ms = Stopwatch.GetElapsedTime(from).TotalMilliseconds) < lengthMs)
            {
                if (Interlocked.Exchange(ref taken, 0) == 1)
                {
                    ReviewPost(window, 0x0200, 1, At(XAt(ms)));
                }

                long sent = Stopwatch.GetTimestamp();
                while (Stopwatch.GetElapsedTime(sent).TotalMilliseconds < everyMs)
                {
                    Thread.SpinWait(20);
                }
            }

            return Stopwatch.GetTimestamp();
        });
        ReviewPost(window, 0x0202, 0, At(XAt(lengthMs)));
        await Task.Delay(700);

        slider.MouseMove -= moved;
        slider.Paint -= knobPainted;
        value.Paint -= textPainted;
        ((ToggleForm)form).ToggleForReview.PaintTimedForReview = null;

        double worst = 0;
        lines.Add($"{name}: moves {moves}  button paints {button.Count} avg {button.DefaultIfEmpty().Average():0.00} ms  "
            + $"behind avg {behind.DefaultIfEmpty().Average():0.0} max {behind.DefaultIfEmpty().Max():0} %");
        foreach ((string what, List<long> times) in new[] { ("knob", knob), ("text", text) })
        {
            double[] gaps = Gaps(times, from, to).OrderBy(gap => gap).ToArray();
            worst = Math.Max(worst, gaps[^1]);
            lines.Add($"  {what,-6} paints {times.Count}  gap avg {gaps.Average(),5:0.0}  p95 {gaps[(int)(gaps.Length * 0.95)],5:0.0}  max {gaps[^1],5:0.0} ms");
        }

        return worst > 60 ? 1 : 0;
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
