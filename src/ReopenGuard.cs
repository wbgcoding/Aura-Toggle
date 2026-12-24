using System;
using System.Runtime.InteropServices;

namespace AuraToggle;

/// <summary>
/// Tells the press that closed a popup from the next one on the same control. Pressing the control
/// a popup belongs to takes the focus from the popup, which closes on that before the press itself
/// is handled: that press means "close it". Any later press means "open it", however quickly it
/// follows, so the two are told apart by when the button went down and not by a waiting time.
/// </summary>
internal struct ReopenGuard
{
    private int _closedAt;
    private bool _closed;

    /// <summary>The popup has just closed.</summary>
    public void NoteClosed()
    {
        _closedAt = Environment.TickCount;
        _closed = true;
    }

    /// <summary>Whether the press being handled right now is the one that closed the popup.</summary>
    public readonly bool PressClosedIt() => _closed && Precedes(GetMessageTime(), _closedAt);

    /// <summary>More than any press waits to be handled.</summary>
    private const int LongestWaitMs = 60_000;

    /// <summary>Whether a press came no later than a close. Both count milliseconds since the
    /// system started and wrap around, so only their difference means anything, and
    /// a large one only that the close was weeks ago.</summary>
    internal static bool Precedes(int pressedAt, int closedAt) => unchecked(closedAt - pressedAt) is >= 0 and < LongestWaitMs;

    [DllImport("user32.dll")]
    private static extern int GetMessageTime();
}
