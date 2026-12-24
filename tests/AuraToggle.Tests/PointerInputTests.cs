using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Xunit;

namespace AuraToggle.Tests;

/// <summary>How the window's own controls answer the mouse, driven without showing a window.</summary>
[Trait(Layer.Name, Layer.UI)]
public class PointerInputTests : DataFolderTest
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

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
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "the STA thread never finished");
        if (failure != null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    private static object? Call(object target, string method, params object?[] arguments)
    {
        for (Type? type = target.GetType(); type != null; type = type.BaseType)
        {
            if (type.GetMethod(method, Hidden | BindingFlags.DeclaredOnly) is { } found)
            {
                return found.Invoke(target, arguments);
            }
        }

        throw new MissingMethodException(target.GetType().Name, method);
    }

    private static MouseEventArgs Mouse(MouseButtons button, int x, int y) => new(button, 1, x, y, 0);

    /// <summary>With the style on, Windows Forms turns the second of two quick clicks into a double
    /// click, which nothing listens to.</summary>
    [Fact]
    public void TheBigButtonTakesTwoQuickClicksAsTwoClicks()
    {
        OnSta(() =>
        {
            using var button = new EffectButton();
            Assert.Equal(false, Call(button, "GetStyle", ControlStyles.StandardDoubleClick));
        });
    }

    [Theory]
    [InlineData(MouseButtons.Left, 1)]
    [InlineData(MouseButtons.Right, 0)]
    [InlineData(MouseButtons.Middle, 0)]
    public void OnlyTheLeftButtonPicksARow(MouseButtons button, int expected)
    {
        OnSta(() =>
        {
            var items = new List<SelectItem> { new("a", "First", null), new("b", "Second", null) };
            using var popup = new SelectPopup(items, items[0], Color.White, 200, Theme.Ui, 96);
            int picked = 0;
            popup.Picked += (_, _) => picked++;

            Call(popup, "OnMouseClick", Mouse(button, 40, 50));

            Assert.Equal(expected, picked);
        });
    }

    [Fact]
    public void ALostDragEndsInThePickerAndKeepsItsColour()
    {
        OnSta(() =>
        {
            using var picker = new ColourPickerPopup(Color.Red);
            var raised = new List<Color>();
            picker.ColourChanged += (_, colour) => raised.Add(colour);

            Call(picker, "OnMouseDown", Mouse(MouseButtons.Left, picker.Scaled(60), picker.Scaled(60)));
            Call(picker, "OnMouseCaptureChanged", EventArgs.Empty);
            Color dropped = picker.Current;
            Call(picker, "OnMouseMove", Mouse(MouseButtons.None, picker.Scaled(140), picker.Scaled(140)));

            Assert.Equal(dropped, picker.Current);
            Assert.Equal(new[] { dropped }, raised);
        });
    }

    [Fact]
    public void ADragCutOffByClosingThePickerIsCancelled()
    {
        OnSta(() =>
        {
            using var picker = new ColourPickerPopup(Color.Red);
            int raised = 0;
            picker.ColourChanged += (_, _) => raised++;

            Call(picker, "OnMouseDown", Mouse(MouseButtons.Left, picker.Scaled(60), picker.Scaled(60)));
            typeof(ColourPickerPopup).GetField("_closing", Hidden)!.SetValue(picker, true);
            Call(picker, "OnMouseCaptureChanged", EventArgs.Empty);

            Assert.Equal(0, raised);
        });
    }

    /// <summary>Alt+F4 closes the window, whatever control has the focus.</summary>
    [Fact]
    public void ADropDownLeavesAltF4ToTheWindow()
    {
        OnSta(() =>
        {
            using var list = new Select();
            var close = new KeyEventArgs(Keys.Alt | Keys.F4);

            Call(list, "OnKeyDown", close);

            Assert.False(close.Handled);
            Assert.False((bool)Call(list, "IsInputKey", Keys.Alt | Keys.F4)!);
            Assert.True((bool)Call(list, "IsInputKey", Keys.F4)!);
        });
    }

    [Fact]
    public void AClearedMessageGivesItsRoomBack()
    {
        OnSta(() =>
        {
            using var editor = new CustomPresetEditor(null, Program.ReviewControllers(), AuraState.Load());
            Call(editor, "HideTransferHint");
            int before = editor.ClientSize.Height;

            Call(editor, "ShowTransferHint", (Func<string>)(() => "Could not write the file."));
            Assert.True(editor.ClientSize.Height > before, "the message needs no room");

            Call(editor, "HideTransferHint");
            Assert.Equal(before, editor.ClientSize.Height);
        });
    }
}
