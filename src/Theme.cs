using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// Every fixed distance a surface sets, kept as the call that produced it so a display-scale
/// change can run them all again at the new scale. The main window computes its metrics in one
/// place and calls that method again (<c>ApplyScaledMetrics</c>); a panel that builds its rows
/// through helpers has them spread over the construction instead and records them here as it
/// goes. Recomputed from the 96 dpi constants every time, never scaled from whatever is there
/// now, so a trip to another display and back lands on the same numbers it started with.
/// </summary>
internal sealed class ScaledMetrics
{
    private readonly List<Action> _metrics = new();

    /// <summary>Applies one metric now and keeps it for the next display-scale change.</summary>
    public void Add(Action metric)
    {
        _metrics.Add(metric);
        metric();
    }

    public void Reapply()
    {
        foreach (Action metric in _metrics)
        {
            metric();
        }
    }
}

/// <summary>Colours and drawing helpers, following the Windows light or dark theme.</summary>
internal static class Theme
{
    /// <summary>
    /// What a colour means, rather than what it is. Both palettes are listed in this order, so a
    /// control's current colour is enough to tell which role it was given, which is what lets
    /// a whole window be re-coloured after Windows switches theme.
    /// </summary>
    internal enum Role
    {
        Background,
        Surface,
        SurfaceHover,
        Border,
        Text,
        TextMuted,
        Accent,
        AccentSoft,
        Neutral,
        NeutralSoft,
        Danger,

        // Last on purpose: in the light theme it is the same white as Surface, and a fill has to
        // find Surface first.
        OnAccent,
    }

    internal static readonly Color[] DarkPalette =
    {
        Color.FromArgb(32, 33, 36),    // Background
        Color.FromArgb(45, 47, 51),    // Surface
        Color.FromArgb(54, 56, 61),    // SurfaceHover
        Color.FromArgb(62, 65, 70),    // Border
        Color.FromArgb(235, 237, 240), // Text
        Color.FromArgb(150, 156, 163), // TextMuted
        Color.FromArgb(90, 150, 255),  // Accent
        Color.FromArgb(43, 55, 78),    // AccentSoft
        Color.FromArgb(68, 71, 77),    // Neutral
        Color.FromArgb(61, 64, 70),    // NeutralSoft: lighter than Surface/SurfaceHover so a
                                       // filled button stays visible against the popup background
        Color.FromArgb(255, 150, 143), // Danger
        Color.FromArgb(14, 20, 32),    // OnAccent: white on this blue would only reach 2.9:1
    };

    internal static readonly Color[] LightPalette =
    {
        Color.FromArgb(250, 250, 251), // Background
        Color.White,                   // Surface
        Color.FromArgb(243, 244, 246), // SurfaceHover
        Color.FromArgb(222, 225, 230), // Border
        Color.FromArgb(24, 26, 31),    // Text
        Color.FromArgb(94, 101, 112),  // TextMuted
        Color.FromArgb(37, 99, 235),   // Accent
        Color.FromArgb(234, 240, 254), // AccentSoft
        Color.FromArgb(140, 147, 158), // Neutral
        Color.FromArgb(227, 229, 233), // NeutralSoft
        Color.FromArgb(192, 36, 36),   // Danger
        Color.White,                   // OnAccent
    };

    /// <summary>
    /// The palette for a Windows contrast theme: the user's own colours and nothing else, apart
    /// from the marks behind a chosen row, which are mixed from two of them. Roles that share a
    /// colour differ in the last bits of blue, invisible to the eye, so that each can still be
    /// told apart when the window is re-coloured on the way back.
    /// </summary>
    internal static Color[] ContrastPalette(Color window, Color text, Color highlight, Color onHighlight)
    {
        static Color Mark(Color colour, int bits) => Color.FromArgb(colour.R, colour.G, colour.B ^ bits);

        return new[]
        {
            Mark(window, 0),                     // Background
            Mark(window, 1),                     // Surface
            Mark(Blend(window, highlight, 0.15), 0), // SurfaceHover
            Mark(text, 1),                       // Border
            Mark(text, 0),                       // Text
            Mark(text, 2),                       // TextMuted
            Mark(highlight, 0),                  // Accent
            Mark(Blend(window, highlight, 0.25), 1), // AccentSoft
            Mark(text, 3),                       // Neutral
            Mark(Blend(window, text, 0.15), 2),  // NeutralSoft
            Mark(text, 4),                       // Danger
            Mark(onHighlight, 0),                // OnAccent
        };
    }

#if REVIEW
    /// <summary>Surface tool only: shows the contrast palette without switching Windows over.</summary>
    internal static bool ContrastForReview { private get; set; }
#else
    private const bool ContrastForReview = false;
#endif

    /// <summary>Whether a Windows contrast theme is on.</summary>
    public static bool Contrast => SystemInformation.HighContrast || ContrastForReview;

    private static Color[] ChoosePalette()
    {
#if REVIEW
        if (ContrastForReview)
        {
            return ContrastPalette(Color.Black, Color.White, Color.FromArgb(26, 235, 255), Color.Black);
        }
#endif

        return SystemInformation.HighContrast
            ? ContrastPalette(SystemColors.Window, SystemColors.WindowText, SystemColors.Highlight,
                SystemColors.HighlightText)
            : SystemDark() ? DarkPalette : LightPalette;
    }

    /// <summary>
    /// The roles a text colour may hold. White is the light theme's surface and also the label
    /// of a filled accent button, so translating a foreground has to stay out of the fills.
    /// </summary>
    private static readonly Role[] InkRoles = 
    {
        Role.Text, Role.TextMuted, Role.Accent, Role.Danger, Role.OnAccent,
    };

    // Asked once and then remembered: every custom control reads this on every repaint, and the
    // Windows setting behind it only changes when Forget() is called from the window that heard
    // the system say so.
    private static Color[]? _palette;

    /// <summary>The palette the windows are being re-coloured from, while <see cref="Retint(Form, Color[])"/> runs.</summary>
    private static Color[]? _leaving;

    /// <summary>
    /// The fonts this window uses, shared rather than created per control: a font per popup
    /// would never be released.
    /// </summary>
    public static readonly Font Ui = new("Segoe UI", 9F);

    public static readonly Font Menu = new("Segoe UI", 9.5F);

    public static readonly Font Input = new("Segoe UI", 10F);

    public static readonly Font Heading = new("Segoe UI", 11F, FontStyle.Bold);

    /// <summary>Names a group inside a panel that already has a <see cref="Heading"/> of its own:
    /// one step down, so the two do not compete for the same rank.</summary>
    public static readonly Font Subheading = new("Segoe UI", 10F, FontStyle.Bold);

    /// <summary>The state on the big switch, which is what the window is read from across a room.</summary>
    public static readonly Font Display = new("Segoe UI", 30F, FontStyle.Bold);

    /// <summary>The label on a panel's primary button.</summary>
    public static readonly Font Action = new("Segoe UI", 11F, FontStyle.Bold);

    /// <summary>The colours in use, in role order. A window keeps the one it was painted with, to
    /// tell a real switch from an empty broadcast and to be re-coloured from it.</summary>
    internal static Color[] Palette => _palette ??= ChoosePalette();

    /// <summary>Whether the window is light on dark, contrast themes included.</summary>
    public static bool Dark => EffectPainter.Luminance(Background) < 0.5;

    /// <summary>Forgets the cached theme, so the next read follows Windows again.</summary>
    public static void Forget() => _palette = null;

    private static bool SystemDark()
    {
#pragma warning disable WFO5001 // colour mode support is still marked experimental
        // A mode forced through SetColorMode wins, which is what the render checks rely on.
        // Following the system is the normal case, and then the Windows setting is read directly:
        // WinForms latches its own dark mode at startup, so asking it would never see a switch.
        return Application.ColorMode == SystemColorMode.System
            ? AppsUseDarkTheme()
            : Application.IsDarkModeEnabled;
#pragma warning restore WFO5001
    }

    /// <summary>The Windows "app mode" setting. Its value is 0 for dark, and missing means light.</summary>
    private static bool AppsUseDarkTheme()
    {
        try
        {
            return Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is int light && light == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or
                                       UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static Color Of(Role role) => Palette[(int)role];

    public static Color Background => Of(Role.Background);

    public static Color Surface => Of(Role.Surface);

    public static Color SurfaceHover => Of(Role.SurfaceHover);

    public static Color Border => Of(Role.Border);

    public static Color Text => Of(Role.Text);

    public static Color TextMuted => Of(Role.TextMuted);

    public static Color Accent => Of(Role.Accent);

    public static Color AccentSoft => Of(Role.AccentSoft);

    public static Color Neutral => Of(Role.Neutral);

    public static Color NeutralSoft => Of(Role.NeutralSoft);

    /// <summary>For the one thing in this window that cannot be undone: deleting a preset.</summary>
    public static Color Danger => Of(Role.Danger);

    /// <summary>The label on an accent-coloured fill.</summary>
    public static Color OnAccent => Of(Role.OnAccent);

    /// <summary>The label of something switched off. A contrast theme has a colour of its own for it.</summary>
    public static Color Disabled => Contrast ? SystemColors.GrayText : TextMuted;

    /// <summary>The knob of a switch or slider and the label on the big switch at rest: white, or
    /// the background of a contrast theme, whose resting fill can itself be white.</summary>
    public static Color Knob => Contrast ? Background : Color.White;

    /// <summary>
    /// Re-colours a window, everything on it and every panel it owns, after Windows switched
    /// between light, dark and a contrast theme. Controls that paint straight from the palette only need the
    /// repaint; the colours that were copied into a property at construction are translated by
    /// role, which is why nothing has to remember what it once asked for.
    /// </summary>
    /// <param name="from">The <see cref="Palette"/> the window was painted with until now.</param>
    public static void Retint(Form window, Color[] from)
    {
        _leaving = from;
        Retint((Control)window, from, Palette);

        foreach (Form owned in window.OwnedForms)
        {
            Retint(owned, from);
        }
    }

    /// <summary>The counterpart of a colour from the other theme, for colours held in a field.</summary>
    public static Color Retint(Color colour) =>
        (_leaving is { } from ? Translate(colour, from, Palette, inkOnly: false) : null) ?? colour;

    internal static void Retint(Control control, Color[] from, Color[] to)
    {
        // Before the control itself: a child without colours of its own reads its parent's, and the
        // new one may equal another role of the old palette (white is the text of a dark contrast
        // theme and the surface of the light one), which would then be translated a second time.
        foreach (Control child in control.Controls)
        {
            Retint(child, from, to);
        }

        // A FlatControl inherits its background by default, but a panel that gave one of its own
        // still holds the old palette's colour in it, and a custom paint starts by clearing to
        // exactly that. Translating it here keeps the relationship the panel asked for instead of
        // leaving white boxes on a window that has already gone dark.
        if (Translate(control.BackColor, from, to, inkOnly: false) is Color background)
        {
            control.BackColor = background;
        }

        if (control is FlatControl flat)
        {
            // Anything the control copied into a field of its own is translated by the control.
            flat.ApplyTheme();
        }
        else if (control is LinkLabel link && Translate(link.LinkColor, from, to, inkOnly: true) is Color accent)
        {
            // A link keeps its colour in three properties of its own, none of which is ForeColor.
            link.LinkColor = accent;
            link.ActiveLinkColor = accent;
            link.VisitedLinkColor = accent;
        }

        if (Translate(control.ForeColor, from, to, inkOnly: true) is Color foreground)
        {
            control.ForeColor = foreground;
        }

        control.Invalidate(true);
    }

    private static Color? Translate(Color colour, Color[] from, Color[] to, bool inkOnly)
    {
        for (var role = 0; role < from.Length; role++)
        {
            if (inkOnly && Array.IndexOf(InkRoles, (Role)role) < 0)
            {
                continue;
            }

            if (from[role].ToArgb() == colour.ToArgb())
            {
                return to[role];
            }
        }

        return null;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    /// <summary>
    /// Asks Windows for rounded corners on a borderless window. Doing it through the desktop
    /// compositor gives clean, anti-aliased edges and a real shadow; clipping the window to a
    /// rounded region instead is what produced stair-stepped, black looking corners.
    /// Silently does nothing before Windows 11, which then simply keeps square corners.
    /// </summary>
    public static void RoundWindowCorners(IntPtr window)
    {
        const int WindowCornerPreference = 33;
        const int Round = 2;

        int preference = Round;
        DwmSetWindowAttribute(window, WindowCornerPreference, ref preference, sizeof(int));
    }

    /// <summary>
    /// Draws the thin line around a popup in the border colour of its theme. The line Windows draws by
    /// itself is see-through: over the coloured button it took on the button's colour, over the
    /// window next to it the window's. Does nothing before Windows 11, which has no such line.
    /// </summary>
    public static void OutlinePopup(IntPtr window)
    {
        const int BorderColour = 34;

        int colour = ColourRef(Border);
        DwmSetWindowAttribute(window, BorderColour, ref colour, sizeof(int));
    }

    /// <summary>
    /// Paints the title bar in the window's own background and text colours, active or not, so
    /// it reads as part of the window instead of a strip in Windows' grey or accent colour.
    /// Before Windows 11 only the light or dark frame is set, the closest that version allows;
    /// Windows 10 before 20H1 knows that setting only under its older number.
    /// </summary>
    public static void TintTitleBar(IntPtr window)
    {
        const int UseImmersiveDarkMode = 20;
        const int UseImmersiveDarkModeBefore20H1 = 19;
        const int CaptionColour = 35;
        const int CaptionTextColour = 36;

        int dark = Dark ? 1 : 0;

        // A contrast theme brings title bar colours of its own; this value hands them back.
        const int WindowsDefault = -1;
        int caption = Contrast ? WindowsDefault : ColourRef(Background);
        int text = Contrast ? WindowsDefault : ColourRef(Text);
        if (DwmSetWindowAttribute(window, UseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
        {
            DwmSetWindowAttribute(window, UseImmersiveDarkModeBefore20H1, ref dark, sizeof(int));
        }

        DwmSetWindowAttribute(window, CaptionColour, ref caption, sizeof(int));
        DwmSetWindowAttribute(window, CaptionTextColour, ref text, sizeof(int));
    }

    /// <summary>A colour as Windows' COLORREF: red in the low byte, blue in the third.</summary>
    internal static int ColourRef(Color colour) => colour.R | (colour.G << 8) | (colour.B << 16);

    /// <summary>
    /// Turns off the zoom Windows plays when a window opens or closes. On a popup it read as a
    /// panel that first came up small and grew, and shrank before it went away.
    /// </summary>
    public static void NoOpenCloseAnimation(IntPtr window)
    {
        const int TransitionsForceDisabled = 3;

        int value = 1;
        DwmSetWindowAttribute(window, TransitionsForceDisabled, ref value, sizeof(int));
    }

    /// <summary>
    /// Hides a window from the screen while it stays shown for everything else, so it can be
    /// painted before anyone sees it. Does nothing before Windows 8.
    /// </summary>
    public static void Cloak(IntPtr window, bool cloaked)
    {
        const int DwmCloak = 13;

        int value = cloaked ? 1 : 0;
        DwmSetWindowAttribute(window, DwmCloak, ref value, sizeof(int));
    }

    /// <summary>
    /// Turns a length written against the 96 dpi baseline into pixels on the display
    /// <paramref name="control"/> is currently on.
    /// </summary>
    /// <remarks>
    /// Nothing is scaled for us. These forms set <see cref="ContainerControl.AutoScaleMode"/> but
    /// never <see cref="ContainerControl.AutoScaleDimensions"/>, and without that WinForms' own
    /// auto-scaling does nothing at all: not to a size assigned in a constructor, not to a
    /// padding, not to a margin. Only fonts, and therefore measured text, grow by themselves.
    /// Every other length stays at 96 dpi until it is put through here: that is a half-size gear
    /// beside full-size text, and labels clipped by a limit written for a 96 dpi screen. Reading
    /// <see cref="Control.DeviceDpi"/> rather than the primary monitor's keeps it right on a
    /// second screen at a different scale.
    /// </remarks>
    public static int Scaled(this Control control, int length) => length * DpiOf(control) / 96;

    /// <summary><see cref="Scaled"/> for fractional lengths, chiefly hairline pen widths: reads
    /// the same window dpi rather than the control's own <see cref="Control.DeviceDpi"/>.</summary>
    public static float ScaledF(this Control control, float length) => length * DpiOf(control) / 96f;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    private const int SM_CXVSCROLL = 2;

    // SystemInformation.VerticalScrollBarWidth answers for the primary display's scale, so a
    // popup on a second monitor at another scale reserves the wrong width.
    public static int ScrollBarWidth(Control control) => GetSystemMetricsForDpi(SM_CXVSCROLL, (uint)DpiOf(control));

    /// <summary>
    /// The dpi of the window <paramref name="control"/> sits in, rather than the control's own.
    /// Windows tells a window about a display-scale change before it tells the controls inside it,
    /// so for a while the two disagree, and a layout measured half in one scale and half in the
    /// other is wrong in a way that looks perfectly consistent to any check. One dpi for the whole
    /// window means the measurement is right from the first pass, whenever the children catch up.
    /// </summary>
    private static int DpiOf(Control control) => (control.TopLevelControl ?? control).DeviceDpi;

#if REVIEW
    /// <summary>
    /// The dpi GDI measures text at, which is the process-wide system dpi and does not follow a
    /// window onto a differently scaled monitor. Fixed for the life of the process (changing it
    /// requires signing out), so it is read once.
    /// </summary>
    private static readonly int SystemDpi = ReadSystemDpi();

    /// <summary>Exposed for <c>-review layout</c>, which reports it next to the window's own dpi.</summary>
    public static int TextDpi => SystemDpi;

    private static int ReadSystemDpi()
    {
        using var screen = Graphics.FromHwnd(IntPtr.Zero);
        return (int)screen.DpiX;
    }
#endif

    /// <summary>
    /// Width of <paramref name="text"/> as it will actually be drawn on the display this control
    /// is on.
    /// </summary>
    /// <remarks>
    /// Deliberately just the measurement, with no display-scale correction on top of it. Both
    /// measuring and drawing turn the font's point size into pixels against the system dpi, and
    /// the font itself is the part that follows the display: WinForms replaces every control's
    /// font with a rescaled copy on a scale change (visible in <c>-review layout</c>, where the
    /// same font reads 9 pt on a 150 % display and 6 pt on a 100 % one). Scaling the result by the
    /// display's dpi as well would apply that same factor twice and make the window far wider
    /// than needed on a second monitor at 150 %: the text would be measured as if it were both
    /// bigger and on a bigger display, and everything in the row stretched to fill the extra room. The fixed distances around the text still go through
    /// <see cref="Scaled"/>; that is the one place the display scale belongs.
    /// </remarks>
    public static int MeasuredWidth(string text, Font font) =>
        TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPrefix).Width;

    /// <summary>The drawing quality every custom control in this window paints with.</summary>
    public static void Prepare(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
    }

    public static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        float diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        var path = new GraphicsPath();

        if (diameter <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }

        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();

        return path;
    }

    /// <summary>The face of every tooltip, drawn by <see cref="ThemedTip"/>.</summary>
    public static void PaintToolTip(DrawToolTipEventArgs e)
    {
        using var fill = new SolidBrush(Surface);
        e.Graphics.FillRectangle(fill, e.Bounds);
        using var border = new Pen(Border);
        e.Graphics.DrawRectangle(border, e.Bounds.X, e.Bounds.Y, e.Bounds.Width - 1, e.Bounds.Height - 1);
        TextRenderer.DrawText(e.Graphics, e.ToolTipText, e.Font, e.Bounds, Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    public static Color Hue(double degrees) => FromHsv(degrees, 1.0, 1.0);

    public static Color FromHsv(double hueDegrees, double saturation, double value)
    {
        double h = (((hueDegrees % 360) + 360) % 360) / 60.0;
        double c = value * saturation;
        double x = c * (1 - Math.Abs((h % 2) - 1));
        double m = value - c;
        (double r, double g, double b) = h switch
        {
            < 1 => (c, x, 0.0),
            < 2 => (x, c, 0.0),
            < 3 => (0.0, c, x),
            < 4 => (0.0, x, c),
            < 5 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };

        return Color.FromArgb(
            Math.Clamp((int)((r + m) * 255), 0, 255),
            Math.Clamp((int)((g + m) * 255), 0, 255),
            Math.Clamp((int)((b + m) * 255), 0, 255));
    }

    /// <summary>Parses a bare or #-prefixed 6-digit hex string ("RRGGBB" or "#RRGGBB").</summary>
    public static bool TryParseHex(string text, out Color colour)
    {
        string digits = text.Trim().TrimStart('#');

        // Every character has to be a hex digit: NumberStyles.HexNumber also allows surrounding
        // whitespace, so " 12345" would otherwise pass the length check and parse as 0x12345.
        if (digits.Length == 6 && digits.All(Uri.IsHexDigit) &&
            int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
        {
            colour = Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
            return true;
        }

        colour = default;
        return false;
    }

    /// <summary>Hue in degrees, saturation and value in 0..1.</summary>
    public static (double Hue, double Saturation, double Value) ToHsv(Color colour)
    {
        double r = colour.R / 255.0, g = colour.G / 255.0, b = colour.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        double h = 0.0;
        if (delta > 0.0001)
        {
            if (max == r)
            {
                h = 60 * (((g - b) / delta) % 6);
            }
            else if (max == g)
            {
                h = 60 * (((b - r) / delta) + 2);
            }
            else
            {
                h = 60 * (((r - g) / delta) + 4);
            }
        }

        if (h < 0)
        {
            h += 360;
        }

        double s = max <= 0.0001 ? 0.0 : delta / max;
        return (h, s, max);
    }

    public static Color Scale(Color colour, double factor) => Color.FromArgb(
        Math.Clamp((int)(colour.R * factor), 0, 255),
        Math.Clamp((int)(colour.G * factor), 0, 255),
        Math.Clamp((int)(colour.B * factor), 0, 255));

    public static Color Blend(Color colour, Color towards, double amount) => Color.FromArgb(
        (int)(colour.R + ((towards.R - colour.R) * amount)),
        (int)(colour.G + ((towards.G - colour.G) * amount)),
        (int)(colour.B + ((towards.B - colour.B) * amount)));
}
