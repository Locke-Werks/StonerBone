using System;
using System.Collections.Generic;
using StonerBone.Core.Sim;

namespace StonerBone.Game.Playback;

public enum PlaybackSpeed { Normal, Fast, Skip }

/// <summary>
/// Shows a resolved event stream. The screen hands every Play, EndTurn and Auto result here and
/// ignores input (speed buttons aside) until done is called.
/// </summary>
public interface IPlaybackSink
{
    PlaybackSpeed Speed { get; set; }

    void Play(IReadOnlyList<SimEvent> events, RunState finalState, Action done);

    /// <summary>Drops any playback in progress without calling its done (a new run replaced it).</summary>
    void Cancel();
}

/// <summary>No animation: jumps straight to the final state. Speed is accepted and ignored.</summary>
public sealed class InstantPlayback : IPlaybackSink
{
    private readonly Action<RunState> _refresh;

    public InstantPlayback(Action<RunState> refresh) => _refresh = refresh;

    public PlaybackSpeed Speed { get; set; } = PlaybackSpeed.Normal;

    public void Play(IReadOnlyList<SimEvent> events, RunState finalState, Action done)
    {
        _refresh(finalState);
        done();
    }

    public void Cancel() { }
}
