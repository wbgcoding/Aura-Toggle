using System;

namespace AuraToggle;

/// <summary>
/// Where the window's lower edge and its last row are while rows come and go under the big button.
/// The rows stand still at their full size and the edge uncovers or covers them, so a step costs one
/// change of the window and none of the controls in it. Only when the colour chips above the
/// brightness row change does that row travel as well.
/// </summary>
internal sealed class Curtain
{
    private float _topFrom;
    private float _heightFrom;
    private int _topTo;
    private int _heightTo;

    /// <summary>Where the brightness row starts, counted from where the colour chips do.</summary>
    public int Top { get; private set; }

    /// <summary>The room for rows the window has.</summary>
    public int Height { get; private set; }

    /// <summary>Sets a new goal, to be reached from wherever this is.</summary>
    /// <param name="chips">The full height of the row of colour chips.</param>
    /// <param name="brightness">The full height of the brightness row.</param>
    public void Aim(bool showChips, bool showBrightness, int chips, int brightness)
    {
        _heightTo = (showChips ? chips : 0) + (showBrightness ? brightness : 0);
        _topTo = showChips ? chips : showBrightness ? 0 : Top;
        if (Height == 0)
        {
            // Nothing of it is to be seen yet.
            Top = _topTo;
        }

        _topFrom = Top;
        _heightFrom = Height;
    }

    /// <param name="done">How much of the way is behind it, 0 to 1.</param>
    public void MoveTo(float done)
    {
        Top = (int)MathF.Round(_topFrom + ((_topTo - _topFrom) * done));
        Height = (int)MathF.Round(_heightFrom + ((_heightTo - _heightFrom) * done));
    }
}
