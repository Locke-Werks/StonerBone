using System.Numerics;

namespace StonerBone.Core;

/// <summary>Arbitrary-size integer for damage, life and charge totals.</summary>
public readonly struct Num : IComparable<Num>, IEquatable<Num>
{
    private static readonly BigInteger Million = 1_000_000;
    private static readonly BigInteger Quadrillion = BigInteger.Pow(10, 15);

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
    /// Under 1,000,000: comma grouped. Up to 10^15: three significant digits with K/M/B/T.
    /// Beyond: d.dde&lt;exp&gt;. Truncates rather than rounds so a value never displays as larger than it is.
    /// </summary>
    public string ToDisplay()
    {
        var sign = Value.Sign < 0 ? "-" : "";
        var abs = BigInteger.Abs(Value);

        if (abs < Million)
            return sign + ((long)abs).ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

        var digits = abs.ToString();
        if (abs < Quadrillion)
        {
            // 7..15 digits: 1M..999T. Group by thousands to pick the suffix.
            var group = (digits.Length - 1) / 3; // 2=M, 3=B, 4=T
            var suffix = group switch { 2 => "M", 3 => "B", _ => "T" };
            var lead = digits.Length - group * 3; // 1..3 digits before the point
            var decimals = 3 - lead; // keep exactly 3 significant digits
            var frac = decimals > 0 ? "." + digits.Substring(lead, decimals) : "";
            return $"{sign}{digits[..lead]}{frac}{suffix}";
        }

        var exp = digits.Length - 1;
        return $"{sign}{digits[0]}.{digits.Substring(1, 2)}e{exp}";
    }
}
