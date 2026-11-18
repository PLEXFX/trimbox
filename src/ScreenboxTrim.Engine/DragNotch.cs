namespace ScreenboxTrim.Engine;

/// <summary>
/// Where a dragged trim handle is drawn. It follows the pointer, eases into the nearest keyframe as it gets close,
/// holds there for a few pixels (the notch), then lets go as the pointer keeps moving. All values are screen pixels.
/// </summary>
public static class DragNotch
{
    /// <summary>The notch reaches at most this far from a keyframe.</summary>
    public const double MaxReach = 16;
    /// <summary>The share of the reach where the handle sits still on the keyframe.</summary>
    public const double HoldShare = 0.4;
    /// <summary>Keyframes closer together than this leave no room for a notch, so the handle simply follows the pointer.</summary>
    public const double MinReach = 4;

    /// <param name="pointerX">Where the pointer puts the edge.</param>
    /// <param name="keyX">The nearest keyframe the edge can use.</param>
    /// <param name="spacing">Distance from that keyframe to its closest neighbour.</param>
    /// <returns>Where to draw the handle, and whether it is resting in the notch.</returns>
    public static (double X, bool InNotch) Place(double pointerX, double keyX, double spacing)
    {
        double reach = Math.Min(MaxReach, spacing / 2 - 1);
        if (double.IsNaN(reach) || reach < MinReach) return (pointerX, false);
        double hold = reach * HoldShare;
        double d = pointerX - keyX, a = Math.Abs(d);
        if (a <= hold) return (keyX, true);
        if (a >= reach) return (pointerX, false);
        // Between the hold and the reach the handle lags the pointer, closing the gap by the edge of the reach
        return (pointerX - Math.Sign(d) * hold * (reach - a) / (reach - hold), false);
    }
}
