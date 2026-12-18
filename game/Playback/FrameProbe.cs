using System.Diagnostics;

namespace StonerBone.Game.Playback;

/// <summary>
/// Main-thread milliseconds spent this frame in each per-frame system, summed by the systems
/// themselves and cleared by the cascade autotest after it reads them, so a slow frame can be
/// pinned on its owner. Costs two timestamps per call; nothing allocates.
/// </summary>
public static class FrameProbe
{
    public static double Board, Hand, Stack, Layer, Rebuild, PlayCall;

    public static long Now() => Stopwatch.GetTimestamp();

    public static double Since(long t0) => Stopwatch.GetElapsedTime(t0).TotalMilliseconds;

    public static void Clear() => Board = Hand = Stack = Layer = Rebuild = PlayCall = 0;
}
