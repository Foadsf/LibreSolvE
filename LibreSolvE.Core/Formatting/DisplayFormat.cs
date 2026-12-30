using System.Globalization;

namespace LibreSolvE.Core.Formatting;

/// <summary>
/// The formats that EES shows numbers in, for variables, columns of tables, plot axes and Diagram windows. A letter says how and a number
/// how precisely: A automatic, N significant figures, F decimals, E a power of ten, G a power of a thousand, T hours as a time (T1 hours and
/// minutes, T2 with seconds), D days since 30 December 1899 as a date (D1 to D9), H not at all.
/// </summary>
public static class DisplayFormat
{
    /// <summary>The letters by the number that EES has for them in its files; S is a text.</summary>
    private const string Letters = "EFHASGTND";
    public const byte Exponential = 0, Decimals = 1, Hidden = 2, Automatic = 3, Text = 4, Engineering = 5, Time = 6, Significant = 7, Date = 8;

    /// <summary>What there is to choose from, with an example of each.</summary>
    public static readonly IReadOnlyList<(string Format, string Name)> Choices = new[]
    {
        ("", "Automatic"), ("N4", "Significant figures"), ("F2", "Fixed decimals"), ("E3", "Exponential"), ("G4", "Engineering"),
        ("T1", "Time, hr:min"), ("T2", "Time, hr:min:sec"),
        ("D9", "Date, yyyy-m-d"), ("D1", "Date, d/m/yyyy"), ("D2", "Date, m/d/yyyy"), ("D3", "Date, d/m/yy"), ("D4", "Date, m/d/yy"), ("D5", "Date, d-m-yy"), ("D6", "Date, m-d-yy"),
        ("D7", "Date, d month yyyy"), ("D8", "Date, month d yyyy"), ("H", "Hidden")
    };

    private static readonly string[] Dates = { "yyyy-MM-dd", "d/M/yyyy", "M/d/yyyy", "d/M/yy", "M/d/yy", "d-M-yy", "M-d-yy", "d MMMM yyyy", "MMMM d yyyy", "yyyy-M-d" };

    /// <summary>The format as text; empty for the usual one and for texts.</summary>
    public static string Say((byte Style, byte Digits) format) => format switch
    {
        (Automatic, 3) or (Text, _) => "",
        (Hidden, _) => "H",
        (Time, 0) => "T",
        (Date, 0) => "D",
        _ => format.Style < Letters.Length ? $"{Letters[format.Style]}{format.Digits}" : ""
    };

    /// <summary>Reads what <see cref="Say"/> gives, and EES's TM and TS for times. False when there is no such format.</summary>
    public static bool TryRead(string? text, out (byte Style, byte Digits) format)
    {
        format = (Automatic, 3);
        text = text?.Trim().ToUpperInvariant() ?? "";
        if (text.Length == 0) return true;
        int style = Letters.IndexOf(text[0]);
        if (style is < 0 or Text) return false;
        if (style == Time && text is "TM" or "TS") { format = (Time, text == "TM" ? (byte)1 : (byte)2); return true; }
        byte digits = style is Time or Date or Hidden ? (byte)0 : (byte)3;
        if (text.Length > 1 && !byte.TryParse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out digits)) return false;
        if (style == Time && digits > 2) digits = 0; // T3, with the digits of the other formats, is a time as well
        if (digits > style switch { Date => 9, Hidden => 0, _ => 12 }) return false;
        format = ((byte)style, digits);
        return true;
    }

    /// <summary>A number in a format. One that has no such form, such as a date before the year 1, is shown automatically, and so is a hidden one.</summary>
    public static string Show(double value, (byte Style, byte Digits) format)
    {
        var c = CultureInfo.InvariantCulture;
        int digits = Math.Clamp((int)format.Digits, 0, 12);
        switch (format.Style)
        {
            case Decimals: return value.ToString("F" + digits, c);
            case Exponential: return Power(value, digits);
            case Significant:
                digits = Math.Max(1, digits);
                if (value == 0 || !double.IsFinite(value)) return value.ToString(c);
                double kept = double.Parse(value.ToString("E" + (digits - 1), c), c);
                int size = Exponent(kept);
                return size is < -4 or > 9 ? Power(kept, digits - 1) : kept.ToString("F" + Math.Max(0, digits - 1 - size), c);
            case Engineering:
                digits = Math.Max(1, digits);
                if (value == 0) return "0E+00";
                // Rounding first, so that 999.96 with four figures becomes 1.000E+03.
                double rounded = double.Parse(value.ToString("E" + (digits - 1), c), c);
                int power = Exponent(rounded), third = (int)Math.Floor(power / 3.0) * 3;
                return (rounded / Math.Pow(10, third)).ToString("F" + Math.Max(0, digits - 1 - (power - third)), c) + "E" + third.ToString("+00;-00;+00", c);
            case Time when Math.Abs(value) <= 1e9:
                bool whole = format.Digits == 1;
                long parts = (long)Math.Round(Math.Abs(value) * (whole ? 60 : 3600));
                string sign = value < 0 && parts > 0 ? "-" : "";
                return whole ? string.Create(c, $"{sign}{parts / 60}:{parts % 60:00}") : string.Create(c, $"{sign}{parts / 3600}:{parts / 60 % 60:00}:{parts % 60:00}");
            case Date when value is > -650000 and < 2950000:
                return DateTime.FromOADate(Math.Floor(value)).ToString(Dates[Math.Min((int)format.Digits, 9)], c);
            case Automatic: return Usual(value, digits);
            default: return Usual(value, 3);
        }
    }

    private static int Exponent(double value) => int.Parse(value.ToString("E15", CultureInfo.InvariantCulture).Split('E')[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    private static string Power(double value, int digits) => value.ToString((digits > 0 ? "0." + new string('0', digits) : "0") + "E+00", CultureInfo.InvariantCulture);

    /// <summary>The automatic format shows one figure more than its number, as EES does.</summary>
    private static string Usual(double value, int digits)
    {
        double size = Math.Abs(value);
        if (value == Math.Round(value) && size < 1e6) return value.ToString("0", CultureInfo.InvariantCulture);
        if (size is >= 1e6 or < 1e-4) return Power(value, Math.Max(2, digits));
        int decimals = Math.Clamp(digits - (int)Math.Floor(Math.Log10(size)), 0, 10);
        return value.ToString("F" + decimals, CultureInfo.InvariantCulture);
    }
}
