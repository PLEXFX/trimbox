namespace ScreenboxTrim.Engine;

/// <summary>What a dragged trim handle can snap to besides keyframes. The order is the priority when two are equally close.</summary>
public enum SnapKind { Start, Playhead }

/// <summary>
/// Picks the snap target for a dragged handle. A target takes hold when the handle comes within <see cref="EngageReach"/>
/// pixels and lets go at <see cref="ReleaseReach"/>, so it does not flicker on and off at the edge of its reach.
/// All values are screen pixels.
/// </summary>
public static class SnapPicker
{
    public const double EngageReach = 10;
    public const double ReleaseReach = 14;
    /// <summary>A held target is only given up for another one that is clearly nearer.</summary>
    public const double SwitchMargin = 4;

    /// <param name="handleX">Where the pointer puts the handle.</param>
    /// <param name="targetX">Target positions, highest priority first.</param>
    /// <param name="current">The target held a moment ago, or -1.</param>
    /// <returns>The index of the target to hold, or -1 for none.</returns>
    public static int Pick(double handleX, IReadOnlyList<double> targetX, int current)
    {
        int best = -1;
        double bestDistance = EngageReach;
        for (int i = 0; i < targetX.Count; i++)
        {
            double d = Math.Abs(handleX - targetX[i]);
            // Strictly nearer wins, so on a tie the earlier (higher priority) target stays
            if (d < bestDistance || (best < 0 && d <= EngageReach)) { best = i; bestDistance = d; }
        }
        if (current >= 0 && current < targetX.Count)
        {
            double held = Math.Abs(handleX - targetX[current]);
            if (held <= ReleaseReach)
                return best < 0 || best == current || bestDistance + SwitchMargin >= held ? current : best;
        }
        return best;
    }
}
