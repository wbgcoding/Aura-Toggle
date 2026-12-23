using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Xunit;

namespace AuraToggle.Tests;

[Trait(Layer.Name, Layer.UI)]
public class SliderTests
{
    /// <summary>The knob's hover outline and focus ring reach past the knob; at either end of the
    /// track they still have to fit inside the control.</summary>
    [Theory]
    [InlineData(10)]
    [InlineData(100)]
    public void TheHighlightedKnobIsNotCutOffAtEitherEnd(int value)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var slider = new Slider { Minimum = 10, Maximum = 100, Value = value, Width = 200, BackColor = Color.Magenta };
                typeof(Slider).GetMethod("OnMouseEnter", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(slider, new object[] { EventArgs.Empty });

                using var picture = new Bitmap(slider.Width, slider.Height);
                slider.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));

                int[] edges = { 0, 1, 2, picture.Width - 3, picture.Width - 2, picture.Width - 1 };
                foreach (int x in edges)
                {
                    Assert.All(Enumerable.Range(0, picture.Height),
                        y => Assert.Equal(Color.Magenta.ToArgb(), picture.GetPixel(x, y).ToArgb()));
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "the STA thread never finished");
        Assert.Null(failure);
    }
}
