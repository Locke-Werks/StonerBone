using StonerBone.Game.Playback;

namespace StonerBone.Game.Animation;

/// <summary>Shared durations (seconds at 1x) and the speed scale applied to them.</summary>
public static class AnimTiming
{
    public const double Flight = 0.32;
    public const double Land = 0.14;
    public const double Resolve = 0.28;
    public const double Drain = 0.22;

    /// <summary>Skip uses its own fixed collapse budget, so its scale only matters as a floor.</summary>
    public static double Scale(PlaybackSpeed s) => s == PlaybackSpeed.Normal ? 1.0 : 0.25;
}
