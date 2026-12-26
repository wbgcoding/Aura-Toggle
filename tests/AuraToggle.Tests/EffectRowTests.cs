using System;
using System.Drawing;
using System.Linq;
using Xunit;

namespace AuraToggle.Tests;

/// <summary>The one row of pixels every effect on the big button is made of.</summary>
[Trait(Layer.Name, Layer.UI)]
public class EffectRowTests
{
    private static int[] Row(byte mode, double seconds, int width = 400, bool animate = true)
    {
        var row = new int[width];
        EffectPainter.FillRow(row, mode, Color.FromArgb(200, 40, 90), seconds, animate);
        return row;
    }

    private static int Distance(int first, int second)
    {
        Color a = Color.FromArgb(first), b = Color.FromArgb(second);
        return Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(11)]
    public void TheSpectrumRunsRoundWithoutASeam(byte mode)
    {
        for (double seconds = 0; seconds < 8; seconds += 0.37)
        {
            int[] row = Row(mode, seconds);
            int widest = row.Zip(row.Skip(1).Append(row[0]), Distance).Max();
            Assert.True(widest <= 8, $"{widest} at {seconds:0.00} s");
        }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(11)]
    public void AMovingEffectNeverJumpsBetweenFrames(byte mode)
    {
        // Away from the moment a chase starts over, no pixel may take the full step at once: the
        // edge crosses less than two pixels in a frame and each takes its share.
        const double Frame = 1.0 / 120;
        double summedBefore = Row(mode, 1).Sum(pixel => (double)Color.FromArgb(pixel).GetBrightness());
        for (double seconds = 1 + Frame; seconds < 2; seconds += Frame)
        {
            double summed = Row(mode, seconds).Sum(pixel => (double)Color.FromArgb(pixel).GetBrightness());
            Assert.True(Math.Abs(summed - summedBefore) < 2.5, $"{summedBefore:0.0} to {summed:0.0} at {seconds:0.000} s");
            summedBefore = summed;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(200)]
    public void EveryPixelIsOpaqueAndAPausedEffectIsOneColour(byte mode)
    {
        Assert.All(Row(mode, 0.9), pixel => Assert.Equal(255, Color.FromArgb(pixel).A));
        Assert.Single(Row(mode, 0.9, animate: false).Distinct());
    }

    [Fact]
    public void TheEdgeKeepsItsSmoothingWhileTheLightSpreads()
    {
        // With the light on its way but both colours the same, nothing may tell the button from one
        // at rest: a second fill underneath used to leave a rim along the rounded corners.
        var bounds = new Rectangle(0, 0, 120, 60);
        using var shape = Theme.RoundedRectangle(bounds, 16);
        Color colour = Color.FromArgb(255, 220, 210, 200);
        int[] row = Enumerable.Repeat(colour.ToArgb(), bounds.Width).ToArray();
        int[] rest = Painted(1);
        foreach (float light in new[] { 0.01f, 0.5f, 0.99f })
        {
            int furthest = rest.Zip(Painted(light), Distance).Max();
            Assert.True(furthest <= 2, $"{furthest} off at {light}");
        }

        int[] Painted(float light)
        {
            using var surface = new EffectSurface();
            using var picture = new Bitmap(bounds.Width, bounds.Height);
            using (Graphics g = Graphics.FromImage(picture))
            {
                Theme.Prepare(g);
                g.Clear(Color.Black);
                surface.Paint(g, shape, bounds, row, light, colour);
            }

            return Enumerable.Range(0, bounds.Width * bounds.Height)
                .Select(i => picture.GetPixel(i % bounds.Width, i / bounds.Width).ToArgb()).ToArray();
        }
    }

    [Fact]
    public void ARowOfOnePixelOrNoneIsFilledWithoutFailing()
    {
        foreach (byte mode in new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 9, 11 })
        {
            Row(mode, 0.5, width: 0);
            Assert.Equal(255, Color.FromArgb(Row(mode, 0.5, width: 1)[0]).A);
        }
    }
}
