namespace StonerBone.Core.Tests;

/// <summary>A Fact that runs only in Release builds; timings from Debug code mean nothing.</summary>
public sealed class ReleaseFactAttribute : FactAttribute
{
    public ReleaseFactAttribute()
    {
#if DEBUG
        Skip = "Perf test: run with dotnet test -c Release --filter Category=Perf";
#endif
    }
}
