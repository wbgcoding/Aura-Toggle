#if REVIEW
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AuraToggle;

internal static partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowInfo
    {
        public int Size;
        public Rect Window;
        public Rect Client;
        public int Style;
        public int ExStyle;
        public int Status;
        public int BorderX;
        public int BorderY;
        public ushort Atom;
        public ushort Version;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowInfo(IntPtr window, ref WindowInfo info);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int size);

    [DllImport("user32.dll", EntryPoint = "GetActiveWindow")]
    private static extern IntPtr ActiveWindowOfThread();

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int x, int y, uint data, UIntPtr extra);

    private const int ActiveCaption = 0x0001;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;

    /// <summary>
    /// "-review caption": opens the real window against stand-in controllers, then opens the effect
    /// list and closes it again each way a user does (Escape, picking a row, a click back on the
    /// window) and reads the title bar after every step, both as Windows keeps it (the active
    /// caption flag) and as it is drawn (how dark the title text is). The caption has to stay active
    /// throughout: the list belongs to the window. PASS/FAIL to %TEMP%\aura-caption.txt, exit 1 on
    /// any FAIL.
    /// </summary>
    private static int ReviewCaption()
    {
        ToggleForm.ReviewDevices = ReviewControllers();

        // Every message that can repaint or move the window, interleaved with the steps below.
        string trace = Path.Combine(Path.GetTempPath(), "aura-caption-trace.txt");
        File.Delete(trace);
        Environment.SetEnvironmentVariable("AURA_TRACE", trace);

        var form = new ToggleForm();
        var lines = new List<string>();
        int failures = 0;

        void Check(string step)
        {
            var info = new WindowInfo { Size = Marshal.SizeOf<WindowInfo>() };
            GetWindowInfo(form.Handle, ref info);
            bool flag = (info.Status & ActiveCaption) != 0;
            int ink = TitleInk(form);
            IntPtr foreground = GetForegroundWindow();
            GetWindowThreadProcessId(foreground, out uint process);
            var className = new System.Text.StringBuilder(256);
            GetClassName(foreground, className, className.Capacity);
            string owner = foreground == form.Handle ? "window"
                : Control.FromHandle(foreground) is Form other ? other.GetType().Name
                : process == Environment.ProcessId ? $"own window {className}"
                : $"another program ({className})";

            // The flag alone is not enough: DWM can draw the caption from its own idea of activation.
            bool ok = flag && ink < 90;
            failures += ok ? 0 : 1;
            lines.Add($"{(ok ? "PASS" : "FAIL")} {step}: caption flag {(flag ? "active" : "inactive")}, " +
                      $"title ink {ink}, foreground {owner}, thread active " +
                      $"{(ActiveWindowOfThread() == form.Handle ? "window" : ActiveWindowOfThread() == IntPtr.Zero ? "none" : "popup")}");
        }

        async Task Step(string name, Action act, bool? popupOpen = null)
        {
            File.AppendAllText(trace, $"=== {name}{Environment.NewLine}");
            act();
            await Task.Delay(600);
            Check(name);

            foreach (Form f in Application.OpenForms)
            {
                if (f is ErrorDialog && f.Visible)
                {
                    var texts = new List<string>();
                    void Collect(Control c)
                    {
                        if (!string.IsNullOrWhiteSpace(c.Text) && c is not Form) texts.Add(c.Text.Replace(Environment.NewLine, " | "));
                        foreach (Control child in c.Controls) Collect(child);
                    }

                    Collect(f);
                    lines.Add($"     error dialog open: {string.Join(" / ", texts)}");
                }
            }

            if (popupOpen is bool expected)
            {
                bool open = false;
                foreach (Form f in Application.OpenForms)
                {
                    open |= f is PopupForm and not ErrorDialog && f.Visible;
                }

                bool ok = open == expected;
                failures += ok ? 0 : 1;
                lines.Add($"{(ok ? "PASS" : "FAIL")} {name}: popup {(open ? "open" : "closed")}, expected {(expected ? "open" : "closed")}");
            }
        }

        form.Shown += async (_, _) =>
        {
            await Task.Delay(800);

            // At the top of the screen, so the effect list drops below its drop down as it does
            // on a full-height desktop; flipped above it, the list covers the drop down and a
            // second click on it picks a row instead.
            Rectangle area = Screen.FromControl(form).WorkingArea;
            form.Location = new Point(form.Left, area.Top + form.Scaled(8));
            await Task.Delay(300);

            SetForegroundWindow(form.Handle);
            form.Activate();
            await Task.Delay(400);
            Check("start");

            await Step("list open", form.ClickEffectsForReview);
            await Step("list closed by Escape", () => SendKeys.SendWait("{ESC}"));

            static void ClickAt(Point at)
            {
                Cursor.Position = at;
                mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
                mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
            }

            // An empty spot of the client area, low on the right: the list hangs down on the
            // left, under the drop down it opened from.
            void ClickWindow() => ClickAt(form.PointToScreen(
                new Point(form.ClientSize.Width - form.Scaled(4), form.ClientSize.Height - form.Scaled(4))));

            void ClickDropDown()
            {
                Rectangle box = form.EffectsOnScreenForReview;
                ClickAt(new Point(box.Left + (box.Width / 2), box.Top + (box.Height / 2)));
            }

            // Without a list open first: proves the click lands on the window at all.
            await Step("a click on the window, no list open", ClickWindow);

            await Step("list open again", form.ClickEffectsForReview);
            await Step("list closed by a click on the window", ClickWindow);

            await Step("list opened by a real click on its drop down", ClickDropDown, popupOpen: true);
            await Step("list closed by a second click on its drop down", ClickDropDown, popupOpen: false);
            await Step("list opened by a third click on its drop down", ClickDropDown, popupOpen: true);
            await Step("list closed by Escape", () => SendKeys.SendWait("{ESC}"), popupOpen: false);

            // The settings panel around its own drop down: it stays while the list closes back into
            // it, and goes once another program has the focus.
            SettingsPopup? Panel() => Application.OpenForms.OfType<SettingsPopup>().FirstOrDefault(popup => popup.Visible);
            void Expect(string name, bool open)
            {
                bool ok = Panel() != null == open;
                failures += ok ? 0 : 1;
                lines.Add($"{(ok ? "PASS" : "FAIL")} {name}: settings {(Panel() != null ? "open" : "closed")}");
            }

            GlyphButton gear = Parts(form).OfType<GlyphButton>().First();
            await Step("settings opened", () => CallPart(gear, "OnClick", EventArgs.Empty), popupOpen: true);
            await Step("always on top flipped", () => Panel()?.FlipForReview("ontop"), popupOpen: true);
            await Step("always on top flipped back", () => Panel()?.FlipForReview("ontop"), popupOpen: true);
            void OpenStartList()
            {
                if (Panel() is SettingsPopup panel)
                {
                    Parts(panel).OfType<Select>().First().ClickForReview();
                }
            }

            await Step("start lighting list opened", OpenStartList);
            await Step("start lighting list closed by Escape", () => SendKeys.SendWait("{ESC}"));
            Expect("after its list closed by Escape", open: true);
            if (Panel() != null)
            {
                OpenStartList();
                await Task.Delay(600);
                SetForegroundWindow(GetShellWindow());
                await Task.Delay(600);
                Expect("after a change to another program with its list open", open: false);
            }

            await Step("back to the window by a click", ClickWindow, popupOpen: false);

            Point ChipCentre()
            {
                Rectangle chip = form.CustomChipOnScreenForReview;
                return new Point(chip.Left + (chip.Width / 2), chip.Top + (chip.Height / 2));
            }

            void ClickChip() => ClickAt(ChipCentre());

            await Step("colour picker opened by its chip", ClickChip, popupOpen: true);
            // A screen too short for the picker below its chip pushes it up over the chip, and the
            // second click then lands in the picker: nothing to prove here on such a screen.
            if (Control.FromChildHandle(WindowFromPoint(ChipCentre())) is ColourStrip)
            {
                await Step("colour picker closed by a second click on its chip", ClickChip, popupOpen: false);
            }
            else
            {
                lines.Add("SKIP colour picker closed by a second click on its chip: the picker covers its chip on this screen");
                SendKeys.SendWait("{ESC}");
                await Task.Delay(400);
            }

            // Last: picking a row applies it to the stand-in controllers, which have no hardware
            // behind them and answer a moment later with an error dialog that would take the
            // focus from every step after this one.
            await Step("list open again", form.ClickEffectsForReview);
            await Step("list closed by picking a row", () => SendKeys.SendWait("{ENTER}"), popupOpen: false);

            int skipped = lines.FindAll(line => line.StartsWith("SKIP", StringComparison.Ordinal)).Count;
            string skips = skipped > 0 ? $", {skipped} SKIP" : "";
            lines.Add(failures == 0 ? $"all PASS{skips}" : $"{failures} FAIL{skips}");
            string report = string.Join(Environment.NewLine, lines);
            WriteLine(report);
            try
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "aura-caption.txt"), report);
            }
            catch (Exception ex) when (AuraFiles.IsExpected(ex))
            {
                // The verdict is on stdout as well.
            }

            Application.Exit();
        };

        Application.Run(form);
        return failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// The darkest pixel of the title text, read off the window as DWM draws it: near black while
    /// the caption is active, a light grey while it is not (light theme; dark draws the other way
    /// round, which this does not cover).
    /// </summary>
    private static int TitleInk(Form form)
    {
        Rectangle visible = VisibleBounds(form);
        using var layer = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppRgb);
        using (Graphics g = Graphics.FromImage(layer))
        {
            IntPtr hdc = g.GetHdc();
            try
            {
                PrintWindow(form.Handle, hdc, RenderFullContent);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }

        // The title text: right of the icon, inside the caption band above the client area.
        Point client = form.PointToScreen(Point.Empty);
        int left = visible.Left - form.Left + form.Scaled(40);
        int top = visible.Top - form.Top + form.Scaled(6);
        int bottom = client.Y - form.Top - form.Scaled(6);
        int right = Math.Min(left + form.Scaled(100), layer.Width);

        int darkest = 255;
        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                Color c = layer.GetPixel(x, y);
                darkest = Math.Min(darkest, (c.R + c.G + c.B) / 3);
            }
        }

        return darkest;
    }
}
#endif
