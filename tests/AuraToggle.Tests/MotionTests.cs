using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Xunit;

namespace AuraToggle.Tests;

/// <summary>The curve moving parts share, and that they arrive at once where nothing may move.</summary>
[Trait(Layer.Name, Layer.UI)]
public class MotionTests
{
    [Fact]
    public void TheCurveRunsFromStartToEndWithoutTurningBack()
    {
        Assert.Equal(0f, Motion.Ease(0));
        Assert.Equal(1f, Motion.Ease(1));
        Assert.Equal(0f, Motion.Ease(-0.5));
        Assert.Equal(1f, Motion.Ease(3));

        float before = 0;
        for (int i = 1; i <= 100; i++)
        {
            float now = Motion.Ease(i / 100.0);
            Assert.True(now >= before, $"turned back at {i}");
            before = now;
        }

        Assert.True(Motion.Ease(0.5) > 0.5f, "starts too slowly");
    }

    [Fact]
    public void TheClosingCurveStartsGentlyAndArrives()
    {
        Assert.Equal(0f, Motion.EaseIn(0));
        Assert.Equal(1f, Motion.EaseIn(1));
        Assert.Equal(1f, Motion.EaseIn(4));
        Assert.True(Motion.EaseIn(0.5) < 0.5f, "starts too quickly");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APopupStandsWholeAtItsFullSizeOnceOpened(bool moving)
    {
        OnSta(() =>
        {
            Motion.AllowedForReview = moving;
            try
            {
                using var popup = new RenamePopup("Channel") { Location = new Point(-4000, -4000) };
                Size size = popup.Size;
                popup.Show();
                long started = Environment.TickCount64;
                while (Environment.TickCount64 - started < 1500)
                {
                    Application.DoEvents();
                    Thread.Sleep(5);
                }

                Assert.True(popup.Visible);
                Assert.Equal(size, popup.Size);

                // One that rolled out stays a window that could be see-through, but shows in full.
                bool layered = GetLayeredWindowAttributes(popup.Handle, out _, out byte alpha, out _);
                Assert.Equal(moving, layered);
                Assert.True(!layered || alpha == 255, $"shows at {alpha} of 255");
                popup.Close();
            }
            finally
            {
                Motion.AllowedForReview = null;
            }
        });
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLayeredWindowAttributes(IntPtr window, out uint key, out byte alpha, out uint flags);

    [Fact]
    public void APartNobodySeesArrivesAtOnce()
    {
        OnSta(() =>
        {
            using var owner = new Control();
            int changes = 0;
            using var glide = new Glide(owner, "part", () => changes++);

            glide.To(1, Motion.Move);

            Assert.False(glide.Moving);
            Assert.Equal(1f, glide.Value);
            Assert.Equal(1, changes);

            glide.To(1, Motion.Move);
            Assert.Equal(1, changes);
        });
    }

    [Fact]
    public void WithMovementOffASwitchShowsItsStateAtOnce()
    {
        OnSta(() =>
        {
            Motion.AllowedForReview = false;
            try
            {
                using var knob = new ToggleSwitch();
                int middle = knob.Height / 2;
                using Bitmap off = Picture(knob);
                knob.Checked = true;
                using Bitmap on = Picture(knob);

                Color bright = off.GetPixel(middle, middle);
                Assert.Equal(bright, on.GetPixel(knob.Width - middle, middle));
                Assert.NotEqual(bright, on.GetPixel(middle, middle));
            }
            finally
            {
                Motion.AllowedForReview = null;
            }
        });
    }

    private static Bitmap Picture(Control control)
    {
        var picture = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(picture, new Rectangle(Point.Empty, control.Size));
        return picture;
    }

    private static void OnSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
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
            throw new TargetInvocationException(failure);
        }
    }
}
