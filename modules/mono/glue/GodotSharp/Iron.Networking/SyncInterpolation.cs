namespace Iron.Networking;

/// <summary>
/// Receive-side smoothing for members flagged Interpolate: the presentation layer eases the visible value
/// toward the latest received target instead of snapping. Only float and double members smooth (engine
/// structs arrive pre-flattened to floats); everything else applies directly. The math is engine-independent
/// so session tests pin it without a running scene tree.
/// </summary>
public static class SyncInterpolation
{
    /// <summary>Whether values of <paramref name="type"/> are smoothed.</summary>
    public static bool IsInterpolatable(Type type) => type == typeof(float) || type == typeof(double);

    /// <summary>
    /// Frame-rate independent blend factor for an exponential approach rate.
    /// </summary>
    /// <param name="ratePerSecond">Approach rate.</param>
    /// <param name="deltaSeconds">Frame time.</param>
    public static float Alpha(float ratePerSecond, float deltaSeconds) =>
        1f - MathF.Exp(-ratePerSecond * Math.Max(0f, deltaSeconds));

    /// <summary>
    /// One smoothing step toward the latest received target. Snaps when the remaining gap is negligible so
    /// values settle exactly instead of approaching forever.
    /// </summary>
    public static float Step(float current, float target, float alpha)
    {
        float next = current + (target - current) * alpha;
        return MathF.Abs(target - next) < 1e-4f ? target : next;
    }

    /// <summary>One smoothing step toward <paramref name="target"/> (double precision).</summary>
    public static double Step(double current, double target, float alpha)
    {
        double next = current + (target - current) * alpha;
        return Math.Abs(target - next) < 1e-9 ? target : next;
    }
}
