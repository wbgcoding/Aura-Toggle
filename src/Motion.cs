using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AuraToggle;

/// <summary>
/// The durations and the one curve every moving control shares, so like things move alike.
/// </summary>
internal static class Motion
{
    /// <summary>A highlight coming or going under the pointer.</summary>
    public const int Highlight = 120;

    /// <summary>A small part changing place: a switch knob, a ring, a chevron.</summary>
    public const int Move = 180;

    /// <summary>The big button changing to another effect.</summary>
    public const int Picture = 240;

    /// <summary>Its light spreading out from the middle or drawing back to it.</summary>
    public const int Light = 420;

    /// <summary>The settings gear turning. Done just before <see cref="UnrollOpen"/> is: the panel
    /// then paints everything in it at once, and a gear still turning would stand still for that.</summary>
    public const int Gear = 220;

    /// <summary>The colour chips and the brightness row sliding in and out under the button.</summary>
    public const int Rows = 240;

    /// <summary>A list or panel rolling out of its control.</summary>
    public const int UnrollOpen = 240;

    /// <summary>The same rolling back in.</summary>
    public const int UnrollClose = 220;

    /// <summary>The picture of a popup giving way to the popup itself, once it has rolled out.</summary>
    public const int HandOver = 160;

    /// <summary>A field refusing what was typed.</summary>
    public const int Refuse = 280;

    /// <summary>
    /// Whether controls may move at all: the Windows setting "Animation effects". Asked at each
    /// start of a movement, so a change of the setting counts at once.
    /// </summary>
    public static bool Allowed
    {
        get
        {
#if REVIEW
            if (AllowedForReview is bool forced)
            {
                return forced;
            }
#endif
            return !SystemParametersInfoW(GetClientAreaAnimation, 0, out int on, 0) || on != 0;
        }
    }

#if REVIEW
    /// <summary>Surface tool and tests only: movement on or off whatever Windows says.</summary>
    internal static bool? AllowedForReview { get; set; }
#endif

    /// <summary>Quick at first and settling gently: where <paramref name="part"/> (0 to 1) of the
    /// time has got to.</summary>
    public static float Ease(double part)
    {
        double left = 1 - Math.Clamp(part, 0, 1);
        return (float)(1 - (left * left * left));
    }

    /// <summary>Gentle at first and quick at the end, for something leaving.</summary>
    public static float EaseIn(double part)
    {
        double done = Math.Clamp(part, 0, 1);
        return (float)(done * done);
    }

    private const uint GetClientAreaAnimation = 0x1042; // SPI_GETCLIENTAREAANIMATION

    /// <summary>Whether Windows gives popups a shadow: its setting "Show shadows under windows". A
    /// picture of one must not have a shadow the popup itself is without.</summary>
    public static bool Shadows => !SystemParametersInfoW(GetDropShadow, 0, out int on, 0) || on != 0;

    private const uint GetDropShadow = 0x1024;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, out int value, uint update);
}

/// <summary>
/// How far a movement has come, counted in the frames it was shown in. When the program was busy for
/// a moment the movement waits for it and goes on from where it was last seen; measured against the
/// clock on the wall it would skip that part of the way.
/// </summary>
internal struct Pace
{
    /// <summary>The most one frame moves on by: two frames of a 60 Hz screen and a little.</summary>
    internal const double LongestStepMs = 36;

    private double _last;

    /// <summary>The time the movement has been under way, in milliseconds.</summary>
    public double Done { get; private set; }

    public void Start(double now)
    {
        Done = 0;
        _last = now;
    }

    /// <param name="at">The moment the frame stands for, see <see cref="FrameClock.At"/>.</param>
    public void Advance(double at)
    {
        Done += Math.Clamp(at - _last, 0, LongestStepMs);
        _last = Math.Max(at, _last);
    }
}

/// <summary>
/// One number of a control that moves to a new value instead of jumping there. A new target taken
/// up on the way continues from where the number is. With movement off, or while the control cannot
/// be seen, it arrives at once.
/// </summary>
internal sealed class Glide : IDisposable
{
    private readonly Control _owner;
    private readonly Action _changed;
    private FrameClock? _frames;
    private float _from;
    private float _target;
    private Pace _pace;
    private int _duration;

    /// <param name="name">What moves, for telling the parts of one control apart.</param>
    /// <param name="changed">Runs on every step and at the end; usually a repaint.</param>
    public Glide(Control owner, string name, Action changed, float value = 0)
    {
        Name = name;
        _owner = owner;
        _changed = changed;
        _from = _target = value;
    }

    public string Name { get; }

    public bool Moving { get; private set; }

    public float Value => Moving
        ? _from + ((_target - _from) * Motion.Ease(_pace.Done / _duration))
        : _target;

    public void To(float target, int milliseconds)
    {
        if (target == _target)
        {
            return;
        }

        if (!Motion.Allowed || !_owner.IsHandleCreated || !_owner.Visible)
        {
            Set(target);
            return;
        }

        _from = Value;
        _target = target;
        _duration = milliseconds;
        _pace.Start(FrameClock.Now());
        Moving = true;
        _frames ??= new FrameClock(_owner, Step);
        _frames.Enabled = true;
        Report();
    }

    /// <summary>Runs from 0 to 1 again, for a movement whose ends its owner keeps.</summary>
    public void Restart(int milliseconds)
    {
        Stop();
        _from = _target = 0;
        To(1, milliseconds);
    }

    /// <summary>Takes a value at once, ending any movement.</summary>
    public void Set(float value)
    {
        Stop();
        _from = _target = value;
        _changed();
    }

    private void Step()
    {
        _pace.Advance(_frames!.At);
        if (_pace.Done >= _duration)
        {
            Stop();
        }

        Report();
    }

#if REVIEW
    /// <summary>Surface tool only: every step of every movement, for the motion report.</summary>
    internal static Action<Glide, Control>? SteppedForReview { get; set; }
#endif

    private void Report()
    {
        _changed();
#if REVIEW
        SteppedForReview?.Invoke(this, _owner);
#endif
    }

    private void Stop()
    {
        Moving = false;
        if (_frames != null)
        {
            _frames.Enabled = false;
        }
    }

    public void Dispose() => Stop();
}
