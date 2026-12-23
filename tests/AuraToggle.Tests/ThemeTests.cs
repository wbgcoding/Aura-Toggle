using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Xunit;

namespace AuraToggle.Tests;

/// <summary>The palettes: readable text in every theme, and a role for every colour.</summary>
[Trait(Layer.Name, Layer.Logic)]
public class ThemeTests
{
    /// <summary>The four contrast themes Windows 11 ships and the two older classics:
    /// window, text, highlight, text on highlight.</summary>
    private static readonly Dictionary<string, Color[]> Contrast = new()
    {
        ["Aquatic"] = Hex(0x202020, 0xFFFFFF, 0x8EE3F0, 0x263B50),
        ["Desert"] = Hex(0xFFFAEF, 0x3D3D3D, 0x903909, 0xFFF5E3),
        ["Dusk"] = Hex(0x2D3236, 0xFFFFFF, 0xA1BFDE, 0x212D3B),
        ["Night sky"] = Hex(0x000000, 0xFFFFFF, 0xD6B4FC, 0x2B2B2B),
        ["Black"] = Hex(0x000000, 0xFFFFFF, 0x1AEBFF, 0x000000),
        ["White"] = Hex(0xFFFFFF, 0x000000, 0x37006E, 0xFFFFFF),
    };

    private static Color[] Hex(params int[] values) =>
        values.Select(value => Color.FromArgb(255, Color.FromArgb(value))).ToArray();

    public static TheoryData<string> Themes() =>
        new(new[] { "Light", "Dark" }.Concat(Contrast.Keys));

    private static Color[] PaletteOf(string theme) => theme switch
    {
        "Light" => Theme.LightPalette,
        "Dark" => Theme.DarkPalette,
        _ => Theme.ContrastPalette(Contrast[theme][0], Contrast[theme][1], Contrast[theme][2], Contrast[theme][3]),
    };

    private static double Ratio(Color a, Color b)
    {
        static double Channel(int value)
        {
            double part = value / 255.0;
            return part <= 0.04045 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
        }

        static double Light(Color c) => (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));

        double first = Light(a);
        double second = Light(b);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void TextIsReadableOnEveryFillItIsDrawnOn(string theme)
    {
        Color[] palette = PaletteOf(theme);
        (Theme.Role Ink, Theme.Role Fill, double Least)[] pairs =
        {
            (Theme.Role.Text, Theme.Role.Background, 4.5),
            (Theme.Role.Text, Theme.Role.Surface, 4.5),
            (Theme.Role.Text, Theme.Role.SurfaceHover, 4.5),
            (Theme.Role.Text, Theme.Role.AccentSoft, 4.5),
            (Theme.Role.Text, Theme.Role.NeutralSoft, 4.5),
            (Theme.Role.TextMuted, Theme.Role.Background, 4.5),
            (Theme.Role.TextMuted, Theme.Role.Surface, 4.5),
            (Theme.Role.Accent, Theme.Role.Surface, 4.5),
            (Theme.Role.Danger, Theme.Role.Surface, 4.5),
            (Theme.Role.Danger, Theme.Role.NeutralSoft, 4.5),
            (Theme.Role.OnAccent, Theme.Role.Accent, 4.5),
        };

        Assert.All(pairs, pair =>
        {
            double ratio = Ratio(palette[(int)pair.Ink], palette[(int)pair.Fill]);
            Assert.True(ratio >= pair.Least, $"{theme}: {pair.Ink} on {pair.Fill} is {ratio:0.00}:1");
        });
    }

    // White is the text of a dark contrast theme and the surface of the light one.
    [Theory]
    [MemberData(nameof(Themes))]
    public void AnInheritedColourIsTranslatedOnce(string theme)
    {
        foreach (string next in new[] { "Light", "Dark", "Black", "White" })
        {
            Color[] from = PaletteOf(theme);
            Color[] to = PaletteOf(next);
            using var window = new Panel
            {
                BackColor = from[(int)Theme.Role.Surface],
                ForeColor = from[(int)Theme.Role.Text],
            };
            var row = new Panel();
            var label = new Label();
            row.Controls.Add(label);
            window.Controls.Add(row);

            Theme.Retint(window, from, to);

            foreach (Control control in new Control[] { window, row, label })
            {
                Assert.Equal(to[(int)Theme.Role.Surface].ToArgb(), control.BackColor.ToArgb());
                Assert.Equal(to[(int)Theme.Role.Text].ToArgb(), control.ForeColor.ToArgb());
            }
        }
    }

    // A window is re-coloured by looking its colours up in the palette it had: two roles sharing
    // one colour would come back as one.
    [Theory]
    [MemberData(nameof(Themes))]
    public void EveryRoleKeepsAColourOfItsOwn(string theme)
    {
        // OnAccent is only ever looked up as a text colour, so it may equal a fill.
        Color[] palette = PaletteOf(theme)[..(int)Theme.Role.OnAccent];

        Assert.Equal(palette.Length, palette.Select(colour => colour.ToArgb()).Distinct().Count());
    }
}
