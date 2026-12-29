using System.Globalization;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Session;

/// <summary>How the Solution window shows a variable, from the $VarInfo lines of the model and the Variable Info of an EES file.</summary>
/// <param name="Value">The value in the format chosen for the variable; null when it has none of its own.</param>
/// <param name="Alternate">The value in the alternate units, with those units; null without them.</param>
/// <param name="Key">The comment of a key variable; null for other variables.</param>
public sealed record VariableLook(string? Value, string? Alternate, bool Bold, bool Italic, bool Boxed, string? Key)
{
    private static readonly VariableLook Plain = new(null, null, false, false, false, null);

    /// <summary>Gives the look of each variable of a solution.</summary>
    public static Func<string, VariableLook> In(LseExecutionResult result, EesDocument? document)
    {
        var formats = document?.Variables.Where(v => v.Display.Length > 0).GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Display, StringComparer.OrdinalIgnoreCase);
        return WithFormats(result, name => formats?.GetValueOrDefault(name));
    }

    /// <param name="format">The display format of a variable in the Variable Info window, such as F2; null or empty for the automatic one.</param>
    public static Func<string, VariableLook> WithFormats(LseExecutionResult result, Func<string, string?> format)
    {
        var directives = VariableDirective.In(result.Ast);
        return name =>
        {
            var told = directives.Count == 0 ? null : VariableDirective.For(name, directives);
            if (result.Store is not { } store || !store.HasVariable(name)) return told == null ? Plain : Styled(told, null, null);
            double value = store.GetVariable(name);
            string? text = (told?.Display ?? format(name)) is { } display ? Format(value, display) : null;
            return told == null ? text == null ? Plain : Plain with { Value = text } : Styled(told, text, InOtherUnits(value, store.GetUnit(name), told.AltUnits));
        };
    }

    private static VariableLook Styled(VariableDirective told, string? value, string? alternate)
    {
        bool Is(string style) => style.Equals(told.Style, StringComparison.OrdinalIgnoreCase);
        return new(value, alternate, Is("Bold"), Is("Italic"), Is("Boxed"), told.Key);
    }

    private static string? InOtherUnits(double value, string unit, string? other)
        => other != null && double.IsFinite(value) && DimensionalUnits.TryParse(unit, out var from) && DimensionalUnits.TryParse(other, out var to) && from.HasSameDimensions(to)
            ? $"{to.FromSI(from.ToSI(value)).ToString("G5", CultureInfo.InvariantCulture)} [{other}]" : null;

    /// <summary>
    /// A value in one of EES's formats: F2 has two decimals, E3 is a power of ten with three decimals, G4 the same with four figures and an
    /// exponent that is a multiple of three, T shows hours as hours, minutes and seconds. Null for the automatic format and for others.
    /// </summary>
    public static string? Format(double value, string format)
    {
        format = format.Trim();
        if (format.Length == 0 || !double.IsFinite(value)) return null;
        bool chosen = int.TryParse(format.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int digits);
        digits = Math.Clamp(chosen ? digits : 3, 0, 12);
        switch (char.ToUpperInvariant(format[0]))
        {
            case 'F': return DiagramScene.Number(value, (1, (byte)digits));
            case 'E': return DiagramScene.Number(value, (2, (byte)digits));
            case 'A': return chosen ? DiagramScene.Number(value, (3, (byte)digits)) : null;
            case 'G':
                digits = Math.Max(1, digits);
                if (value == 0) return "0E+00";
                // Rounding first, so that 999.96 with four figures becomes 1.000E+03.
                double rounded = double.Parse(value.ToString("E" + (digits - 1), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                int power = int.Parse(rounded.ToString("E0", CultureInfo.InvariantCulture).Split('E')[1], CultureInfo.InvariantCulture);
                int third = (int)Math.Floor(power / 3.0) * 3;
                return (rounded / Math.Pow(10, third)).ToString("F" + Math.Max(0, digits - 1 - (power - third)), CultureInfo.InvariantCulture) + "E" + third.ToString("+00;-00;+00", CultureInfo.InvariantCulture);
            case 'T':
                if (Math.Abs(value) > 1e9) return null;
                long seconds = (long)Math.Round(Math.Abs(value) * 3600);
                return string.Create(CultureInfo.InvariantCulture, $"{(value < 0 && seconds > 0 ? "-" : "")}{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}");
            default: return null;
        }
    }
}
