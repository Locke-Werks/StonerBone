using System.Numerics;
using StonerBone.Core;

namespace StonerBone.Core.Tests;

public class NumTests
{
    [Theory]
    [InlineData(999, "999")]
    [InlineData(48211, "48,211")]
    [InlineData(1_234_567, "1.23M")]
    [InlineData(4_500_000_000_000, "4.50T")]
    public void ToDisplay_formats(long v, string s) => Assert.Equal(s, ((Num)v).ToDisplay());

    [Fact]
    public void ToDisplay_huge_uses_exponent() =>
        Assert.Equal("4.20e312", new Num(BigInteger.Parse("42" + new string('0', 311))).ToDisplay());

    [Theory]
    [InlineData(0, "0")]
    [InlineData(999_999, "999,999")]
    [InlineData(1_000_000, "1.00M")]
    [InlineData(1_500_000_000, "1.50B")]
    [InlineData(12_345_678, "12.3M")]
    [InlineData(123_456_789, "123M")]
    [InlineData(999_999_999_999_999, "999T")]
    [InlineData(1_000_000_000_000_000, "1.00e15")]
    [InlineData(-48211, "-48,211")]
    [InlineData(-1_234_567, "-1.23M")]
    public void ToDisplay_boundaries(long v, string s) => Assert.Equal(s, ((Num)v).ToDisplay());

    [Fact]
    public void Arithmetic_does_not_overflow_past_long()
    {
        Num n = long.MaxValue;
        var big = n * n * n * n * n * n * n * n * n * n * n * n * n * n * n * n;
        Assert.True(big > n);
        Assert.Equal((big + 1) - 1, big);
        Assert.Contains("e", big.ToDisplay());
    }

    [Fact]
    public void Zero_and_comparison()
    {
        Assert.Equal(Num.Zero, (Num)0);
        Assert.True(((Num)3).CompareTo((Num)5) < 0);
        Assert.True((Num)5 > (Num)3);
        Assert.True((Num)5 >= (Num)5);
        Assert.True((Num)3 < (Num)5);
        Assert.True((Num)3 <= (Num)3);
        Assert.Equal((Num)7, (Num)3 + (Num)4);
        Assert.Equal((Num)(-1), (Num)3 - (Num)4);
        Assert.Equal((Num)12, (Num)3 * (Num)4);
    }
}
