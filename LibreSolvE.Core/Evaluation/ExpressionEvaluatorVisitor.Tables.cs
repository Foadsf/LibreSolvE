using System.Globalization;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Properties;
using MathNet.Numerics;

namespace LibreSolvE.Core.Evaluation;

/// <summary>EES's text, date, file and table functions, whose arguments are not all numbers.</summary>
public partial class ExpressionEvaluatorVisitor
{
    private static readonly HashSet<string> TableAndFileFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Date", "Time", "TimeStamp", "FileExists", "NFileRows", "LookupCol", "LookupCol1", "LookupRow1", "Interpolate3", "Differentiate1", "Differentiate2", "NArrayRows", "NArrayColumns",
        "SumLookup", "MinLookup", "MaxLookup", "AvgLookup", "StdDevLookup", "SumParametric", "MinParametric", "MaxParametric", "AvgParametric", "StdDevParametric", "NParametricRows", "NParametricColumns",
        "Uncert.ParDif", "Uncert.Percent", "UncertaintyOf"
    };

    /// <summary>The value of a function without arguments that reads as a text variable, such as DATE$.</summary>
    private string? TextConstant(string name) => name.ToUpperInvariant() switch
    {
        "DATE$" => DateTime.Now.ToString("d", CultureInfo.CurrentCulture),
        "TIME$" => DateTime.Now.ToString("T", CultureInfo.CurrentCulture),
        "EESPROGRAMDIR$" => AppContext.BaseDirectory,
        "EESFILEDIR$" => _statementExecutor?.BaseDirectory is { Length: > 0 } folder ? Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar : "",
        "EESFILENAME$" => _statementExecutor?.ModelPath ?? "",
        _ => null
    };

    /// <summary>Text functions beyond the basic ones; null when the name is not one of them.</summary>
    private string? TextFunction(string name, List<ExpressionNode> args)
    {
        string Text(int i) => i < args.Count ? EvaluateString(args[i]) : throw new ArgumentException($"{name} needs {i + 1} argument(s).");
        double Number(int i) => i < args.Count ? Evaluate(args[i]) : throw new ArgumentException($"{name} needs {i + 1} argument(s).");
        switch (name)
        {
            case "IF$":
                if (args.Count != 5) throw new ArgumentException("IF$ needs five arguments: IF$(A, B, X$, Y$, Z$).");
                double a = Number(0), b = Number(1);
                return Text(a < b ? 2 : a == b ? 3 : 4);
            case "CHR$": return ((char)(int)Math.Round(Number(0))).ToString();
            case "TRIM$": return Text(0).Trim();
            case "DATE$": return DateTime.FromOADate(Number(0)).ToString("d", CultureInfo.CurrentCulture);
            case "SHORTFILENAME$": return Text(0)[(LastSeparator(Text(0)) + 1)..];
            case "CHANGEFILEDIR$":
            {
                string folder = Text(1), file = Text(0)[(LastSeparator(Text(0)) + 1)..];
                return folder.Length == 0 || folder[^1] is '\\' or '/' ? folder + file : folder + (folder.Contains('/') ? '/' : '\\') + file;
            }
            case "CHANGEFILEEXT$":
            {
                string file = Text(0), extension = Text(1);
                int dot = file.LastIndexOf('.');
                return (dot > LastSeparator(file) ? file[..dot] : file) + (extension.Length == 0 || extension[0] == '.' ? extension : "." + extension);
            }
            case "TIMESTAMP$": return FileAt(Text(0)) is { } path ? File.GetLastWriteTime(path).ToString("G", CultureInfo.CurrentCulture) : "File not found";
            case "UNITSOF$": return args.Count == 1 && args[0] is VariableNode or ArrayAccessNode ? _variableStore.GetUnit(args[0] is ArrayAccessNode e ? ResolveArrayName(e) : ((VariableNode)args[0]).Name) ?? "" : throw new ArgumentException("UnitsOf$ needs one variable.");
            case "LOOKUPTABNAME$": return TabName(LookupTables.GetAllTables().Where(t => !t.IsParametric), Number(0));
            case "TABLETABNAME$": return TabName(LookupTables.GetAllTables().Where(t => t.IsParametric), Number(0));
            default: return null;
        }

        static string TabName(IEnumerable<Analysis.LookupTable> tables, double tab) => tables.ElementAtOrDefault((int)Math.Round(tab) - 1)?.Name ?? "";
        static int LastSeparator(string file) => file.LastIndexOfAny(new[] { '\\', '/' });
    }

    private string NameOf(ExpressionNode argument) => argument switch { VariableNode v => v.Name, ArrayAccessNode a => ResolveArrayName(a), _ => throw new ArgumentException($"'{argument}' is not the name of a variable.") };

    private string? FileAt(string name)
    {
        string file = Path.DirectorySeparatorChar == '/' ? name.Replace('\\', '/') : name;
        return File.Exists(file) ? file : _statementExecutor?.BaseDirectory is { Length: > 0 } folder && File.Exists(Path.Combine(folder, file)) ? Path.Combine(folder, file) : null;
    }

    private double EvaluateTableOrFileFunction(string name, List<ExpressionNode> args)
    {
        void Need(int least, int most) { if (args.Count < least || args.Count > most) throw new ArgumentException($"{name} needs {(least == most ? $"{least}" : $"{least} to {most}")} argument(s), not {args.Count}."); }
        string Table() => ExtractIdentifierOrString(args[0]);
        int? Row(int i) => args.Count > i ? (int)Math.Round(Evaluate(args[i])) : null;
        switch (name)
        {
            case "DATE":
            case "TIME":
                Need(1, 1);
                string text = EvaluateString(args[0]);
                if (!DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.NoCurrentDateDefault, out var moment) && !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out moment))
                    throw new ArgumentException($"'{text}' is not a {name.ToLowerInvariant()}.");
                return name == "DATE" ? moment.Date.ToOADate() : moment.TimeOfDay.TotalHours;
            case "TIMESTAMP": Need(1, 1); return FileAt(EvaluateString(args[0])) is { } dated ? Math.Floor(File.GetLastWriteTime(dated).ToOADate() * 86400) : -1;
            case "FILEEXISTS": Need(1, 1); return FileAt(EvaluateString(args[0])) != null ? 1 : 0;
            case "NFILEROWS": Need(1, 1); return FileAt(EvaluateString(args[0])) is { } counted ? File.ReadLines(counted).Count() : 0;
            case "LOOKUPCOL":
            case "LOOKUPCOL1": Need(3, 3); return LookupTables.FindColumnByValue(Table(), Evaluate(args[1]), Evaluate(args[2]), name == "LOOKUPCOL" ? 0 : 1);
            case "LOOKUPROW1": Need(3, 3); return LookupTables.FindRowByValue(Table(), ExtractColumnRef(args[1]), Evaluate(args[2]), 1);
            case "NARRAYROWS": Need(1, 1); return _statementExecutor?.ArrayExtent().Rows ?? 0;
            case "NARRAYCOLUMNS": Need(1, 1); return _statementExecutor?.ArrayExtent().Columns ?? 0;
            case "NPARAMETRICROWS": Need(1, 1); return LookupTables.GetRowCount(Table());
            case "NPARAMETRICCOLUMNS": Need(1, 1); return LookupTables.GetColCount(Table());
            case "INTERPOLATE3": return Evaluate(new FunctionCallNode("Interpolate", args));
            case "DIFFERENTIATE1":
            case "DIFFERENTIATE2":
            {
                Need(4, 6);
                if (args[3] is not NamedArgNode at) throw new ArgumentException($"{name} needs the value of a column, such as X=2.");
                string first = ExtractIdentifierOrString(args[1]), second = ExtractIdentifierOrString(args[2]), x = NamedColumn(at.Name, first, second);
                return LookupTables.Differentiate(Table(), x == first ? second : first, x, Evaluate(at.Value), Row(4), Row(5), name[^1] - '0');
            }
            case "UNCERTAINTYOF":
            {
                Need(1, 1);
                string of = NameOf(args[0]);
                if (_functionRegistry.Uncertainties is not { } known) return 0;
                return known.FirstOrDefault(u => u.TargetVariable.Equals(of, StringComparison.OrdinalIgnoreCase))?.TotalUncertainty
                    ?? known.SelectMany(u => u.Contributions).FirstOrDefault(c => c.InputVariable.Equals(of, StringComparison.OrdinalIgnoreCase))?.Uncertainty ?? 0;
            }
            case "UNCERT.PARDIF" or "UNCERT.PERCENT":
            {
                Need(2, 2);
                string of = NameOf(args[0]), to = NameOf(args[1]);
                if (_functionRegistry.Uncertainties is not { } known) throw new InvalidOperationException($"{name} has a value only in Uncertainty Propagation (F6). Put the equation between $IF Uncertainty and $ENDIF.");
                if (known.Count == 0) return 0; // the analysis is not finished
                var share = known.FirstOrDefault(u => u.TargetVariable.Equals(of, StringComparison.OrdinalIgnoreCase))?.Contributions.FirstOrDefault(c => c.InputVariable.Equals(to, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"{name}({of}, {to}): the uncertainty analysis has no calculated variable {of} with the uncertain input {to}.");
                return name == "UNCERT.PARDIF" ? share.Sensitivity : share.PercentContribution;
            }
            default:
            {
                // SumLookup('Table', 'Column' [, first row, last row]) and the same for Parametric Tables
                Need(1, 4);
                bool named = args.Count >= 2;
                string op = name.StartsWith("STDDEV", StringComparison.Ordinal) ? "STDDEV" : name[..3];
                return LookupTables.AggregateColumn(named ? Table() : name.EndsWith("LOOKUP", StringComparison.Ordinal) ? "Lookup 1" : "Table 1", ExtractColumnRef(args[named ? 1 : 0]), op, Row(2), Row(3));
            }
        }
    }
}
