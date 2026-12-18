using System.Diagnostics;
using System.Numerics;
using System.Text.RegularExpressions;
using StonerBone.Core;

namespace StonerBone.Core.Tests;

public class NumTests
{
    private static BigInteger P10(int exp) => BigInteger.Pow(10, exp);

    [Theory]
    [InlineData(0, "0")]
    [InlineData(7, "7")]
    [InlineData(999, "999")]
    [InlineData(-42, "-42")]
    [InlineData(-999, "-999")]
    [InlineData(1000, "1K")]
    [InlineData(1001, "1K")]
    [InlineData(1500, "1.5K")]
    [InlineData(1999, "1.99K")]
    [InlineData(12345, "12.3K")]
    [InlineData(48211, "48.2K")]
    [InlineData(999_999, "999K")]
    [InlineData(1_000_000, "1M")]
    [InlineData(1_234_567, "1.23M")]
    [InlineData(12_345_678, "12.3M")]
    [InlineData(123_456_789, "123M")]
    [InlineData(1_500_000_000, "1.5B")]
    [InlineData(4_500_000_000_000, "4.5T")]
    [InlineData(999_999_999_999_999, "999T")]
    [InlineData(1_000_000_000_000_000, "1Qa")]
    [InlineData(-1000, "-1K")]
    [InlineData(-1_234_567, "-1.23M")]
    public void ToDisplay_formats(long v, string s) => Assert.Equal(s, ((Num)v).ToDisplay());

    [Fact]
    public void ToDisplay_named_suffixes_in_order()
    {
        string[] names = { "K", "M", "B", "T", "Qa", "Qi", "Sx", "Sp", "Oc", "No", "Dc" };
        for (var i = 0; i < names.Length; i++)
            Assert.Equal("1" + names[i], new Num(P10(3 * (i + 1))).ToDisplay());
    }

    [Fact]
    public void ToDisplay_letter_suffixes_start_at_1e36()
    {
        Assert.Equal("1Dc", new Num(P10(33)).ToDisplay());
        Assert.Equal("999Dc", new Num(P10(36) - 1).ToDisplay());
        Assert.Equal("1aa", new Num(P10(36)).ToDisplay());
        Assert.Equal("1ab", new Num(P10(39)).ToDisplay());
        Assert.Equal("1az", new Num(P10(36 + 3 * 25)).ToDisplay());
        Assert.Equal("1ba", new Num(P10(36 + 3 * 26)).ToDisplay());
        Assert.Equal("1zz", new Num(P10(36 + 3 * 675)).ToDisplay());
    }

    [Fact]
    public void ToDisplay_keeps_growing_letters_past_zz()
    {
        Assert.Equal("1aaa", new Num(P10(36 + 3 * 676)).ToDisplay());
        Assert.Equal("1aab", new Num(P10(36 + 3 * 677)).ToDisplay());
        // 10^2100: group 700, letter index 688, three letters (688 - 676 = 12 = "aam").
        Assert.Equal("1aam", new Num(P10(3 * 700)).ToDisplay());
        Assert.Equal("1.5aam", new Num(P10(3 * 700) / 2 * 3).ToDisplay());
        Assert.Equal("-1.5aam", new Num(-(P10(3 * 700) / 2 * 3)).ToDisplay());
    }

    [Fact]
    public void ToDisplay_truncates_at_digit_boundaries_for_huge_values()
    {
        // One below a power of ten must stay on the lower suffix and never round up.
        Assert.Equal("999alz", new Num(P10(3000) - 1).ToDisplay());
        Assert.Equal("1ama", new Num(P10(3000)).ToDisplay());
        Assert.Equal("1.01ama", new Num(P10(3000) + P10(2998)).ToDisplay());
        Assert.Equal("1ama", new Num(P10(3000) + P10(2997) - 1).ToDisplay());
        Assert.Equal("1ama", new Num(P10(3000) + P10(2998) - 1).ToDisplay());
    }

    [Fact]
    public void ToDisplay_huge_has_no_exponent_or_commas()
    {
        Assert.Equal("4.2do", new Num(BigInteger.Parse("42" + new string('0', 311))).ToDisplay());
    }

    [Fact]
    public void Arithmetic_does_not_overflow_past_long()
    {
        Num n = long.MaxValue;
        var big = n * n * n * n * n * n * n * n * n * n * n * n * n * n * n * n;
        Assert.True(big > n);
        Assert.Equal((big + 1) - 1, big);
        Assert.Matches(new Regex(@"^\d{1,3}(\.\d{1,2})?[A-Za-z]+$"), big.ToDisplay());
    }

    [Fact]
    public void ToDisplay_two_million_bit_value_is_fast()
    {
        var v = (BigInteger.One << 2_000_000) | 12345;
        var n = new Num(v);
        n.ToDisplay(); // warm up the JIT
        var sw = Stopwatch.StartNew();
        var s = n.ToDisplay();
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 500, $"took {sw.ElapsedMilliseconds} ms");
        Assert.Matches(new Regex(@"^\d{1,3}(\.\d{1,2})?[a-z]{4}$"), s);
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
