using System.Diagnostics;
using StonerBone.Core.Sim;
using Xunit.Abstractions;
using static StonerBone.Core.Tests.EngineTestKit;

namespace StonerBone.Core.Tests;

public class PerfTests(ITestOutputHelper output)
{
    /// <summary>Meaningful only in Release: dotnet test -c Release --filter Category=Perf</summary>
    [Fact]
    [Trait("Category", "Perf")]
    public void Engine_deck_250_resolves_under_2s()
    {
        // Worst play from a 250-card engine deck: 249 engines on the board, then the spark
        // that sets off the lifegain/damage loop. Every event fans out to ~100 triggers.
        var board = new List<string>();
        for (var i = 0; i < 83; i++) board.AddRange(new[] { "conduit", "bloodbloom", "echo" });
        var run = Setup(7, board.ToArray());
        Assert.Equal(249, run.State.Board.Count);

        var sw = Stopwatch.StartNew();
        var events = PlayCard(run, "gain5");
        sw.Stop();

        output.WriteLine($"{events.Count:N0} events in {sw.ElapsedMilliseconds} ms; " +
            $"GC pause total {GC.GetTotalPauseDuration().TotalMilliseconds:F0} ms, gen2 count {GC.CollectionCount(2)}");
        Assert.IsType<CapReached>(events[^1]);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"Took {sw.ElapsedMilliseconds} ms.");
    }
}
