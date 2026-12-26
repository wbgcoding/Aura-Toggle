using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Xunit;

namespace AuraToggle.Tests;

/// <summary>Popups that are put away instead of closed, and the rows under the button.</summary>
[Trait(Layer.Name, Layer.UI)]
public class PopupReuseTests
{
    private static void OnSta(Action act)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Motion.AllowedForReview = false;
                act();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null)
        {
            throw new InvalidOperationException(failure.Message, failure);
        }
    }

    private static Form Host() => new()
    {
        StartPosition = FormStartPosition.Manual,
        Location = new Point(-4000, -4000),
        ShowInTaskbar = false,
    };

    [Fact]
    public void A_kept_popup_opens_again_after_closing_and_leaves_once_each_time() => OnSta(() =>
    {
        using Form host = Host();
        host.Show();
        using var editor = new CustomPresetEditor(null, Program.ReviewControllers(), AuraState.Load()) { Kept = true };
        int left = 0;
        editor.Departed += (_, _) => left++;

        for (int round = 1; round <= 3; round++)
        {
            editor.Open(new Point(-4000, -4000), host);
            Assert.True(editor.IsOpen);
            IntPtr window = editor.Handle;
            editor.Close();
            Assert.False(editor.IsDisposed);
            Assert.False(editor.IsOpen);
            Assert.Equal(window, editor.Handle);
            Assert.Equal(round, left);

            // Closed while it is put away: nothing left to do.
            editor.Close();
            Assert.Equal(round, left);
        }
    });

    [Fact]
    public void A_popup_that_is_not_kept_closes_for_good() => OnSta(() =>
    {
        using Form host = Host();
        host.Show();
        var editor = new CustomPresetEditor(null, Program.ReviewControllers(), AuraState.Load());
        int left = 0;
        editor.Departed += (_, _) => left++;
        editor.Open(new Point(-4000, -4000), host);
        editor.Close();
        Assert.True(editor.IsDisposed);
        Assert.Equal(1, left);
    });

    [Fact]
    public void Closing_the_window_closes_a_kept_popup_too() => OnSta(() =>
    {
        Form host = Host();
        host.Show();
        using var editor = new CustomPresetEditor(null, Program.ReviewControllers(), AuraState.Load()) { Kept = true };
        int left = 0;
        int ended = 0;
        editor.Departed += (_, _) => left++;
        editor.PreviewEnded += (_, _) => ended++;
        editor.Open(new Point(-4000, -4000), host);
        editor.Close();
        host.Close();
        Assert.True(host.IsDisposed);
        Assert.Equal(1, left);
        Assert.Equal(1, ended);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_window_that_stays_after_all_leaves_its_popups_as_they_were(bool open) => OnSta(() =>
    {
        using Form host = Host();
        host.Show();
        using var editor = new CustomPresetEditor(null, Program.ReviewControllers(), AuraState.Load()) { Kept = true };
        editor.BuildAhead(host).Count();
        if (open)
        {
            editor.Open(new Point(-4000, -4000), host);
        }

        FormClosingEventHandler stay = (_, e) => e.Cancel = true;
        host.FormClosing += stay;
        host.Close();
        Assert.False(host.IsDisposed);
        Assert.Equal(open, editor.IsOpen);

        int previews = 0;
        editor.PreviewRequested += (_, _) => previews++;
        editor.Close();
        editor.Open(new Point(-4000, -4000), host);
        Assert.True(editor.IsOpen);
        Assert.True(previews > 0);
        host.FormClosing -= stay;
    });

    [Fact]
    public void An_editor_put_away_no_longer_shows_anything_on_the_board() => OnSta(() =>
    {
        using Form host = Host();
        host.Show();
        using var editor = new CustomPresetEditor(null, Program.ReviewControllers(), AuraState.Load()) { Kept = true };
        int previews = 0;
        editor.PreviewRequested += (_, _) => previews++;
        editor.Open(new Point(-4000, -4000), host);
        SendMessage(All(editor).OfType<Slider>().First().Handle, 0x0100, 0x25, 0); // WM_KEYDOWN, VK_LEFT
        editor.Close();
        int shown = previews;
        long until = Environment.TickCount64 + 700;
        while (Environment.TickCount64 < until)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }

        Assert.Equal(shown, previews);
    });

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    [Fact]
    public void Building_ahead_creates_every_window_without_showing_any() => OnSta(() =>
    {
        using Form host = Host();
        host.Show();
        using var editor = new CustomPresetEditor(null, Program.ReviewControllers(), AuraState.Load()) { Kept = true };
        Assert.True(editor.BuildAhead(host).Count() > 10);
        Assert.False(editor.Visible);
        Assert.All(All(editor), inner => Assert.True(inner.IsHandleCreated));
        Assert.Empty(editor.BuildAhead(host).Skip(1));
    });

    [Fact]
    public void An_editor_loaded_again_shows_the_other_preset_and_then_a_blank_one() => OnSta(() =>
    {
        var devices = Program.ReviewControllers();
        var preset = new CustomPreset("Evening", devices
            .SelectMany(device => device.Channels.Select(channel => new CustomPresetEntry(
                device.Key, channel.Index, "x", AuraPresets.All.First(p => p.UsesColour).Mode, 10, 20, 30, 40)))
            .ToList());

        using var editor = new CustomPresetEditor(null, devices, AuraState.Load());
        string blank = editor.ReviewTexts();
        editor.Refill(preset, AuraState.Load());
        Assert.StartsWith(Strings.CustomPresetEdit, editor.ReviewTexts());
        Assert.Equal("Evening", NameIn(editor));
        editor.Refill(null, AuraState.Load());
        Assert.Equal(blank, editor.ReviewTexts());
        Assert.Equal("", NameIn(editor));
    });

    [Fact]
    public void The_settings_take_up_what_is_stored_when_loaded_again() => OnSta(() =>
    {
        AuraSettings before = AuraSettings.Load() with { MinimiseOnClose = false, HotkeyEnabled = false };
        using var panel = new SettingsPopup(before);
        int changes = 0;
        panel.Changed += (_, _) => changes++;
        ToggleSwitch[] switches = All(panel).OfType<ToggleSwitch>().ToArray();
        bool first = switches[0].Checked;
        panel.Refill(before with { MinimiseOnClose = true, HotkeyEnabled = true });
        Assert.False(first);
        Assert.True(switches[0].Checked);
        Assert.True(panel.Settings.HotkeyEnabled);
        Assert.Equal(0, changes);
    });

    /// <summary>Every move of a row is a call to Windows that takes milliseconds on a busy desktop:
    /// a panel whose rows went there and back on each opening took a second to appear.</summary>
    [Fact]
    public void Opening_the_settings_again_moves_no_row() => OnSta(() =>
    {
        using Form host = Host();
        host.Show();
        AuraSettings settings = AuraSettings.Load() with { HotkeyEnabled = true };
        using var panel = new SettingsPopup(settings) { Kept = true };
        panel.Open(new Point(-3600, -4000), host);
        panel.Close();
        int moves = 0;
        foreach (Control row in All(panel).Where(control => control.Parent is Layout))
        {
            row.LocationChanged += (_, _) => moves++;
        }

        panel.Refill(settings);
        panel.Open(new Point(-3600, -4000), host);
        Assert.True(panel.IsOpen);
        Assert.Equal(0, moves);
    });

    [Fact]
    public void A_row_switched_on_while_the_settings_are_away_is_there_next_time() => OnSta(() =>
    {
        using Form host = Host();
        host.Show();
        AuraSettings settings = AuraSettings.Load() with { HotkeyEnabled = false };
        using var panel = new SettingsPopup(settings) { Kept = true };
        panel.Open(new Point(-3600, -4000), host);
        int without = panel.Height;
        int shown = All(panel).Count(control => control.Visible);
        panel.Close();

        panel.Refill(settings with { HotkeyEnabled = true });
        panel.Open(new Point(-3600, -4000), host);
        Assert.Equal(shown + 1, All(panel).Count(control => control.Visible));
        Assert.True(panel.Height > without);
        panel.Close();

        panel.Refill(settings);
        panel.Open(new Point(-3600, -4000), host);
        Assert.Equal(shown, All(panel).Count(control => control.Visible));
        Assert.Equal(without, panel.Height);
    });

    private static string NameIn(Control outer) => All(outer).OfType<TextField>().Single().Text;

    private static System.Collections.Generic.IEnumerable<Control> All(Control outer) =>
        outer.Controls.Cast<Control>().SelectMany(inner => All(inner).Prepend(inner));

    [Fact]
    public void Rows_come_out_without_moving_and_only_the_edge_travels()
    {
        var curtain = new Curtain();
        curtain.Aim(showChips: true, showBrightness: true, chips: 44, brightness: 50);
        curtain.MoveTo(0);
        Assert.Equal((44, 0), (curtain.Top, curtain.Height));
        curtain.MoveTo(0.5f);
        Assert.Equal((44, 47), (curtain.Top, curtain.Height));
        curtain.MoveTo(1);
        Assert.Equal((44, 94), (curtain.Top, curtain.Height));

        curtain.Aim(showChips: false, showBrightness: false, chips: 44, brightness: 50);
        curtain.MoveTo(0.5f);
        Assert.Equal((44, 47), (curtain.Top, curtain.Height));
    }

    [Fact]
    public void Brightness_alone_starts_at_the_top_and_makes_room_for_the_chips()
    {
        var curtain = new Curtain();
        curtain.Aim(showChips: false, showBrightness: true, chips: 44, brightness: 50);
        curtain.MoveTo(1);
        Assert.Equal((0, 50), (curtain.Top, curtain.Height));
        curtain.Aim(showChips: true, showBrightness: true, chips: 44, brightness: 50);
        curtain.MoveTo(0.5f);
        Assert.Equal((22, 72), (curtain.Top, curtain.Height));
    }

    [Fact]
    public void A_new_goal_on_the_way_carries_on_from_there()
    {
        var curtain = new Curtain();
        curtain.Aim(true, true, 44, 50);
        curtain.MoveTo(0.4f);
        int reached = curtain.Height;
        curtain.Aim(false, false, 44, 50);
        curtain.MoveTo(0);
        Assert.Equal(reached, curtain.Height);
    }

    [Theory]
    [InlineData(100, 101, true)]
    [InlineData(101, 101, true)]
    [InlineData(102, 101, false)]
    [InlineData(int.MaxValue, int.MinValue, true)]
    [InlineData(0, int.MaxValue, false)]
    public void A_press_made_before_the_list_closed_is_the_one_that_closed_it(int pressed, int closed, bool expected) =>
        Assert.Equal(expected, ReopenGuard.Precedes(pressed, closed));

    [Fact]
    public void A_movement_waits_for_a_hitch_instead_of_skipping_it()
    {
        var pace = default(Pace);
        pace.Start(1000);
        pace.Advance(1008);
        Assert.Equal(8, pace.Done, 3);
        pace.Advance(1500);
        Assert.Equal(8 + Pace.LongestStepMs, pace.Done, 3);
        pace.Advance(1400);
        Assert.Equal(8 + Pace.LongestStepMs, pace.Done, 3);
        pace.Advance(1508);
        Assert.Equal(16 + Pace.LongestStepMs, pace.Done, 3);
    }
}
