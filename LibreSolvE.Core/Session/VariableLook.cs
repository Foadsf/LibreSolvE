using System.Globalization;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Formatting;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Session;

/// <summary>How the Solution window shows a variable, from the $VarInfo lines of the model and the Variable Info of an EES file.</summary>
/// <param name="Value">The value in the format chosen for the variable; null when it has none of its own.</param>
/// <param name="Alternate">The value in the alternate units, with those units; null without them.</param>
/// <param name="Key">The comment of a key variable; null for other variables.</param>
public sealed record VariableLook(string? Value, string? Alternate, bool Bold, bool Italic, bool Boxed, string? Key)
{
    /// <summary>True for a variable with the format H, which the Solution window leaves out.</summary>
    public bool Hidden { get; init; }
    /// <summary>The place among the key variables.</summary>
    public int KeyOrder { get; init; }

    private static readonly VariableLook Plain = new(null, null, false, false, false, null);

    /// <summary>Gives the look of each variable of a solution.</summary>
    public static Func<string, VariableLook> In(LseExecutionResult result, EesDocument? document)
    {
        var formats = document?.Variables.Where(v => v.Display.Length > 0).GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Display, StringComparer.OrdinalIgnoreCase);
        var keys = document?.Variables.Where(v => v.KeyOrder > 0).GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => ((int, string)?)(g.First().KeyOrder, g.First().KeyComment), StringComparer.OrdinalIgnoreCase);
        return WithFormats(result, name => formats?.GetValueOrDefault(name), name => keys?.GetValueOrDefault(name));
    }

    /// <param name="format">The display format of a variable in the Variable Info window, such as F2; null or empty for the automatic one.</param>
    /// <param name="key">The place among the key variables and the comment of one; null for other variables. A $VarInfo line counts before it.</param>
    public static Func<string, VariableLook> WithFormats(LseExecutionResult result, Func<string, string?> format, Func<string, (int Order, string Comment)?>? key = null)
    {
        var directives = VariableDirective.In(result.Ast);
        return name =>
        {
            var told = directives.Count == 0 ? null : VariableDirective.For(name, directives);
            VariableLook WithKey(VariableLook look)
                => told?.Key != null ? look with { KeyOrder = key?.Invoke(name)?.Order ?? short.MaxValue + directives.TakeWhile(d => d.Key == null || !d.Names(name)).Count() }
                : key?.Invoke(name) is { } own ? look with { Key = own.Comment, KeyOrder = own.Order } : look;
            if (result.Store is not { } store || !store.HasVariable(name)) return WithKey(told == null ? Plain : Styled(told, null, null));
            double value = store.GetVariable(name);
            string? display = told?.Display ?? format(name), text = display != null ? Format(value, display) : null;
            var look = told == null ? text == null ? Plain : Plain with { Value = text } : Styled(told, text, InOtherUnits(value, store.GetUnit(name), told.AltUnits));
            return WithKey(display?.Trim().ToUpperInvariant() == "H" ? look with { Hidden = true } : look);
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

    /// <summary>A value in one of the formats of <see cref="DisplayFormat"/>. Null for the automatic format, for a hidden value and for formats that there are not.</summary>
    public static string? Format(double value, string format)
        => format.Trim().Length > 0 && format.Trim().ToUpperInvariant() != "A" && double.IsFinite(value) && DisplayFormat.TryRead(format, out var known) && known.Style != DisplayFormat.Hidden ? DisplayFormat.Show(value, known) : null;
}
