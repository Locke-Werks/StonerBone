using System.Numerics;

namespace StonerBone.Core;

/// <summary>Arbitrary-size integer for damage, life and charge totals.</summary>
public readonly struct Num : IComparable<Num>, IEquatable<Num>
{
    private static readonly BigInteger Thousand = 1000;
    private static readonly string[] NamedSuffixes = { "", "K", "M", "B", "T", "Qa", "Qi", "Sx", "Sp", "Oc", "No", "Dc" };

    public BigInteger Value { get; }

    public Num(BigInteger value) => Value = value;

    public static Num Zero => default;

    public static implicit operator Num(long v) => new(v);

    public static Num operator +(Num a, Num b) => new(a.Value + b.Value);
    public static Num operator -(Num a, Num b) => new(a.Value - b.Value);
    public static Num operator *(Num a, Num b) => new(a.Value * b.Value);

    public static bool operator <(Num a, Num b) => a.Value < b.Value;
    public static bool operator >(Num a, Num b) => a.Value > b.Value;
    public static bool operator <=(Num a, Num b) => a.Value <= b.Value;
    public static bool operator >=(Num a, Num b) => a.Value >= b.Value;
    public static bool operator ==(Num a, Num b) => a.Value == b.Value;
    public static bool operator !=(Num a, Num b) => a.Value != b.Value;

    public int CompareTo(Num other) => Value.CompareTo(other.Value);
    public bool Equals(Num other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is Num n && Equals(n);
    public override int GetHashCode() => Value.GetHashCode();
    public override string ToString() => Value.ToString();

    /// <summary>
    /// Under 1000: the plain integer. From 1000: three significant digits and a suffix, K M B T Qa Qi
    /// Sx Sp Oc No Dc, then aa, ab, ... zz, aaa and on (1e36 is aa). Truncates rather than rounds so a
    /// value never displays as larger than it is. Never uses commas or an exponent.
    /// </summary>
    public string ToDisplay()
    {
        var sign = Value.Sign < 0 ? "-" : "";
        var abs = BigInteger.Abs(Value);

        if (abs < Thousand)
            return sign + ((int)abs).ToString(System.Globalization.CultureInfo.InvariantCulture);

        var (exp, lead3) = LeadingDigits(abs);
        var group = exp / 3;
        var intDigits = exp % 3 + 1; // 1..3 digits before the point
        var text = lead3.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var frac = text[intDigits..].TrimEnd('0');
        return sign + text[..intDigits] + (frac.Length > 0 ? "." + frac : "") + Suffix(group);
    }

    /// <summary>The suffix for the thousands group (1 = K). Letters run aa..zz, then aaa.. and so on.</summary>
    private static string Suffix(int group)
    {
        if (group < NamedSuffixes.Length) return NamedSuffixes[group];
        var index = (long)group - NamedSuffixes.Length; // 0 = aa
        var len = 2;
        long span = 26 * 26;
        while (index >= span)
        {
            index -= span;
            len++;
            span *= 26;
        }
        var chars = new char[len];
        for (var i = len - 1; i >= 0; i--)
        {
            chars[i] = (char)('a' + (int)(index % 26));
            index /= 26;
        }
        return new string(chars);
    }

    /// <summary>
    /// Decimal exponent of <paramref name="abs"/> (digits - 1) and its leading three digits as 100..999.
    /// BigInteger.ToString and division are quadratic, so a value with millions of digits takes its
    /// magnitude from the top 64 bits and a double log10 instead. A double is only good to about 1e-10
    /// there, so when the result lands near a three-digit boundary it is settled exactly by comparing
    /// against multiples of a power of ten, which is linear in the size.
    /// </summary>
    private static (int Exp, int Lead3) LeadingDigits(BigInteger abs)
    {
        var bits = abs.GetBitLength();
        if (bits < 1000)
        {
            var s = abs.ToString();
            return (s.Length - 1, int.Parse(s.AsSpan(0, 3), provider: System.Globalization.CultureInfo.InvariantCulture));
        }

        var shift = (int)(bits - 64);
        var top = (double)(abs >> shift);
        var log = Math.Log10(top) + shift * Math.Log10(2);
        var exp = (int)Math.Floor(log);
        var x = Math.Pow(10, log - exp) * 100;
        var m = (int)Math.Floor(x);
        if (x - m > 1e-5 && m + 1 - x > 1e-5 && m >= 100 && m <= 999)
            return (exp, m);

        // Near a boundary: clamp the guess into range and correct it with exact comparisons.
        if (m >= 1000) { m = 100; exp++; }
        else if (m < 100) { m = 999; exp--; }
        while (true)
        {
            var p = BigInteger.Pow(10, exp - 2);
            if (abs < m * p)
            {
                if (--m < 100) { m = 999; exp--; }
            }
            else if (abs >= (m + 1) * p)
            {
                if (++m >= 1000) { m = 100; exp++; }
            }
            else
            {
                return (exp, m);
            }
        }
    }
}
