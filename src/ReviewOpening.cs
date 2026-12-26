#if REVIEW
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
        Mark("click");
    }

    public static void Mark(string name)
    {
        if (Recording)
        {
            Reached.Add((name, Stopwatch.GetTimestamp()));
        }

        if (HoldStages > 0 && name is ("rolled out" or "whole" or "alone"))
        {
            System.Threading.Thread.Sleep(HoldStages);
        }
    }

    public static List<(string Name, double At)> Taken() =>
        Reached.Select(mark => (mark.Name, Stopwatch.GetElapsedTime(Reached[0].At, mark.At).TotalMilliseconds)).ToList();
}

internal static partial class Program
{
    /// <summary>The longest a popup may take from the click to its first moving picture, once warm and the first time.</summary>
    private const double FirstPictureMs = 100, FirstPictureColdMs = 160;

    /// <summary>The longest pause between two pictures of a movement.</summary>
    private const double LongestPauseMs = 40;

    /// <summary>
    /// "opening": how long every popup takes from the click until it starts to move, how evenly it
    /// moves and what it costs, the first time and again, with the big button animating behind it.
    /// Reports to <c>%TEMP%\aura-opening.txt</c>.
    /// </summary>
    private static int ReviewOpening()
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

            var popups = new (string Name, Action Open)[]
            {
                ("settings", form.OpenSettingsForReview),
                ("editor", form.OpenEditorForReview),
                ("list", form.ClickEffectsForReview),
                ("picker", form.OpenColourPickerForReview),
                ("rename", form.OpenRenameForReview),
            };

            foreach ((string name, Action open) in popups)
            {
                for (int round = 0; round < 3; round++)
                {
                    form.Activate();
                    OpeningMarks.Start();
                    open();
                    OpeningMarks.Mark("call returned");
                    await Task.Delay(round == 0 ? 1200 : 700);
                    List<(string Name, double At)> marks = OpeningMarks.Taken();
                    double[] frames = marks.Where(mark => mark.Name == "frame").Select(mark => mark.At).ToArray();
                    double first = frames.Length > 0 ? frames[0] : 9999;
                    double pause = frames.Zip(frames.Skip(1), (a, b) => b - a).DefaultIfEmpty(9999).Max();
                    bool ok = first <= (round == 0 ? FirstPictureColdMs : FirstPictureMs) && pause <= LongestPauseMs;
                    failures += ok ? 0 : 1;
                    lines.Add($"{(ok ? "PASS" : "FAIL")} {name} {(round == 0 ? "first time" : "again")}: moves after {first:0} ms, "
                        + $"{frames.Length} pictures, longest pause {pause:0} ms; "
                        + string.Join(", ", marks.Where(mark => mark.Name != "frame").Select(mark => $"{mark.Name} {mark.At:0}")));

                    Application.OpenForms.OfType<PopupForm>().FirstOrDefault(popup => popup.Visible)?.Close();
                    await Task.Delay(500);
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
