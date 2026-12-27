// LibreSolvE.Core/Units/ExactRational.cs
using System;
using System.Globalization;

namespace LibreSolvE.Core.Units;

/// <summary>
/// Exact reduced rational number (Num / Den with Den &gt; 0 and gcd(|Num|, Den) = 1).
/// Powers exact fractional dimension exponents (e.g., x^(1/2), R_h^(2/3)) and
/// zero-rounding-error Gauss-Jordan RREF over Q for the Buckingham Pi Theorem.
/// </summary>
public readonly struct ExactRational : IEquatable<ExactRational>, IComparable<ExactRational>
{
    public long Num { get; }
    public long Den { get; }

    public static readonly ExactRational Zero = new(0, 1);
    public static readonly ExactRational One = new(1, 1);

    public ExactRational(long num, long den = 1)
    {
        if (den == 0) throw new DivideByZeroException("Rational denominator cannot be zero.");
        if (num == 0) { Num = 0; Den = 1; return; }
        if (den < 0) { num = -num; den = -den; }
        long g = Gcd(Math.Abs(num), den);
        Num = num / g;
        Den = den / g;
    }

    public bool IsZero => Num == 0;
    public bool IsInteger => Den == 1;
    public double ToDouble() => (double)Num / Den;
    public int ToIntExact() => Den == 1 ? (int)Num : throw new InvalidOperationException($"Rational {this} is not an integer.");
    public int ToIntRounded() => (int)Math.Round(ToDouble());

    public static ExactRational FromDouble(double value, int maxDen = 120)
    {
        if (!double.IsFinite(value)) throw new ArgumentException($"Non-finite rational value: {value}");
        if (Math.Abs(value) < 1e-12) return Zero;
        double rounded = Math.Round(value);
        if (Math.Abs(value - rounded) < 1e-9) return new ExactRational((long)rounded, 1);

        // Continued-fraction best rational approximation up to maxDen
        long bestN = (long)rounded, bestD = 1;
        double bestErr = Math.Abs(value - rounded);
        for (int d = 2; d <= maxDen; d++)
        {
            long n = (long)Math.Round(value * d);
            double err = Math.Abs(value - (double)n / d);
            if (err < bestErr - 1e-12)
            {
                bestErr = err;
                bestN = n;
                bestD = d;
                if (bestErr < 1e-9) break;
            }
        }
        return new ExactRational(bestN, bestD);
    }

    public static bool TryFromDouble(double value, out ExactRational rational, int maxDen = 24)
    {
        rational = Zero;
        if (!double.IsFinite(value)) return false;
        var cand = FromDouble(value, maxDen);
        if (Math.Abs(cand.ToDouble() - value) < 1e-6)
        {
            rational = cand;
            return true;
        }
        return false;
    }

    public static long Gcd(long a, long b)
    {
        a = Math.Abs(a);
        b = Math.Abs(b);
        while (b != 0)
        {
            long t = a % b;
            a = b;
            b = t;
        }
        return a == 0 ? 1 : a;
    }

    public static long Lcm(long a, long b)
    {
        a = Math.Abs(a);
        b = Math.Abs(b);
        if (a == 0 || b == 0) return 0;
        return (a / Gcd(a, b)) * b;
    }

    public ExactRational Abs() => new(Math.Abs(Num), Den);

    public static ExactRational operator -(ExactRational a) => new(-a.Num, a.Den);
    public static ExactRational operator +(ExactRational a, ExactRational b) => new(a.Num * b.Den + b.Num * a.Den, a.Den * b.Den);
    public static ExactRational operator -(ExactRational a, ExactRational b) => new(a.Num * b.Den - b.Num * a.Den, a.Den * b.Den);
    public static ExactRational operator *(ExactRational a, ExactRational b)
    {
        long g1 = Gcd(a.Num, b.Den);
        long g2 = Gcd(b.Num, a.Den);
        return new ExactRational((a.Num / g1) * (b.Num / g2), (a.Den / g2) * (b.Den / g1));
    }
    public static ExactRational operator /(ExactRational a, ExactRational b)
    {
        if (b.IsZero) throw new DivideByZeroException();
        return a * new ExactRational(b.Den, b.Num);
    }

    public static implicit operator ExactRational(int v) => new(v, 1);
    public static implicit operator ExactRational(long v) => new(v, 1);

    public bool Equals(ExactRational other) => Num == other.Num && Den == other.Den;
    public override bool Equals(object? obj) => obj is ExactRational r && Equals(r);
    public override int GetHashCode() => HashCode.Combine(Num, Den);
    public int CompareTo(ExactRational other) => (Num * other.Den).CompareTo(other.Num * Den);
    public static bool operator ==(ExactRational a, ExactRational b) => a.Equals(b);
    public static bool operator !=(ExactRational a, ExactRational b) => !a.Equals(b);
    public static bool operator <(ExactRational a, ExactRational b) => a.CompareTo(b) < 0;
    public static bool operator >(ExactRational a, ExactRational b) => a.CompareTo(b) > 0;
    public static bool operator <=(ExactRational a, ExactRational b) => a.CompareTo(b) <= 0;
    public static bool operator >=(ExactRational a, ExactRational b) => a.CompareTo(b) >= 0;

    public override string ToString()
        => Den == 1
            ? Num.ToString(CultureInfo.InvariantCulture)
            : $"{Num.ToString(CultureInfo.InvariantCulture)}/{Den.ToString(CultureInfo.InvariantCulture)}";
}
