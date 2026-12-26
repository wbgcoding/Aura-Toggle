#if REVIEW
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>Surface tool only: when each stage of a popup opening was reached, see <c>-review opening</c>.</summary>
internal static class OpeningMarks
{
    private static readonly List<(string Name, long At)> Reached = new();

    public static bool Recording { get; set; }

    /// <summary>How long every stage of the hand-over from the moving picture to the popup itself
    /// stands still, in milliseconds, so that a recording shows each of them.</summary>
    public static int HoldStages { get; set; }

    public static void Start()
    {
        Reached.Clear();
        WindowCalls.Clear();
        Mark("click");
    }

    public static void Mark(string name)
    {
        if (Recording)
        {
            Reached.Add((name == "frame" || !WindowCalls.Counting ? name : $"{name} [{WindowCalls.Moves} moves]", Stopwatch.GetTimestamp()));
        }

        if (HoldStages > 0 && name is ("rolled out" or "whole" or "alone"))
        {
            System.Threading.Thread.Sleep(HoldStages);
        }
    }

    /// <summary>Milliseconds since the click.</summary>
    public static double SinceClick => Stopwatch.GetElapsedTime(Reached[0].At).TotalMilliseconds;

    public static List<(string Name, double At)> Taken() =>
        Reached.Select(mark => (mark.Name, Stopwatch.GetElapsedTime(Reached[0].At, mark.At).TotalMilliseconds)).ToList();
}

/// <summary>
/// Surface tool only: makes every window that is created, moved or resized take as long as on a
/// desktop with many programs open, and counts them. The test VM does each in microseconds, so a
/// panel that rearranges itself on opening looks instant there and takes a second in real use.
/// </summary>
internal static class WindowCalls
{
    /// <summary>Measured on such a desktop: 3 to 5 ms for each move, 4 to 9 ms for each window made.</summary>
    private const double MoveMs = 4, CreateMs = 6;

    private static HookProc? _hook;

    public static bool Counting => _hook != null;

    public static int Moves { get; private set; }

    /// <summary>What was moved since the click, in order.</summary>
    public static List<string> Moved { get; } = new();

    public static void Clear()
    {
        Moves = 0;
        Moved.Clear();
    }

    public static void SlowDown()
    {
        _hook = OnMessage;
        SetWindowsHookEx(4, _hook, IntPtr.Zero, GetCurrentThreadId()); // WH_CALLWNDPROC
    }

    private static IntPtr OnMessage(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int message = Marshal.ReadInt32(lParam, IntPtr.Size * 2);
            if (message is 0x0046 or 0x0001) // WM_WINDOWPOSCHANGING, WM_CREATE
            {
                Moves++;
                IntPtr window = Marshal.ReadIntPtr(lParam, IntPtr.Size * 3);
                Moved.Add($"{(message == 1 ? "create " : "")}{Control.FromHandle(window)?.GetType().Name ?? "?"} \"{Control.FromHandle(window)?.Text}\" {(message == 1 ? "" : Place(Marshal.ReadIntPtr(lParam)))} {Caller()}");
                long start = Stopwatch.GetTimestamp();
                while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < (message == 1 ? CreateMs : MoveMs))
                {
                }
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    /// <summary>Where a window is asked to go, from the WINDOWPOS sent along.</summary>
    private static string Place(IntPtr position)
    {
        int At(int index) => Marshal.ReadInt32(position, (IntPtr.Size * 2) + (index * 4));
        return $"{At(0)},{At(1)} {At(2)}x{At(3)} flags {At(4):X}";
    }

    /// <summary>The innermost functions of this program that led to the call.</summary>
    private static string Caller() => string.Join(" < ", new StackTrace().GetFrames()
        .Select(frame => frame.GetMethod())
        .Where(method => method?.DeclaringType?.Namespace == nameof(AuraToggle) && method.DeclaringType != typeof(WindowCalls)
            && method.Name is not "WndProc")
        .Take(4)
        .Select(method => method!.Name));

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowsHookEx(int kind, HookProc proc, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}

internal static partial class Program
{
    /// <summary>The longest a popup may take from the click to its first moving picture, once warm and the first time.</summary>
    private const double FirstPictureMs = 100, FirstPictureColdMs = 160;

    /// <summary>The longest pause between two pictures of a movement.</summary>
    private const double LongestPauseMs = 40;

    /// <summary>The same two where every window call is slow.</summary>
    private const double FirstPictureBusyMs = 160, LongestPauseBusyMs = 65;

    /// <summary>
    /// "opening": how long every popup takes from the click until it starts to move, how evenly it
    /// moves and what it costs, the first time and again, with the big button animating behind it.
    /// "opening busy" does it with every window call as slow as on a full desktop, see <see cref="WindowCalls"/>.
    /// Reports to <c>%TEMP%\aura-opening.txt</c>.
    /// </summary>
    private static int ReviewOpening(string what)
    {
        ApplicationConfiguration.Initialize();
        ToggleForm.ReviewDevices = ReviewControllers();
        Motion.AllowedForReview = true;
        (AuraSettings.Load() with { Animate = true }).Save();

        var form = new ToggleForm();
        var lines = new List<string>();
        int failures = 0;

        form.Shown += async (_, _) =>
        {
            form.TopMost = true;
            await Task.Delay(2500);
            form.ToggleForReview.Show(true, 5, System.Drawing.Color.Red);
            await Task.Delay(300);
            OpeningMarks.Recording = true;
            if (what == "busy")
            {
                WindowCalls.SlowDown();
            }

            var popups = new (string Name, Action Open)[]
            {
                ("settings", form.OpenSettingsForReview),
                ("editor", form.OpenEditorForReview),
                ("list", form.ClickEffectsForReview),
                ("picker", form.OpenColourPickerForReview),
                ("rename", form.OpenRenameForReview),
            };

            // The gear turns beside the panel: started before the panel is ready, it stands still on the way.
            var turns = new List<double>();
            Glide.SteppedForReview = (glide, control) =>
            {
                if (control is GlyphButton && glide.Name == "turn")
                {
                    turns.Add(OpeningMarks.SinceClick);
                }
            };

            void ExpectTurn(string name)
            {
                double pause = turns.Zip(turns.Skip(1), (a, b) => b - a).DefaultIfEmpty(9999).Max();
                bool ok = turns.Count >= 5 && pause <= (WindowCalls.Counting ? LongestPauseBusyMs : LongestPauseMs);
                failures += ok ? 0 : 1;
                lines.Add($"{(ok ? "PASS" : "FAIL")} {name}: gear turns from {turns.FirstOrDefault():0} to {turns.LastOrDefault():0} ms, "
                    + $"{turns.Count} steps, longest pause {pause:0} ms: {string.Join(" ", turns.Select(at => $"{at:0}"))}");
            }

            foreach ((string name, Action open) in popups)
            {
                for (int round = 0; round < 3; round++)
                {
                    form.Activate();
                    OpeningMarks.Start();
                    turns.Clear();
                    open();
                    OpeningMarks.Mark("call returned");
                    await Task.Delay(round == 0 ? 1200 : 700);
                    List<(string Name, double At)> marks = OpeningMarks.Taken();
                    double[] frames = marks.Where(mark => mark.Name == "frame").Select(mark => mark.At).ToArray();
                    double first = frames.Length > 0 ? frames[0] : 9999;
                    double pause = frames.Zip(frames.Skip(1), (a, b) => b - a).DefaultIfEmpty(9999).Max();
                    bool ok = WindowCalls.Counting
                        ? first <= FirstPictureBusyMs && pause <= LongestPauseBusyMs
                        : first <= (round == 0 ? FirstPictureColdMs : FirstPictureMs) && pause <= LongestPauseMs;
                    failures += ok ? 0 : 1;
                    lines.Add($"{(ok ? "PASS" : "FAIL")} {name} {(round == 0 ? "first time" : "again")}: moves after {first:0} ms, "
                        + $"{frames.Length} pictures, longest pause {pause:0} ms; "
                        + string.Join(", ", marks.Where(mark => mark.Name != "frame").Select(mark => $"{mark.Name} {mark.At:0}")));
                    if (WindowCalls.Counting)
                    {
                        lines.AddRange(WindowCalls.Moved.Select(moved => "    " + moved));
                    }

                    if (name == "settings")
                    {
                        ExpectTurn($"{name} opening");
                    }

                    OpeningMarks.Start();
                    turns.Clear();
                    Application.OpenForms.OfType<PopupForm>().FirstOrDefault(popup => popup.Visible)?.Close();
                    await Task.Delay(500);
                    if (name == "settings")
                    {
                        ExpectTurn($"{name} closing");
                    }
                }
            }

            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "aura-opening.txt"), lines);
            Environment.Exit(failures == 0 ? 0 : 1);
        };

        Application.Run(form);
        return failures == 0 ? 0 : 1;
    }
}
#endif
