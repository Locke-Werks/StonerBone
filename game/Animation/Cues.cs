using StonerBone.Core;
using StonerBone.Core.Playback;
using StonerBone.Game.Playback;

namespace StonerBone.Game.Animation;

/// <summary>
/// What playback tells the animation layer. Named with a Cue suffix so they never clash with the
/// SimEvent records in Core.
/// </summary>
public abstract record Cue;

public sealed record TriggerCue(string CardId, int Count) : Cue;
public sealed record ResolveCue(string CardId, StepTarget Target, Num Life, Num Damage, int Count) : Cue;
public sealed record DrawCue(string CardId) : Cue;
public sealed record PlayCue(string CardId) : Cue;
public sealed record TokenCue(string CardId, string SourceCardId) : Cue;
public sealed record LeaveCue(string CardId) : Cue;
public sealed record StatCue(StepTarget Target, Num Delta) : Cue;
public sealed record BeginCue(int StepCount) : Cue;
public sealed record EndCue(bool Skipped, long TotalTriggers) : Cue;

/// <summary>Receives cues from playback. Reset must return every pooled node and stop every tween.</summary>
public interface ICueSink
{
    void Cue(Cue cue);
    void Reset();
    PlaybackSpeed Speed { set; }
}
