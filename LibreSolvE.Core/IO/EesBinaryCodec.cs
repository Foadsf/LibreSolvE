// LibreSolvE.Core/IO/EesBinaryCodec.cs
// Native binary F-Chart EES (.EES / .ees) file reader & writer.
// Binary layout verified against EES v10.561 via binspec 0.5.0 and all 152 official .EES examples:
//   [0..7]     ShortString[7] version tag (e.g., "X10.506" real mode, "C10.485" complex mode)
//   [8..15]    8-byte header metadata / flags
//   [16..19]   uint32 equations byte length (eqLen)
//   [20..20+eqLen-1] Equations text (Windows-1252 plaintext or RTF {\rtf1...})
//   Trailer (starts at 20 + eqLen):
//     +0x00..0x05  6-byte UnitSystem (SI/Eng, Mass/Molar, C-F/K-R, kPa-psia/bar/Pa/MPa, Deg/Rad, J/kJ-Btu)
//     +0x24..0x2D  float80 StopCriteria.ResidTol
//     +0x2E..0x37  float80 StopCriteria.ChangeTol
//     +0x38..0x39  uint16  StopCriteria.MaxIterations
//     +0x6C4..0x6C5 uint16 VariableCount
//     +0x6C6..0x6C9 uint32 VariableRecordSize (338 bytes in EES v9..v10.561)
//     +0x6CA..      VariableCount * 338-byte Delphi VarRec structs:
//                     +0   ShortString[30] DisplayName
//                     +31  float80         SolvedValue (-9999.0 sentinel when unset)
//                     +41  float80         GuessValue
//                     +51  float80         LowerBound (-1e4000 sentinel 0xF3E3... when unbounded)
//                     +61  float80         UpperBound (+1e4000 sentinel 0x73E3... when unbounded)
//                     +77  ShortString[44] Units
//                     +122 ShortString[30] UpperName

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.IO;

public sealed partial class EesVariableInfo
{
    public string Name { get; set; } = string.Empty;
    public double? SolvedValue { get; set; }
    public double GuessValue { get; set; } = 1.0;
    public bool HasNonDefaultGuess { get; set; }
    /// <summary>Sets a guess the user or a solution supplied, so the solver uses it.</summary>
    public void SetGuess(double value) => (GuessValue, HasNonDefaultGuess, GuessFrom) = (value, true, null);
    public double? LowerBound { get; set; }
    public double? UpperBound { get; set; }
    /// <summary>Variables whose values serve as the guess and the limits, where the Variable Info window has a name instead of a number; null for a number.</summary>
    public string? GuessFrom { get; set; }
    public string? LowerFrom { get; set; }
    public string? UpperFrom { get; set; }
    /// <summary>Gives back an action that undoes everything the Variable Info window changes from now on.</summary>
    public Action Remember()
    {
        var was = (GuessValue, HasNonDefaultGuess, GuessFrom, LowerBound, UpperBound, LowerFrom, UpperFrom, Format, KeyOrder, KeyComment, Units);
        return () => (GuessValue, HasNonDefaultGuess, GuessFrom, LowerBound, UpperBound, LowerFrom, UpperFrom, Format, KeyOrder, KeyComment, Units) = was;
    }

    public bool HasLimits => LowerBound.HasValue || UpperBound.HasValue || LowerFrom != null || UpperFrom != null;
    public void ResetGuess() => (GuessValue, HasNonDefaultGuess, GuessFrom) = (1, false, null);
    public void ResetLimits() => (LowerBound, UpperBound, LowerFrom, UpperFrom) = (null, null, null, null);

    /// <summary>The guess and the limits as a Variable Info window shows them.</summary>
    public (string Guess, string Lower, string Upper) Entries(string lowest, string highest)
    {
        static string Text(double v) => v.ToString("G6", CultureInfo.InvariantCulture);
        return (GuessFrom ?? Text(GuessValue), LowerFrom ?? (LowerBound is { } l ? Text(l) : lowest), UpperFrom ?? (UpperBound is { } u ? Text(u) : highest));
    }

    /// <summary>
    /// Takes over what the user typed in a Variable Info window: numbers, names of variables, or an infinite limit. An entry that still
    /// reads as it was shown keeps its full precision.
    /// </summary>
    /// <exception cref="FormatException">An entry is neither a number nor the name of a variable, or the limits exclude the guess.</exception>
    /// <param name="mindsGuess">False when only the limits are new: EES itself saves guesses that lie outside of theirs.</param>
    public void SetEntries(string guess, string lower, string upper, bool mindsGuess = true)
    {
        (string g, string l, string u) = ((guess ?? "").Trim(), (lower ?? "").Trim(), (upper ?? "").Trim());
        var shown = Entries("", "");
        if ((g, Infinite(l) ? "" : l, Infinite(u) ? "" : u) == shown) return;
        var (newGuess, newGuessFrom) = g == shown.Guess ? (GuessValue, GuessFrom) : Entry(g) is var e && e.Name != null ? (GuessValue, e.Name) : (e.Value ?? throw new FormatException("The guess value must be a finite number or the name of a variable."), null);
        var (newLower, newLowerFrom) = l == shown.Lower ? (LowerBound, LowerFrom) : Entry(l);
        var (newUpper, newUpperFrom) = u == shown.Upper ? (UpperBound, UpperFrom) : Entry(u);
        bool below = newLowerFrom == null && newLower != null, above = newUpperFrom == null && newUpper != null;
        if (below && above && newLower > newUpper || mindsGuess && newGuessFrom == null && (below && newGuess < newLower || above && newGuess > newUpper))
            throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"The guess {newGuess:G6} must lie between the limits {(below ? newLower : double.NegativeInfinity):G6} and {(above ? newUpper : double.PositiveInfinity):G6}."));
        if (newGuess != GuessValue || newGuessFrom != GuessFrom) HasNonDefaultGuess = true;
        (GuessValue, GuessFrom, LowerBound, LowerFrom, UpperBound, UpperFrom) = (newGuess, newGuessFrom, newLower, newLowerFrom, newUpper, newUpperFrom);
    }

    private static bool Infinite(string text) => text.TrimStart('+', '-').ToUpperInvariant() is "" or "INF" or "INFINITY";

    private static (double? Value, string? Name) Entry(string text)
    {
        if (Infinite(text)) return (null, null);
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)) return (value, null);
        return VariableSettings.NameIn(text) is { } name ? (null, name) : throw new FormatException($"'{text}' is neither a number nor the name of a variable.");
    }

    public string Units { get; set; } = string.Empty;
    /// <summary>
    /// VarRec+72: the equation block that solved the variable in the saved solution (1, 2, ...), 0 when the variable
    /// was not part of it, or one of the codes below for a value that no equation block computed.
    /// </summary>
    public int SolveBlock { get; set; }
    public const int BlockConstant = 0xFFFF, BlockTable = 0xFFFE, BlockIntegrationVariable = 0xFFFD, BlockMacro = 0xFFFC, BlockImport = 0xFFFB;
    /// <summary>Known before EES solved anything: a constant in the equations or a Diagram-window input.</summary>
    public bool IsFixedInput => SolveBlock == BlockConstant;
    /// <summary>True when VarRec+74 == 4 (EES string variable, e.g. G$, P$, Stroke$).</summary>
    public bool IsStringVariable { get; set; }
    /// <summary>How EES shows the value, as <see cref="Formatting.DisplayFormat"/> has it: the style, 3 for automatically, and the number of figures.</summary>
    internal (byte Style, byte Digits) Format { get; set; } = (3, 3);
    /// <summary>The same as text: F2 for two decimals, E3 for a power of ten, N5 for that many figures, T1 for a time, D1 for a date, H for hidden; empty for the automatic format.</summary>
    /// <exception cref="FormatException">There is no such format.</exception>
    public string Display
    {
        get => Formatting.DisplayFormat.Say(Format);
        set
        {
            string text = value?.Trim() ?? "";
            if (text == Display || Format.Style == Formatting.DisplayFormat.Text) return;
            if (!Formatting.DisplayFormat.TryRead(text, out var format))
                throw new FormatException($"'{text}' is no display format. Write F2 for two decimals, N5 for five figures, E3 for a power of ten, G4 for a power of a thousand, T1 or T2 for a time, D1 to D9 for a date, H to hide the variable, or nothing for the automatic format.");
            Format = format;
        }
    }
    /// <summary>The place among the key variables, from 1; 0 for a variable that is not one of them.</summary>
    public int KeyOrder { get; set; }
    /// <summary>What the Solution window says beside a key variable.</summary>
    public string KeyComment { get; set; } = string.Empty;
    /// <summary>Position in the file's Variable Info table; embedded tables refer to variables by it. -1 for new variables.</summary>
    internal int RecordIndex { get; set; } = -1;
}

/// <summary>A Parametric Table stored in a native .EES file. EES marks every cell as typed (an input) or computed.</summary>
public sealed partial class EesParametricTable
{
    /// <summary>Which Parametric table of the .EES file it is, from 0; -1 for a new one.</summary>
    internal int FileIndex { get; init; } = -1;
    public string Name { get; init; } = string.Empty;
    public List<string> Columns { get; } = new();
    /// <summary>Row-major cell values; NaN when empty or not numeric.</summary>
    public List<double[]> Rows { get; } = new();
    public List<bool[]> IsInput { get; } = new();
    /// <summary>Text of string-variable cells, null elsewhere.</summary>
    public List<string?[]> Text { get; } = new();
    public TableLook Look { get; } = new();

    public IEnumerable<string> InputColumns => Columns.Where((_, c) => IsInput.Any(r => r[c]));
    public IEnumerable<string> ComputedColumns => Columns.Where((_, c) => IsInput.Any(r => !r[c]));
}

public enum EesContainerKind
{
    /// <summary>Plain-text .lse / .ees / .txt</summary>
    PlainText,
    /// <summary>Native binary .EES</summary>
    BinaryEes,
    /// <summary>.EEZ: a zip archive holding one binary .EES</summary>
    CompressedEez
}

public sealed partial class EesDocument
{
    public string VersionTag { get; set; } = "X10.561";
    public bool IsBinarySource { get; set; }
    public EesContainerKind Container { get; set; } = EesContainerKind.PlainText;
    /// <summary>Name of the .EES entry inside a .EEZ archive.</summary>
    public string? EezEntryName { get; set; }
    /// <summary>Hidden tags EES appends to the equations ({$ID$...}{$PX$...}); kept for saving, never shown to the user.</summary>
    public string TrailingMetaComments { get; set; } = string.Empty;
    /// <summary>The file as read. Saving patches this instead of rebuilding it, so nothing LibreSolvE does not model is lost.</summary>
    internal byte[]? OriginalBytes { get; set; }
    public bool WasRtfEncoded { get; set; }
    public bool ComplexMode { get; set; }
    public string EquationsText { get; set; } = string.Empty;
    public UnitSystemConfig UnitSystem { get; set; } = new();
    public double ResidualTolerance { get; set; } = 1e-6;
    public double ChangeTolerance { get; set; } = 1e-9;
    public int MaxIterations { get; set; } = 100;
    public List<EesVariableInfo> Variables { get; } = new();
    public Analysis.LookupTableStore EmbeddedLookupTables { get; } = new();
    public List<EesParametricTable> ParametricTables { get; } = new();
    /// <summary>Where the Parametric and Lookup tables end in <see cref="RawPostVarTrailer"/>.</summary>
    public int EndOfTables { get; set; }

    private Diagrams.Diagram? _diagram;
    private bool _diagramRead;
    /// <summary>The Diagram window; null when there is nothing on it.</summary>
    public Diagrams.Diagram? Diagram
    {
        get
        {
            if (!_diagramRead) (_diagramRead, _diagram) = (true, Diagrams.Diagram.Of(this));
            return _diagram;
        }
    }

    /// <summary>The Diagram window, a new one when there was none.</summary>
    public Diagrams.Diagram StartDiagram()
    {
        if (Diagram == null) _diagram = Diagrams.Diagram.Of(this, evenEmpty: true);
        return _diagram!;
    }

    private List<EesPlot>? _plots;
    /// <summary>The plot windows saved in the file, read when they are first asked for.</summary>
    public IReadOnlyList<EesPlot> Plots => _plots ??= Sections != null ? Sections.Plots.ConvertAll(EesPlotReader.Decode) : RawPostVarTrailer == null ? new List<EesPlot>() : EesPlotReader.Read(RawPostVarTrailer, EndOfTables);
    /// <summary>The plot windows to save instead of those in the file.</summary>
    internal IReadOnlyList<EesPlotState>? PlotStates { get; private set; }

    /// <summary>Everything after the variables; null for files older than EES 9.37 and for models that are not from an .EES file.</summary>
    internal EesSections? Sections { get; set; }

    /// <summary>The file is from before EES 9.37. It is changed in place as long as its tables and plots stay as they are; with other tables it becomes a file of today's layout.</summary>
    public bool IsOldLayout { get; internal set; }
    /// <summary>What the last saving could not keep, for the user; null when everything was kept.</summary>
    public string? SavingNote { get; private set; }
    internal void NoteOnSaving(string? note) => SavingNote = note;

    internal Session.DataTable? SolvedArrays { get; private set; }
    internal Session.DataTable? SolvedIntegral { get; private set; }

    /// <summary>The plots as they are now, for saving.</summary>
    public void SetPlots(IEnumerable<EesPlotState> plots) => PlotStates = plots.ToList();

    /// <summary>Takes over the tables and plots of another document.</summary>
    internal void CopyContents(EesDocument from, bool withSolution = true)
    {
        ParametricTables.AddRange(from.ParametricTables);
        SetLookupTables(from.EmbeddedLookupTables);
        PlotStates = from.PlotStates;
        if (withSolution) (SolvedArrays, SolvedIntegral) = (from.SolvedArrays, from.SolvedIntegral);
    }

    /// <summary>The Lookup tables as they are now, for saving and copying.</summary>
    public void SetLookupTables(Analysis.LookupTableStore tables)
    {
        if (ReferenceEquals(tables, EmbeddedLookupTables)) return;
        foreach (var gone in EmbeddedLookupTables.GetAllTables().ToList()) EmbeddedLookupTables.RemoveTable(gone.Name);
        foreach (var table in tables.GetAllTables()) EmbeddedLookupTables.AddTable(table);
    }

    /// <summary>
    /// Lossless preservation of original binary trailer sections (pre-variable metadata,
    /// Lookup tables, Parametric tables, Diagram Window, Plot windows) so opening, modifying,
    /// and re-saving a native .EES file never discards embedded EES sections.
    /// </summary>
    public byte[]? RawHeaderMeta { get; set; }
    public byte[]? RawPreVarTrailer { get; set; }
    public byte[]? RawPostVarTrailer { get; set; }

    /// <summary>Records of the file whose variables were purged.</summary>
    internal HashSet<int> PurgedRecords { get; } = new();

    /// <summary>The variables that nothing in the model refers to.</summary>
    /// <param name="solved">A solution of the equations: loops and ranges name variables that the text does not.</param>
    public IReadOnlyList<EesVariableInfo> UnusedVariables(LseExecutionResult solved)
    {
        var used = new HashSet<string>(solved.VariableNames.Concat(solved.Store?.GetAllStringVariables().Select(t => t.Key) ?? Array.Empty<string>()), StringComparer.OrdinalIgnoreCase);
        // What directives, functions and procedures name counts as well, but not what stands in comments.
        used.UnionWith(Regex.Matches(Regex.Replace(EquationsText, @"\{[^{}$][^{}]*\}|""[^""\r\n]*""", " "), @"[A-Za-z][\w#\\`|]*\$?(\[[\d, ]+\])?").Select(m => m.Value.Replace(" ", "")));
        used.UnionWith(ParametricTables.SelectMany(t => t.Columns));
        used.UnionWith(Diagram?.Variables ?? Array.Empty<string>());
        // Plots name the variables on their axes, with units behind them.
        foreach (var series in Plots.SelectMany(p => p.ToPlotData().Series).Concat((PlotStates ?? Array.Empty<EesPlotState>()).SelectMany(p => p.Data.Series))) used.UnionWith(new[] { series.XName ?? "", series.Name ?? "" });
        var known = Variables.DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
        var open = new Queue<string>(used);
        while (open.TryDequeue(out string? name))
            if (known.TryGetValue(name, out var v))
                foreach (string? source in new[] { v.GuessFrom, v.LowerFrom, v.UpperFrom }) if (source != null && used.Add(source)) open.Enqueue(source);
        return Variables.Where(v => !used.Contains(v.Name)).ToList();
    }

    /// <summary>
    /// Forgets variables, as Purge Unused Variables does. In an .EES file only records at the end can be taken out, because others are referred
    /// to by number; the rest lose their settings and give their place to new variables.
    /// </summary>
    public void Purge(IEnumerable<EesVariableInfo> variables)
    {
        foreach (var v in variables.ToList())
        {
            Variables.Remove(v);
            if (v.RecordIndex >= 0) PurgedRecords.Add(v.RecordIndex);
        }
    }

    /// <summary>A copy with its own equations and Variable Info. The tables are shared: runs and macros fill them in.</summary>
    public EesDocument CloneForEditing()
    {
        var copy = OriginalBytes != null ? EesBinaryCodec.ReadBinary(OriginalBytes) : new EesDocument { UnitSystem = UnitSystem.Copy() };
        copy.ParametricTables.Clear();
        copy.ParametricTables.AddRange(ParametricTables);
        copy.SetLookupTables(EmbeddedLookupTables);
        (copy.PlotStates, copy.SolvedArrays, copy.SolvedIntegral) = (PlotStates, SolvedArrays, SolvedIntegral);
        (copy._diagram, copy._diagramRead) = (Diagram, true);
        copy.Container = Container;
        copy.EezEntryName = EezEntryName;
        copy.EquationsText = EquationsText;
        copy.PurgedRecords.UnionWith(PurgedRecords);
        copy.Variables.RemoveAll(v => PurgedRecords.Contains(v.RecordIndex));
        for (int i = 0; i < Variables.Count; i++)
        {
            if (i == copy.Variables.Count) copy.Variables.Add(new EesVariableInfo { Name = Variables[i].Name });
            var (from, to) = (Variables[i], copy.Variables[i]);
            (to.GuessValue, to.HasNonDefaultGuess, to.LowerBound, to.UpperBound, to.Units) = (from.GuessValue, from.HasNonDefaultGuess, from.LowerBound, from.UpperBound, from.Units);
            (to.GuessFrom, to.LowerFrom, to.UpperFrom) = (from.GuessFrom, from.LowerFrom, from.UpperFrom);
            (to.Format, to.KeyOrder, to.KeyComment) = (from.Format, from.KeyOrder, from.KeyComment);
        }
        return copy;
    }

    /// <summary>Stores a solution in the Variable Info table, adding variables the file did not have yet.</summary>
    /// <param name="integral">The Integral table of the solution.</param>
    public void SetSolution(VariableStore store, IReadOnlyDictionary<string, List<double>>? integral = null)
    {
        var byName = Variables.GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var name in store.GetAllVariableNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (!byName.TryGetValue(name, out var v))
                Variables.Add(v = new EesVariableInfo { Name = name, GuessValue = store.GetGuessValue(name) });
            v.SolvedValue = store.GetVariable(name);
            // A new variable: without the number of a block its value would not count as solved.
            if (v.SolveBlock == 0) v.SolveBlock = store.IsSolvedSet(name) ? 1 : EesVariableInfo.BlockConstant;
            if (string.IsNullOrWhiteSpace(v.Units)) v.Units = store.GetUnit(name);
        }
        SolvedArrays = Session.DataTable.OfArrays(store);
        if (integral is { Count: > 0 }) SolvedIntegral = Session.DataTable.OfIntegral(integral, store.GetUnit);
    }

    /// <summary>
    /// Converts this document into canonical LibreSolvE (.lse) source text,
    /// preserving EES binary metadata (unit system, guesses, bounds, solver tolerances, variable units)
    /// inside standard EES directives / comment-channel superset directives.
    /// </summary>
    public string ToLseSource(bool includeMetadataDirectives = true)
    {
        var sb = new StringBuilder();
        string eq = EquationsText ?? string.Empty;

        if (includeMetadataDirectives)
        {
            if (ComplexMode && !Regex.IsMatch(eq, @"(?mi)^\s*\$Complex\b"))
                sb.AppendLine("$Complex On");

            if (IsBinarySource && !Regex.IsMatch(eq, @"(?mi)^\s*\$UnitSystem\b"))
                sb.AppendLine($"$UnitSystem {UnitSystem}");

            // Emit non-default guesses and finite bounds inside EES comment-channel directives
            var guesses = Variables
                .Where(v => !string.IsNullOrWhiteSpace(v.Name) && v.HasNonDefaultGuess && double.IsFinite(v.GuessValue))
                .Select(v => $"{v.Name} = {v.GuessValue.ToString("G12", CultureInfo.InvariantCulture)}")
                .Concat(Variables.Where(v => v.GuessFrom != null).Select(v => $"{v.Name} = {v.GuessFrom}"))
                .ToList();
            if (guesses.Count > 0)
                sb.AppendLine($"{{$GUESS {string.Join(", ", guesses)}}}");

            var bounds = Variables
                .Where(v => !string.IsNullOrWhiteSpace(v.Name) && (v.LowerBound.HasValue || v.UpperBound.HasValue))
                .Select(v =>
                {
                    string lo = v.LowerBound.HasValue ? v.LowerBound.Value.ToString("G12", CultureInfo.InvariantCulture) : "-1e300";
                    string hi = v.UpperBound.HasValue ? v.UpperBound.Value.ToString("G12", CultureInfo.InvariantCulture) : "1e300";
                    return $"{v.Name} = [{lo}, {hi}]";
                })
                .Concat(Variables.Where(v => v.LowerFrom != null || v.UpperFrom != null).Select(v => $"{v.Name} = [{v.LowerFrom}, {v.UpperFrom}]"))
                .ToList();
            if (bounds.Count > 0)
                sb.AppendLine($"{{$BOUNDS {string.Join(", ", bounds)}}}");

            // Emit variable units from Variable Info table if not already declared via $VarInfo
            var told = eq.Contains("$VarInfo", StringComparison.OrdinalIgnoreCase) ? eq.Split('\n').Select(VariableDirective.Parse).OfType<VariableDirective>().ToList() : new();
            foreach (var v in Variables)
            {
                if (!string.IsNullOrWhiteSpace(v.Name) && !string.IsNullOrWhiteSpace(v.Units) && v.Units != "-")
                {
                    string safeUnit = NormalizeEesUnitText(v.Units);
                    if (!string.IsNullOrWhiteSpace(safeUnit) &&
                        VariableDirective.For(v.Name, told)?.Units == null)
                    {
                        sb.AppendLine($"$VarInfo {v.Name} units='{safeUnit}'");
                    }
                }
            }
        }

        sb.Append(eq);
        return sb.ToString();
    }

    public void ApplyToOptions(LseRunOptions options)
    {
        if (ResidualTolerance > 0 && ResidualTolerance < 1.0)
            options.SolverSettings.Tolerance = Math.Min(options.SolverSettings.Tolerance, ResidualTolerance);
        if (ChangeTolerance > 0 && ChangeTolerance < 1.0)
            options.SolverSettings.ChangeTolerance = ChangeTolerance;
        if (MaxIterations >= 10)
            options.SolverSettings.MaxIterations = Math.Max(options.SolverSettings.MaxIterations, MaxIterations);

        ApplyVariableInfo(options.SolverSettings);
    }

    /// <summary>Gives the solver the guesses and the limits of the variables.</summary>
    public void ApplyVariableInfo(SolverSettings settings)
    {
        foreach (var v in Variables)
        {
            if (string.IsNullOrWhiteSpace(v.Name)) continue;
            if (v.HasNonDefaultGuess && double.IsFinite(v.GuessValue)) settings.SetGuessValue(v.Name, v.GuessValue);
            if (v.LowerBound.HasValue || v.UpperBound.HasValue) settings.SetBounds(v.Name, v.LowerBound, v.UpperBound);
            settings.SetSources(v.Name, v.GuessFrom, v.LowerFrom, v.UpperFrom);
        }
    }

    internal static string NormalizeEesUnitText(string raw)
    {
        // EES sometimes stores CP1252 middle-dot (0xB7) or minus/exponent glyphs in unit strings
        return raw.Trim()
            .Replace("\u00B7", "-")
            .Replace("\u00C0", "-") // CP1252 superscript minus in legacy EES fonts
            .Replace("_m", "m")
            .Replace("'", "");
    }
}

public static partial class EesBinaryCodec
{
    [GeneratedRegex(@"(?:\{\$(?:NC|WD|ID|PX|ST|FO|DI|TB)\$[^}]*\}\s*)+$")]
    private static partial Regex TrailingEesMetaRegexPattern();
    private static readonly Regex TrailingEesMetaRegex = TrailingEesMetaRegexPattern();

    private const int HeaderSize = 20;
    /// <summary>Where things are behind the equations. Before EES 9.37 no sizes were written, and a variable had fewer fields.</summary>
    private sealed record Layout(int Stop, int Count, int Records, int RecordSize)
    {
        public static readonly Layout Current = new(0x24, 0x6C4, 0x6CA, 338), Old = new(0x20, 0x6BC, 0x6BE, 122);
        public bool IsOld => RecordSize == Old.RecordSize;

        public static Layout Of(ReadOnlySpan<byte> tail) =>
            tail.Length > Old.Records && BitConverter.ToInt32(tail[0x20..]) != 0x1C && tail.Slice(0x46, NoLowerLimit.Length).SequenceEqual(NoLowerLimit) ? Old : Current;
    }

    private const int TrailerVarCountOffset = 0x6C4;
    private const int TrailerRecSizeOffset = 0x6C6;
    private const int TrailerVarRecordsOffset = 0x6CA;
    private const int EesVarRecordSize = 338;

    // Exact Windows-1252 bytes 0x80..0x9F mapping (zero external encoding package required)
    private static readonly char[] Cp1252High =
    {
        '\u20AC', '\u0081', '\u201A', '\u0192', '\u201E', '\u2026', '\u2020', '\u2021',
        '\u02C6', '\u2030', '\u0160', '\u2039', '\u0152', '\u008D', '\u017D', '\u008F',
        '\u0090', '\u2018', '\u2019', '\u201C', '\u201D', '\u2022', '\u2013', '\u2014',
        '\u02DC', '\u2122', '\u0161', '\u203A', '\u0153', '\u009D', '\u017E', '\u0178'
    };

    /// <summary>
    /// Fast, deterministic detection of binary F-Chart .EES files vs plaintext .lse/.ees/.txt files.
    /// </summary>
    public static bool IsBinaryEes(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize) return false;
        byte vlen = data[0];
        if (vlen < 4 || vlen > 7) return false;

        byte prefix = data[1];
        bool validPrefix = prefix == (byte)'X' || prefix == (byte)'C' || (prefix >= (byte)'0' && prefix <= (byte)'9');
        if (!validPrefix) return false;

        bool sawDot = false;
        for (int i = 2; i <= vlen; i++)
        {
            byte c = data[i];
            if (c == (byte)'.') sawDot = true;
            else if (c < (byte)'0' || c > (byte)'9') return false;
        }
        if (!sawDot) return false;

        uint eqLen = BitConverter.ToUInt32(data.Slice(16, 4));
        return eqLen <= (uint)(data.Length - HeaderSize);
    }

    public static bool IsBinaryEesFile(string path)
    {
        if (!File.Exists(path)) return false;
        var fi = new FileInfo(path);
        if (fi.Length < HeaderSize) return false;
        byte[] head = new byte[HeaderSize];
        using (var fs = File.OpenRead(path))
        {
            if (fs.Read(head, 0, HeaderSize) < HeaderSize) return false;
        }
        if (head[0] < 4 || head[0] > 7) return false;
        uint eqLen = BitConverter.ToUInt32(head, 16);
        if (HeaderSize + (long)eqLen > fi.Length) return false;
        // Validate version string characters
        byte prefix = head[1];
        if (prefix != (byte)'X' && prefix != (byte)'C' && (prefix < (byte)'0' || prefix > (byte)'9')) return false;
        bool sawDot = false;
        for (int i = 2; i <= head[0]; i++)
        {
            if (head[i] == (byte)'.') sawDot = true;
            else if (head[i] < (byte)'0' || head[i] > (byte)'9') return false;
        }
        return sawDot;
    }

    /// <summary>
    /// Loads a binary .EES, a compressed .EEZ, a plain-text .lse/.ees/.txt, or an EngineeringSuite .ris file.
    /// </summary>
    public static EesDocument ReadFile(string path) => ReadBytes(File.ReadAllBytes(path), path);

    public static EesDocument ReadBytes(byte[] bytes, string? path = null)
    {
        if (IsZip(bytes))
        {
            using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
            var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".ees", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("The .EEZ archive contains no .EES file.");
            using var inner = new MemoryStream();
            using (var es = entry.Open()) es.CopyTo(inner);
            var zipped = ReadBytes(inner.ToArray(), entry.FullName);
            zipped.Container = EesContainerKind.CompressedEez;
            zipped.EezEntryName = entry.FullName;
            return zipped;
        }
        if (IsBinaryEes(bytes))
            return ReadBinary(bytes);

        string text = DecodeTextFile(bytes);
        if (path != null && path.EndsWith(".ris", StringComparison.OrdinalIgnoreCase))
            text = Analysis.RisConverter.ConvertToEes(text);
        return new EesDocument { IsBinarySource = false, EquationsText = text };
    }

    /// <summary>
    /// Saves to .EEZ, binary .EES or text. A document that came from a binary file stays binary
    /// unless the target has a text extension.
    /// </summary>
    public static void WriteFile(EesDocument doc, string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".eez")
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            using (var es = zip.CreateEntry(doc.EezEntryName ?? Path.ChangeExtension(Path.GetFileName(path), ".EES"), CompressionLevel.Optimal).Open())
                es.Write(WriteBinary(doc));
            File.WriteAllBytes(path, ms.ToArray());
        }
        else if (ext == ".ees")
            File.WriteAllBytes(path, WriteBinary(doc));
        else
            File.WriteAllText(path, doc.IsBinarySource ? doc.ToLseSource() : doc.EquationsText, new UTF8Encoding(false));
    }

    private static bool IsZip(ReadOnlySpan<byte> b) => b.Length > 4 && b[0] == 'P' && b[1] == 'K' && b[2] == 3 && b[3] == 4;

    /// <summary>The content of a text file in whichever encoding it has.</summary>
    internal static string DecodeTextFile(byte[] raw)
    {
        if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE) return Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
        int bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF ? 3 : 0;
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(raw, bom, raw.Length - bom); }
        catch (DecoderFallbackException) { return DecodeCp1252(raw, 0, raw.Length); } // text saved by EES on Windows
    }

    /// <summary>
    /// Parses a binary F-Chart .EES file (v8..v10.561+) into an EesDocument.
    /// </summary>
    public static EesDocument ReadBinary(byte[] data)
    {
        if (!IsBinaryEes(data))
            throw new InvalidDataException("Data does not start with a valid F-Chart EES binary header.");

        var doc = new EesDocument { IsBinarySource = true, Container = EesContainerKind.BinaryEes, OriginalBytes = data };
        int vlen = data[0];
        doc.VersionTag = Encoding.ASCII.GetString(data, 1, vlen);
        doc.ComplexMode = doc.VersionTag.StartsWith("C", StringComparison.OrdinalIgnoreCase);
        doc.RawHeaderMeta = new byte[8];
        Buffer.BlockCopy(data, 8, doc.RawHeaderMeta, 0, 8);

        int eqLen = (int)BitConverter.ToUInt32(data, 16);
        string rawEq = DecodeCp1252(data, HeaderSize, eqLen);

        if (rawEq.TrimStart().StartsWith(@"{\rtf", StringComparison.OrdinalIgnoreCase))
        {
            doc.WasRtfEncoded = true;
            doc.EquationsText = StripRtfToEesText(rawEq);
        }
        else
        {
            doc.EquationsText = NormalizeLineEndings(rawEq);
        }

        var meta = TrailingEesMetaRegex.Match(doc.EquationsText.TrimEnd());
        if (meta.Success)
        {
            doc.TrailingMetaComments = meta.Value;
            doc.EquationsText = doc.EquationsText[..meta.Index];
        }

        int trOff = HeaderSize + eqLen;
        int trLen = data.Length - trOff;

        // 1. Unit System (6 bytes at trailer +0x00..+0x05)
        if (trLen >= 6)
        {
            doc.UnitSystem = DecodeUnitSystem(data, trOff);
        }

        Layout layout = Layout.Of(data.AsSpan(Math.Min(trOff, data.Length)));

        // 2. Stop Criteria (x87 float80 at +0x24 and +0x2E, uint16 MaxIter at +0x38)
        if (trLen >= 0x3A)
        {
            double rtol = ReadFloat80(data, trOff + layout.Stop);
            double ctol = ReadFloat80(data, trOff + layout.Stop + 10);
            ushort maxIt = BitConverter.ToUInt16(data, trOff + layout.Stop + 20);
            if (double.IsFinite(rtol) && rtol > 1e-16 && rtol < 1.0) doc.ResidualTolerance = rtol;
            if (double.IsFinite(ctol) && ctol > 1e-16 && ctol < 1.0) doc.ChangeTolerance = ctol;
            if (maxIt >= 10) doc.MaxIterations = maxIt;
        }

        // 3. Variable Info Table (v9..v10.561: count @ +0x6C4, recSize == 338 @ +0x6C6, records @ +0x6CA)
        if (trLen >= layout.Records)
        {
            ushort varCount = BitConverter.ToUInt16(data, trOff + layout.Count);
            uint recSize = layout.IsOld ? (uint)layout.RecordSize : BitConverter.ToUInt32(data, trOff + TrailerRecSizeOffset);

            if (recSize == layout.RecordSize &&
                (long)layout.Records + (long)varCount * recSize <= trLen)
            {
                // Preserve pre-variable trailer bytes (0x3A..0x6C4) and post-variable trailer bytes (Lookup/Parametric/Diagram/Plots)
                if (!layout.IsOld)
                {
                    int preLen = TrailerVarCountOffset - 0x3A;
                    doc.RawPreVarTrailer = new byte[preLen];
                    Buffer.BlockCopy(data, trOff + 0x3A, doc.RawPreVarTrailer, 0, preLen);
                }
                for (int i = 0; i < varCount; i++)
                {
                    int rBase = trOff + layout.Records + i * layout.RecordSize;
                    string name = ReadShortString(data, rBase, 30);
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    double solved = ReadFloat80(data, rBase + 31);
                    double guess = ReadFloat80(data, rBase + 41);
                    double lower = ReadFloat80(data, rBase + 51);
                    double upper = ReadFloat80(data, rBase + 61);
                    string units = ReadShortString(data, rBase + 77, 44);

                    double? parsedLo = (double.IsFinite(lower) && Math.Abs(lower) < 1e200 && Math.Abs(lower - (-9999.0)) > 1e-9) ? lower : null;
                    double? parsedHi = (double.IsFinite(upper) && Math.Abs(upper) < 1e200 && Math.Abs(upper - (-9999.0)) > 1e-9) ? upper : null;
                    if (parsedLo.HasValue && parsedHi.HasValue && parsedHi.Value < parsedLo.Value)
                        parsedHi = null;

                    ushort blockIdx = BitConverter.ToUInt16(data, rBase + 72);
                    byte varType = data[rBase + 74];

                    var vInfo = new EesVariableInfo
                    {
                        Name = name,
                        RecordIndex = i,
                        SolvedValue = (double.IsFinite(solved) && Math.Abs(solved - (-9999.0)) > 1e-9) ? solved : null,
                        GuessValue = (double.IsFinite(guess) && Math.Abs(guess - (-9999.0)) > 1e-9) ? guess : 1.0,
                        HasNonDefaultGuess = double.IsFinite(guess) && Math.Abs(guess - 1.0) > 1e-12 && Math.Abs(guess - (-9999.0)) > 1e-9,
                        LowerBound = parsedLo,
                        UpperBound = parsedHi,
                        Units = units,
                        SolveBlock = blockIdx,
                        Format = (varType, data[rBase + 75]),
                        IsStringVariable = varType == 4 || name.EndsWith("$", StringComparison.Ordinal)
                    };
                    doc.Variables.Add(vInfo);
                }
                if (!layout.IsOld)
                {
                    var names = doc.Variables.ToDictionary(v => v.RecordIndex, v => v.Name);
                    foreach (var v in doc.Variables)
                    {
                        string? Source(int offset) => BitConverter.ToUInt16(data, trOff + layout.Records + v.RecordIndex * layout.RecordSize + offset) is > 0 and var number ? names.GetValueOrDefault(number - 1) : null;
                        (v.GuessFrom, v.LowerFrom, v.UpperFrom) = (Source(108), Source(110), Source(112));
                        // Records of what EES made itself, such as (ITERATION$, have leftovers in this place.
                        if (v.Name[0] != '(') v.KeyOrder = Math.Max(0, (int)BitConverter.ToInt16(data, trOff + layout.Records + v.RecordIndex * layout.RecordSize + 114));
                    }
                }

                // Now decode post-variable trailer AFTER doc.Variables is populated so Parametric Tables can resolve 1-based variable indices!
                int postStart = trOff + layout.Records + varCount * layout.RecordSize;
                if (postStart < data.Length)
                {
                    int postLen = data.Length - postStart;
                    doc.RawPostVarTrailer = new byte[postLen];
                    Buffer.BlockCopy(data, postStart, doc.RawPostVarTrailer, 0, postLen);
                    bool HoldsText(int n) => n >= 1 && n <= varCount && ReadShortString(data, trOff + layout.Records + (n - 1) * layout.RecordSize, 30).EndsWith('$');
                    doc.Sections = layout.IsOld ? EesSections.ReadOld(doc.RawPostVarTrailer, HoldsText) : EesSections.Read(doc.RawPostVarTrailer, HoldsText);
                    doc.IsOldLayout = layout.IsOld;
                    if (!layout.IsOld && EesKeyComments.Read(doc.RawPostVarTrailer, varCount) is { Length: > 0 } comments)
                        foreach (var v in doc.Variables) v.KeyComment = comments[v.RecordIndex];
                    if (doc.Sections != null) EesTableContent.Read(doc.Sections, doc);
                    else doc.EndOfTables = TryExtractEmbeddedTables(doc.RawPostVarTrailer, doc.Variables, doc.ParametricTables, doc.EmbeddedLookupTables);
                }
            }
        }

        return doc;
    }

    /// <summary>
    /// Writes a standards-compatible F-Chart EES v10.561 binary .EES file containing
    /// header, CP1252 equations, unit system, stop criteria, and 338-byte variable info records.
    /// </summary>
    public static byte[] WriteBinary(EesDocument doc)
        => doc.OriginalBytes != null ? PatchOriginal(doc, doc.OriginalBytes) : BuildNew(doc);

    /// <summary>
    /// Writes an edited document by patching the file it was read from. Only fields that changed are touched:
    /// an unedited document is reproduced byte for byte, and tables, plots and the Diagram window survive an edit.
    /// </summary>
    private static byte[] PatchOriginal(EesDocument doc, byte[] original)
    {
        var before = ReadBinary(original);
        Layout layout = Layout.Of(original.AsSpan(HeaderSize + (int)BitConverter.ToUInt32(original, 16)));
        doc.NoteOnSaving(null);
        if (layout.IsOld && ContentsDiffer(doc, before))
        {
            doc.NoteOnSaving(before.Sections is { LacksDiagram: false } ? null : "This file was from before EES 9.37 and is now in the layout of today, without its Diagram window.");
            var anew = new EesDocument { EquationsText = NormalizeLineEndings(doc.EquationsText ?? "") + doc.TrailingMetaComments, UnitSystem = doc.UnitSystem, ResidualTolerance = doc.ResidualTolerance, ChangeTolerance = doc.ChangeTolerance, MaxIterations = doc.MaxIterations };
            anew.Variables.AddRange(before.Variables.Select(o => doc.PurgedRecords.Contains(o.RecordIndex) ? new EesVariableInfo { Name = o.Name } : doc.Variables.First(v => v.RecordIndex == o.RecordIndex)));
            anew.Variables.AddRange(doc.Variables.Where(v => v.RecordIndex < 0));
            anew.CopyContents(doc);
            anew.Sections = before.Sections;
            return BuildNew(anew, before);
        }
        int oldEqLen = (int)BitConverter.ToUInt32(original, 16);
        byte[] payload;
        if (doc.EquationsText == before.EquationsText && doc.TrailingMetaComments == before.TrailingMetaComments)
            payload = original[HeaderSize..(HeaderSize + oldEqLen)];
        else
        {
            string text = NormalizeLineEndings(doc.EquationsText ?? string.Empty) + doc.TrailingMetaComments;
            payload = EncodeCp1252(doc.WasRtfEncoded ? TextToRtf(text) : text.Replace("\n", "\r\n"));
            if (oldEqLen > 0 && original[HeaderSize + oldEqLen - 1] == 0) payload = payload.Append((byte)0).ToArray();
        }

        byte[] tail = original[(HeaderSize + oldEqLen)..];
        if (tail.Length >= 6 && doc.UnitSystem.ToString() != before.UnitSystem.ToString())
            EncodeUnitSystem(doc.UnitSystem, tail, 0);
        if (tail.Length >= 0x3A)
        {
            if (doc.ResidualTolerance != before.ResidualTolerance) WriteFloat80(doc.ResidualTolerance, tail, layout.Stop);
            if (doc.ChangeTolerance != before.ChangeTolerance) WriteFloat80(doc.ChangeTolerance, tail, layout.Stop + 10);
            if (doc.MaxIterations != before.MaxIterations)
                BitConverter.GetBytes((ushort)Math.Clamp(doc.MaxIterations, 10, 65000)).CopyTo(tail, layout.Stop + 20);
        }

        foreach (string name in TableVariables(doc)) doc.Variables.Add(new EesVariableInfo { Name = name });

        // Variable records keep their positions (tables refer to them by index); new ones go at the end.
        var added = new List<EesVariableInfo>();
        var oldByIndex = before.Variables.ToDictionary(v => v.RecordIndex);
        var free = doc.PurgedRecords.Order().ToList();
        void WriteWhole(EesVariableInfo v, int index)
        {
            var record = new byte[EesVarRecordSize];
            WriteVariableRecord(v, record, 0);
            record.AsSpan(0, layout.RecordSize).CopyTo(tail.AsSpan(layout.Records + index * layout.RecordSize));
        }
        foreach (var v in doc.Variables)
        {
            if (v.RecordIndex < 0)
            {
                // A new variable can have the place of one that was purged, and must have it when that one had its name.
                if (free.Count == 0) { added.Add(v); continue; }
                int place = Math.Max(0, free.FindIndex(i => oldByIndex[i].Name.Equals(v.Name, StringComparison.OrdinalIgnoreCase)));
                WriteWhole(v, free[place]);
                free.RemoveAt(place);
                continue;
            }
            var o = oldByIndex[v.RecordIndex];
            int r = layout.Records + v.RecordIndex * layout.RecordSize;
            if (v.Name != o.Name) { WriteShortString(v.Name, tail, r, 30); if (!layout.IsOld) WriteShortString(v.Name.ToUpperInvariant(), tail, r + 122, 30); }
            if (v.SolvedValue != o.SolvedValue) WriteSolvedValue(v.SolvedValue, tail, r, twice: !layout.IsOld);
            if (v.SolveBlock != o.SolveBlock) BitConverter.GetBytes((ushort)v.SolveBlock).CopyTo(tail, r + 72);
            if (v.GuessValue != o.GuessValue) WriteFloat80(v.GuessValue, tail, r + 41);
            if (v.LowerBound != o.LowerBound) WriteLowerBound(v.LowerBound, tail, r + 51);
            if (v.UpperBound != o.UpperBound) WriteUpperBound(v.UpperBound, tail, r + 61);
            if (v.Format != o.Format) (tail[r + 74], tail[r + 75]) = v.Format;
            if (v.Units != o.Units) WriteShortString(v.Units, tail, r + 77, 44);
            if (v.KeyOrder != o.KeyOrder && !layout.IsOld) BitConverter.GetBytes((short)v.KeyOrder).CopyTo(tail, r + 114);
        }
        int variablesBefore = tail.Length >= layout.Records ? BitConverter.ToUInt16(tail, layout.Count) : 0;
        if (free.Count > 0)
        {
            // Records after the last one in use can go. The others have to stay, because tables, plots and the Diagram refer to records by number.
            int count = BitConverter.ToUInt16(tail, layout.Count), kept = count;
            while (kept > 0 && free.Contains(kept - 1)) kept--;
            foreach (int index in free.Where(i => i < kept)) WriteWhole(new EesVariableInfo { Name = oldByIndex[index].Name }, index);
            BitConverter.GetBytes((ushort)kept).CopyTo(tail, layout.Count);
            tail = tail[..(layout.Records + kept * layout.RecordSize)].Concat(tail[(layout.Records + count * layout.RecordSize)..]).ToArray();
        }
        if (added.Count > 0 && tail.Length >= layout.Records &&
            (layout.IsOld || BitConverter.ToUInt32(tail, TrailerRecSizeOffset) == EesVarRecordSize))
        {
            int count = BitConverter.ToUInt16(tail, layout.Count);
            int insertAt = layout.Records + count * layout.RecordSize;
            byte[] records = new byte[added.Count * layout.RecordSize];
            for (int i = 0; i < added.Count; i++)
            {
                var record = new byte[EesVarRecordSize];
                WriteVariableRecord(added[i], record, 0);
                record.AsSpan(0, layout.RecordSize).CopyTo(records.AsSpan(i * layout.RecordSize)); // the old record is the first part of the new one
            }
            BitConverter.GetBytes((ushort)(count + added.Count)).CopyTo(tail, layout.Count);
            tail = tail[..insertAt].Concat(records).Concat(tail[insertAt..]).ToArray();
        }
        if (!layout.IsOld && tail.Length >= layout.Records) WriteSources(doc, before, tail);
        if (before.Sections is { } sections && !layout.IsOld)
        {
            int start = TrailerVarRecordsOffset + BitConverter.ToUInt16(tail, TrailerVarCountOffset) * EesVarRecordSize;
            WriteContents(sections, doc, before, IndexOfVariables(tail));
            tail = tail[..start].Concat(sections.Write()).ToArray();
        }
        if (!layout.IsOld && tail.Length >= layout.Records)
        {
            int count = BitConverter.ToUInt16(tail, layout.Count), start = layout.Records + count * layout.RecordSize;
            if (count != variablesBefore || doc.Variables.Any(v => v.KeyComment != (oldByIndex.GetValueOrDefault(v.RecordIndex)?.KeyComment ?? "")))
                tail = tail[..start].Concat(EesKeyComments.Replace(tail[start..], variablesBefore, CommentsByRecord(doc, tail, 0))).ToArray();
        }

        byte[] result = new byte[HeaderSize + payload.Length + tail.Length];
        Buffer.BlockCopy(original, 0, result, 0, 16);
        BitConverter.GetBytes((uint)payload.Length).CopyTo(result, 16);
        payload.CopyTo(result, HeaderSize);
        tail.CopyTo(result, HeaderSize + payload.Length);
        return result;
    }

    /// <summary>The comments of the key variables in the order of the records of a file.</summary>
    private static List<string> CommentsByRecord(EesDocument doc, byte[] file, int start)
    {
        var comments = doc.Variables.Where(v => v.KeyComment.Length > 0).GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().KeyComment, StringComparer.OrdinalIgnoreCase);
        return Enumerable.Range(0, BitConverter.ToUInt16(file, start + TrailerVarCountOffset))
            .Select(i => comments.GetValueOrDefault(ReadShortString(file, start + TrailerVarRecordsOffset + i * EesVarRecordSize, 30), "")).ToList();
    }

    /// <summary>Variables that only a Parametric table names; its columns refer to the variables of the file.</summary>
    private static List<string> TableVariables(EesDocument doc) => doc.ParametricTables.SelectMany(t => t.Columns)
        .Concat((doc.PlotStates ?? Array.Empty<EesPlotState>()).SelectMany(p => p.Data.Series).Where(s => s.Curve is { Stored: null, Source: EesPlotSource.Parametric }).SelectMany(s => new[] { s.XName, s.Name }))
        .Concat(doc.Diagram is { IsChanged: true } diagram ? diagram.Variables : Array.Empty<string>())
        .Distinct(StringComparer.OrdinalIgnoreCase).Except(doc.Variables.Select(v => v.Name), StringComparer.OrdinalIgnoreCase).Where(n => n.Length is > 0 and <= 30).ToList();

    private static Func<string, ushort> IndexOfVariables(byte[] tail)
    {
        var numbers = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < BitConverter.ToUInt16(tail, TrailerVarCountOffset); i++) numbers.TryAdd(ReadShortString(tail, TrailerVarRecordsOffset + i * EesVarRecordSize, 30), (ushort)(i + 1));
        return name => numbers.TryGetValue(name, out ushort number) ? number : throw new InvalidOperationException($"'{name}' cannot be a variable of an .EES file, so what shows it was not saved.");
    }

    private static void WriteContents(EesSections sections, EesDocument doc, EesDocument before, Func<string, ushort> indexOf)
    {
        var numbers = EesTableContent.Write(sections, doc, before, indexOf);
        if (doc.PlotStates != null) EesPlotContent.Write(sections, doc.PlotStates, numbers, indexOf);
        if (doc.Diagram is { IsChanged: true } diagram) diagram.WriteTo(sections, indexOf);
    }

    /// <summary>The value is in a record twice.</summary>
    private static void WriteSolvedValue(double? value, byte[] buf, int record, bool twice = true)
    {
        WriteFloat80(value ?? -9999.0, buf, record + 0x1F);
        if (twice) buf.AsSpan(record + 0x1F, 10).CopyTo(buf.AsSpan(record + 0xC4));
    }

    private static void WriteLowerBound(double? value, byte[] buf, int offset)
    {
        if (value.HasValue) WriteFloat80(value.Value, buf, offset); else WriteEesNegInfSentinel(buf, offset);
    }

    private static void WriteUpperBound(double? value, byte[] buf, int offset)
    {
        if (value.HasValue) WriteFloat80(value.Value, buf, offset); else WriteEesPosInfSentinel(buf, offset);
    }

    /// <summary>The numbers of the variables whose values are guesses or limits of others: they can only be written once all records are there.</summary>
    /// <param name="before">The document as it was in the file, whose fields stay where nothing changed; null for a new file.</param>
    private static void WriteSources(EesDocument doc, EesDocument? before, byte[] file, int start = 0)
    {
        int count = BitConverter.ToUInt16(file, start + TrailerVarCountOffset), first = start + TrailerVarRecordsOffset;
        var records = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++) records.TryAdd(ReadShortString(file, first + i * EesVarRecordSize, 30), i);
        var old = before?.Variables.ToDictionary(v => v.RecordIndex);
        foreach (var v in doc.Variables)
        {
            var o = v.RecordIndex >= 0 ? old?.GetValueOrDefault(v.RecordIndex) : null;
            if (o == null && v.GuessFrom == null && v.LowerFrom == null && v.UpperFrom == null) continue;
            if (!records.TryGetValue(v.Name, out int own)) continue;
            int record = first + (o != null ? v.RecordIndex : own) * EesVarRecordSize;
            void Put(int offset, string? now, string? was)
            {
                if (now != was) BitConverter.GetBytes((ushort)(now != null && records.TryGetValue(now, out int source) ? source + 1 : 0)).CopyTo(file, record + offset);
            }
            Put(108, v.GuessFrom, o?.GuessFrom); Put(110, v.LowerFrom, o?.LowerFrom); Put(112, v.UpperFrom, o?.UpperFrom);
        }
    }

    private static void WriteVariableRecord(EesVariableInfo v, byte[] buf, int r)
    {
        WriteShortString(v.Name, buf, r, 30);
        WriteSolvedValue(v.SolvedValue, buf, r);
        WriteFloat80(v.GuessValue, buf, r + 41);
        WriteLowerBound(v.LowerBound, buf, r + 51);
        WriteUpperBound(v.UpperBound, buf, r + 61);
        WriteShortString(v.Units, buf, r + 77, 44);
        WriteShortString((v.Name ?? string.Empty).ToUpperInvariant(), buf, r + 122, 30);
        // Display: automatic format with 3 figures, shown.
        BitConverter.GetBytes((ushort)v.SolveBlock).CopyTo(buf, r + 72);
        (buf[r + 0x4A], buf[r + 0x4B]) = (v.Name?.EndsWith('$') == true ? (byte)4 : v.Format.Style, v.Format.Digits);
        BitConverter.GetBytes((short)v.KeyOrder).CopyTo(buf, r + 114);
        buf[r + 0x74] = 2; buf[r + 0x75] = 0x80;
        buf[r + 0x78] = 1;
        buf[r + 0xBD] = 8; buf[r + 0xBE] = 0x80;
        for (int i = 0; i < 4; i++) EesTableContent.Blank.CopyTo(buf, r + 0x12A + 10 * i);
    }

    /// <param name="before">The old file that <paramref name="doc"/> was, with the sections that it had.</param>
    private static byte[] BuildNew(EesDocument doc, EesDocument? before = null)
    {
        string ver = string.IsNullOrWhiteSpace(doc.VersionTag)
            ? (doc.ComplexMode ? "C10.561" : "X10.561")
            : doc.VersionTag;
        if (ver.Length > 7) ver = ver[..7];

        string eqNorm = (doc.EquationsText ?? string.Empty).Replace("\r\n", "\n").Replace("\n", "\r\n");
        byte[] eqBytes = EncodeCp1252(eqNorm);

        foreach (string name in TableVariables(doc)) doc.Variables.Add(new EesVariableInfo { Name = name });
        int trailerLen = TrailerVarRecordsOffset + doc.Variables.Count * EesVarRecordSize;
        byte[] buf = new byte[HeaderSize + eqBytes.Length + trailerLen];

        // 16-byte header + eqLen
        buf[0] = (byte)ver.Length;
        Encoding.ASCII.GetBytes(ver, 0, ver.Length, buf, 1);
        if (doc.RawHeaderMeta != null && doc.RawHeaderMeta.Length == 8)
            Buffer.BlockCopy(doc.RawHeaderMeta, 0, buf, 8, 8);
        else
        {
            buf[8] = 0xCD; buf[9] = 0xAB; buf[10] = 0xBA; buf[11] = 0xDC;
        }
        BitConverter.GetBytes((uint)eqBytes.Length).CopyTo(buf, 16);
        Buffer.BlockCopy(eqBytes, 0, buf, HeaderSize, eqBytes.Length);

        int tr = HeaderSize + eqBytes.Length;

        // 6-byte UnitSystem
        EncodeUnitSystem(doc.UnitSystem, buf, tr);

        // Stop Criteria
        WriteFloat80(doc.ResidualTolerance > 0 ? doc.ResidualTolerance : 1e-6, buf, tr + 0x24);
        WriteFloat80(doc.ChangeTolerance > 0 ? doc.ChangeTolerance : 1e-9, buf, tr + 0x2E);
        BitConverter.GetBytes((ushort)Math.Clamp(doc.MaxIterations, 10, 65000)).CopyTo(buf, tr + 0x38);
        BitConverter.GetBytes(0x1C).CopyTo(buf, tr + 0x20);
        buf[tr + 0x3A] = 12;
        BitConverter.GetBytes(3600).CopyTo(buf, tr + 0x3C); // seconds

        // Default variable information for each first letter
        BitConverter.GetBytes(0x680).CopyTo(buf, tr + 0x40);
        for (int i = 0; i < 26; i++)
        {
            int letter = tr + 0x44 + i * 0x40;
            WriteFloat80(1, buf, letter);
            WriteEesNegInfSentinel(buf, letter + 0x0A);
            WriteEesPosInfSentinel(buf, letter + 0x14);
            buf[letter + 0x1E] = buf[letter + 0x1F] = 3;
        }

        // Preserve original pre-variable trailer bytes (display/font/window state) if present
        if (doc.RawPreVarTrailer != null && doc.RawPreVarTrailer.Length == TrailerVarCountOffset - 0x3A)
            Buffer.BlockCopy(doc.RawPreVarTrailer, 0, buf, tr + 0x3A, doc.RawPreVarTrailer.Length);

        // Variable Info header & 338-byte records
        BitConverter.GetBytes((ushort)doc.Variables.Count).CopyTo(buf, tr + TrailerVarCountOffset);
        BitConverter.GetBytes((uint)EesVarRecordSize).CopyTo(buf, tr + TrailerRecSizeOffset);

        for (int i = 0; i < doc.Variables.Count; i++)
        {
            WriteVariableRecord(doc.Variables[i], buf, tr + TrailerVarRecordsOffset + i * EesVarRecordSize);
        }
        WriteSources(doc, null, buf, tr);

        byte[] contents;
        if (doc.RawPostVarTrailer is { Length: > 0 } raw) contents = raw;
        else
        {
            EesSections sections = before?.Sections ?? EesSections.New();
            WriteContents(sections, doc, before ?? new EesDocument(), IndexOfVariables(buf[tr..]));
            contents = EesKeyComments.Replace(sections.Write(), 0, CommentsByRecord(doc, buf, tr));
        }
        return buf.Concat(contents).ToArray();
    }

    /// <summary>Whether tables or plots were changed, added or removed. That points of a plot follow the solution does not count.</summary>
    private static bool ContentsDiffer(EesDocument doc, EesDocument before)
    {
        if (before.Sections is not { } was) return false;
        if (doc.Diagram is { IsChanged: true }) return true;
        var numbers = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        ushort Number(string name) => numbers.TryGetValue(name, out ushort n) ? n : numbers[name] = (ushort)(60000 + numbers.Count);
        var tables = new EesDocument();
        tables.CopyContents(doc, withSolution: false);
        byte[] first = was.Write();
        var sections = new EesSections { Tables = was.Tables.Select(t => new EesSections.TableGroup { HasSettings = t.HasSettings, Active = t.Active, Tables = t.Tables.ToList() }).ToArray(), AfterTables = was.AfterTables, Plots = was.Plots, Settings = was.Settings, WindowSize = was.WindowSize, Windows = was.Windows, AfterWindows = was.AfterWindows, DiagramTexts = was.DiagramTexts, DiagramStrings = was.DiagramStrings, DiagramShapes = was.DiagramShapes, Rest = was.Rest };
        EesTableContent.Write(sections, tables, before, Number);
        if (!sections.Write().AsSpan().SequenceEqual(first)) return true;
        return doc.PlotStates is { } plots && (plots.Count != before.Plots.Count || plots.Any(p => p.FileIndex < 0));
    }

    /// <summary>
    /// Converts an RTF-encoded EES Equations Window string ({\rtf1...}) to clean EES source text,
    /// properly skipping font/color tables while preserving escaped EES braces \{ and \}.
    /// </summary>
    public static string StripRtfToEesText(string rtf)
    {
        var sb = new StringBuilder(rtf.Length);
        int n = rtf.Length;
        int i = 0;
        var skipStack = new Stack<bool>();
        bool skipping = false;

        static bool IsSkipDestination(string word) =>
            word is "fonttbl" or "colortbl" or "stylesheet" or "info" or "pict"
                or "header" or "footer" or "headerl" or "headerr" or "footerl" or "footerr"
                or "listtable" or "listoverridetable" or "revtbl" or "rsidtbl" or "generator" or "xmlnstbl";

        while (i < n)
        {
            char c = rtf[i];
            if (c == '{')
            {
                skipStack.Push(skipping);
                i++;
                // Check for ignorable destination `\*` or known non-text group right after `{`
                if (i + 1 < n && rtf[i] == '\\' && rtf[i + 1] == '*')
                {
                    skipping = true;
                    i += 2;
                }
                else if (i < n && rtf[i] == '\\')
                {
                    int j = i + 1;
                    while (j < n && char.IsLetter(rtf[j])) j++;
                    string dest = rtf[(i + 1)..j];
                    if (IsSkipDestination(dest))
                    {
                        skipping = true;
                        i = j;
                    }
                }
            }
            else if (c == '}')
            {
                skipping = skipStack.Count > 0 && skipStack.Pop();
                i++;
            }
            else if (c == '\\')
            {
                i++;
                if (i >= n) break;
                char next = rtf[i];

                if (next is '{' or '}' or '\\')
                {
                    if (!skipping) sb.Append(next);
                    i++;
                }
                else if (next == '\'')
                {
                    // Hex CP1252 byte: \'hh
                    if (i + 2 < n && byte.TryParse(rtf.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte bVal))
                    {
                        if (!skipping) sb.Append(DecodeCp1252Byte(bVal));
                        i += 3;
                    }
                    else i++;
                }
                else if (next == '~')
                {
                    if (!skipping) sb.Append(' ');
                    i++;
                }
                else if (next is '-' or '_')
                {
                    if (!skipping && next == '_') sb.Append('-');
                    i++;
                }
                else if (next is '\r' or '\n')
                {
                    if (!skipping) sb.Append('\n');
                    i++;
                }
                else if (char.IsLetter(next))
                {
                    int wStart = i;
                    while (i < n && char.IsLetter(rtf[i])) i++;
                    string word = rtf[wStart..i];

                    // Optional signed integer parameter
                    int pStart = i;
                    if (i < n && (rtf[i] == '-' || char.IsDigit(rtf[i])))
                    {
                        if (rtf[i] == '-') i++;
                        while (i < n && char.IsDigit(rtf[i])) i++;
                    }
                    string param = rtf[pStart..i];
                    if (i < n && rtf[i] == ' ') i++; // single delimiter space consumed by control word

                    if (IsSkipDestination(word))
                    {
                        skipping = true;
                        continue;
                    }

                    if (!skipping)
                    {
                        switch (word)
                        {
                            case "par":
                            case "line":
                                sb.Append('\n');
                                break;
                            case "tab":
                                sb.Append('\t');
                                break;
                            case "u":
                                if (int.TryParse(param, out int codePt))
                                {
                                    if (codePt < 0) codePt += 65536;
                                    sb.Append((char)codePt);
                                    if (i < n && rtf[i] == '?') i++; // skip fallback char
                                }
                                break;
                            case "endash":
                            case "emdash":
                                sb.Append('-');
                                break;
                            case "lquote":
                            case "rquote":
                                sb.Append('\'');
                                break;
                            case "ldblquote":
                            case "rdblquote":
                                sb.Append('"');
                                break;
                        }
                    }
                }
                else
                {
                    i++;
                }
            }
            else if (c is '\r' or '\n')
            {
                // Raw newlines inside RTF source are formatting whitespace, not paragraph breaks
                i++;
            }
            else
            {
                if (!skipping) sb.Append(c);
                i++;
            }
        }

        return NormalizeLineEndings(sb.ToString()).TrimEnd() + "\n";
    }

    /// <summary>
    /// Decodes a little-endian 80-bit x87 Extended floating-point number (Delphi Extended).
    /// Values with |exponent| > 1020 (such as EES's +/-1e4000 bound sentinels) return +/-Infinity or 0.
    /// </summary>
    internal static double ReadFloat80(byte[] buf, int offset)
    {
        if (offset < 0 || offset + 10 > buf.Length) return double.NaN;
        ulong mantissa = BitConverter.ToUInt64(buf, offset);
        ushort signExp = BitConverter.ToUInt16(buf, offset + 8);
        if (signExp == 0 && mantissa == 0) return 0.0;

        bool negative = (signExp & 0x8000) != 0;
        int exp = (signExp & 0x7FFF) - 16383;
        if ((signExp & 0x7FFF) == 0x7FFF)
            return mantissa == 0x8000000000000000UL ? (negative ? double.NegativeInfinity : double.PositiveInfinity) : double.NaN;
        if (exp > 1020) return negative ? double.NegativeInfinity : double.PositiveInfinity;
        if (exp < -1020) return 0.0;

        double val = (mantissa / (double)(1UL << 63)) * Math.Pow(2.0, exp);
        return negative ? -val : val;
    }

    /// <summary>
    /// Encodes an IEEE-754 double into little-endian 80-bit x87 Extended format.
    /// </summary>
    public static void WriteFloat80(double value, byte[] buf, int offset)
    {
        if (value == 0.0)
        {
            Array.Clear(buf, offset, 10);
            return;
        }
        if (double.IsNaN(value))
        {
            BitConverter.GetBytes(0xC000000000000000UL).CopyTo(buf, offset);
            BitConverter.GetBytes((ushort)0x7FFF).CopyTo(buf, offset + 8);
            return;
        }
        bool neg = value < 0;
        if (double.IsInfinity(value))
        {
            BitConverter.GetBytes(0x8000000000000000UL).CopyTo(buf, offset);
            BitConverter.GetBytes((ushort)(neg ? 0xFFFF : 0x7FFF)).CopyTo(buf, offset + 8);
            return;
        }

        ulong bits = (ulong)BitConverter.DoubleToInt64Bits(Math.Abs(value));
        int exp52 = (int)((bits >> 52) & 0x7FF) - 1023;
        ulong frac52 = bits & 0x000FFFFFFFFFFFFFUL;
        ulong mant64 = (1UL << 63) | (frac52 << 11);
        ushort signExp = (ushort)((exp52 + 16383) | (neg ? 0x8000 : 0));

        BitConverter.GetBytes(mant64).CopyTo(buf, offset);
        BitConverter.GetBytes(signExp).CopyTo(buf, offset + 8);
    }

    private static readonly byte[] NoLowerLimit = { 0x4F, 0x70, 0x44, 0x98, 0xE9, 0x68, 0xC8, 0xA7, 0xE3, 0xF3 };

    private static void WriteEesNegInfSentinel(byte[] buf, int offset)
    {
        // Exact EES -1e4000 lower-bound sentinel recovered from fn_8875fc & guesses.EES
        NoLowerLimit.CopyTo(buf, offset);
    }

    private static void WriteEesPosInfSentinel(byte[] buf, int offset)
    {
        // Exact EES +1e4000 upper-bound sentinel recovered from fn_8875fc & guesses.EES
        byte[] s = { 0x4F, 0x70, 0x44, 0x98, 0xE9, 0x68, 0xC8, 0xA7, 0xE3, 0x73 };
        Buffer.BlockCopy(s, 0, buf, offset, 10);
    }

    private static UnitSystemConfig DecodeUnitSystem(byte[] data, int trOff)
    {
        bool isSI = data[trOff + 0] == 0;
        bool isMolar = data[trOff + 1] != 0;
        bool isAbsTemp = data[trOff + 2] != 0;
        byte pCode = data[trOff + 3];
        bool isRad = data[trOff + 4] != 0;
        bool isBigEnergy = data[trOff + 5] != 0;

        string temp = isSI ? (isAbsTemp ? "K" : "C") : (isAbsTemp ? "R" : "F");
        string press = isSI
            ? pCode switch { 1 => "bar", 2 => "Pa", 3 => "MPa", _ => "kPa" }
            : pCode switch { 1 => "atm", _ => "psia" };
        string energy = isSI ? (isBigEnergy ? "kJ" : "J") : (isBigEnergy ? "Btu" : "Btu");

        return new UnitSystemConfig
        {
            IsSI = isSI,
            MassBasis = isMolar ? "molar" : "mass",
            TemperatureUnit = temp,
            PressureUnit = press,
            EnergyUnit = energy,
            TrigInDegrees = !isRad
        };
    }

    private static void EncodeUnitSystem(UnitSystemConfig u, byte[] buf, int trOff)
    {
        buf[trOff + 0] = (byte)(u.IsSI ? 0 : 1);
        buf[trOff + 1] = (byte)(string.Equals(u.MassBasis, "molar", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
        buf[trOff + 2] = (byte)(u.TemperatureUnit is "K" or "k" or "R" or "r" ? 1 : 0);
        buf[trOff + 3] = u.IsSI
            ? (byte)(u.PressureUnit.ToUpperInvariant() switch { "BAR" => 1, "PA" => 2, "MPA" => 3, _ => 0 })
            : (byte)(u.PressureUnit.Equals("atm", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
        buf[trOff + 4] = (byte)(u.TrigInDegrees ? 0 : 1);
        buf[trOff + 5] = (byte)(u.EnergyUnit.Equals("J", StringComparison.OrdinalIgnoreCase) ? 0 : 1);
        // What EES multiplies angles by.
        if (trOff + 16 <= buf.Length) WriteFloat80(u.TrigInDegrees ? Math.PI / 180 : 1, buf, trOff + 6);
    }

    internal static string DecodeText(ReadOnlySpan<byte> text) => DecodeCp1252(text.ToArray(), 0, text.Length).TrimEnd('\0');

    internal static string ReadShortString(byte[] data, int offset, int maxLen)
    {
        if (offset < 0 || offset >= data.Length) return string.Empty;
        int len = Math.Min(data[offset], Math.Min(maxLen, data.Length - offset - 1));
        if (len <= 0) return string.Empty;
        return DecodeCp1252(data, offset + 1, len).TrimEnd('\0');
    }

    internal static void WriteShortString(string? s, byte[] buf, int offset, int maxLen)
    {
        if (string.IsNullOrEmpty(s)) { buf[offset] = 0; return; }
        byte[] bytes = EncodeCp1252(s);
        int len = Math.Min(bytes.Length, maxLen);
        buf[offset] = (byte)len;
        Buffer.BlockCopy(bytes, 0, buf, offset + 1, len);
    }

    private static char DecodeCp1252Byte(byte b)
        => b >= 0x80 && b <= 0x9F ? Cp1252High[b - 0x80] : (char)b;

    private static string DecodeCp1252(byte[] data, int offset, int length)
    {
        var sb = new StringBuilder(length);
        for (int i = 0; i < length; i++)
        {
            byte b = data[offset + i];
            if (b == 0x00) continue; // Skip stray Delphi NUL padding before {$ID$} tags
            char c = DecodeCp1252Byte(b);
            sb.Append(c == '\u00A0' ? ' ' : c);
        }
        return sb.ToString();
    }

    internal static byte[] EncodeCp1252(string text)
    {
        var bytes = new byte[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c < 0x80 || (c >= 0xA0 && c <= 0xFF))
                bytes[i] = (byte)c;
            else
            {
                int idx = Array.IndexOf(Cp1252High, c);
                bytes[i] = idx >= 0 ? (byte)(0x80 + idx) : (byte)'?';
            }
        }
        return bytes;
    }

    /// <summary>Encodes EES source text as the RTF that EES v12+ stores for its Equations window.</summary>
    public static string TextToRtf(string text)
    {
        var sb = new StringBuilder(text.Length + 160);
        sb.Append("{\\rtf1\\ansi\\ansicpg1252\\deff0\\nouicompat{\\fonttbl{\\f0\\fnil\\fcharset0 Arial;}}\r\n");
        sb.Append("{\\colortbl ;\\red0\\green0\\blue0;}\\viewkind4\\uc1\\pard\\cf1\\f0\\fs20 ");
        foreach (char ch in NormalizeLineEndings(text))
        {
            if (ch == '\n') sb.Append("\\par\r\n");
            else if (ch is '\\' or '{' or '}') sb.Append('\\').Append(ch);
            else if (ch == '\t') sb.Append("\\tab ");
            else if (ch is >= ' ' and <= '~') sb.Append(ch);
            else
            {
                byte b = EncodeCp1252(ch.ToString())[0];
                if (b != (byte)'?') sb.Append("\\'").Append(b.ToString("x2", CultureInfo.InvariantCulture));
                else sb.Append("\\u").Append((short)ch).Append('?');
            }
        }
        return sb.Append("}\r\n").ToString();
    }

    private static string NormalizeLineEndings(string s)
        => s.Replace("\r\n", "\n").Replace("\r", "\n");

    /// <summary>
    /// Decodes BOTH embedded Parametric Tables AND embedded Lookup Tables stored sequentially
    /// in the post-variable binary trailer of F-Chart .EES files.
    /// Verified byte-for-byte on Solving_cycle.EES, PolarPlots.EES, Rankine.ees,
    /// periodic_steady_state.EES, 2-stroke engine.EES, Copper.ees, drag.ees, and Nlinrg.ees.
    /// </summary>
    private static int TryExtractEmbeddedTables(
        byte[] tail,
        List<EesVariableInfo> vars,
        List<EesParametricTable> paramTables,
        Analysis.LookupTableStore lookupStore)
    {
        if (tail.Length < 16) return 0;
        const int ColHeaderBytes = 0x296;
        int pos = 0;
        try
        {
            uint nParam = BitConverter.ToUInt32(tail, pos);
            pos += 4;

            // 1. Decode all nParam Parametric Tables (columns indexed by 1-based uint16 into vars)
            if (nParam > 0 && nParam <= 32)
            {
                for (int t = 0; t < nParam; t++)
                {
                    if (pos + 9 >= tail.Length) break;
                    // +0: flag (1), +1: id (4), +5: hdrSize (4, typically 899 = 0x383)
                    int hdrSizeOff = pos + 5;
                    uint hdrSize = BitConverter.ToUInt32(tail, hdrSizeOff);
                    if (hdrSize < 100 || hdrSize > 4096) break;

                    string tblName = ReadShortString(tail, hdrSizeOff + 52, 40).Trim();
                    if (string.IsNullOrWhiteSpace(tblName)) tblName = $"Table {t + 1}";

                    int dimOff = hdrSizeOff + 4 + (int)hdrSize;
                    if (dimOff + 4 >= tail.Length) break;

                    short signedCols = BitConverter.ToInt16(tail, dimOff);
                    int nCols, nRows, idxOff;
                    if (signedCols < 0 && -signedCols <= 100)
                    {
                        // Legacy T10.030 parametric table header: int16(-nCols), ShortString version, 8-byte meta, uint16 nRows, uint16[nCols] varIndices
                        nCols = -signedCols;
                        int verLen = tail[dimOff + 2];
                        int rowsOff = dimOff + 3 + verLen + 8;
                        if (rowsOff + 2 + nCols * 2 >= tail.Length) break;
                        nRows = BitConverter.ToUInt16(tail, rowsOff);
                        idxOff = rowsOff + 2;
                    }
                    else
                    {
                        nCols = (ushort)signedCols;
                        nRows = BitConverter.ToUInt16(tail, dimOff + 2);
                        idxOff = dimOff + 4;
                    }

                    if (nCols <= 0 || nCols > 100 || nRows <= 0 || nRows > 50000) break;
                    if (idxOff + nCols * 2 >= tail.Length) break;

                    var colNames = new List<string>(nCols);
                    for (int c = 0; c < nCols; c++)
                    {
                        ushort vIdx = BitConverter.ToUInt16(tail, idxOff + c * 2);
                        string cname = (vIdx >= 1 && vIdx <= vars.Count) ? vars[vIdx - 1].Name : $"Col{c + 1}";
                        colNames.Add(string.IsNullOrWhiteSpace(cname) ? $"Col{c + 1}" : cname);
                    }

                    int colOff = idxOff + nCols * 2;
                    var tbl = new EesParametricTable { Name = tblName };
                    tbl.Columns.AddRange(colNames);
                    for (int r = 0; r < nRows; r++)
                    {
                        tbl.Rows.Add(new double[nCols]);
                        tbl.IsInput.Add(new bool[nCols]);
                        tbl.Text.Add(new string?[nCols]);
                    }
                    bool ok = true;

                    for (int c = 0; c < nCols; c++)
                    {
                        // Column: 0x296-byte header, nRows float80 values, nRows status bytes (1 = typed, 0 = computed),
                        // and for string variables nRows cells of uint32 length + ShortString.
                        int dataOff = colOff + ColHeaderBytes;
                        if (dataOff + nRows * 11 > tail.Length) { ok = false; break; }
                        colOff = dataOff + nRows * 11;
                        bool isText = colNames[c].EndsWith("$", StringComparison.Ordinal);
                        for (int r = 0; r < nRows; r++)
                        {
                            tbl.IsInput[r][c] = tail[dataOff + nRows * 10 + r] == 1;
                            double v = ReadFloat80(tail, dataOff + r * 10);
                            tbl.Rows[r][c] = !isText && double.IsFinite(v) && Math.Abs(v + 9999.0) > 1e-9 && Math.Abs(v) < 1e200 ? v : double.NaN;
                            if (!isText) continue;
                            int len = BitConverter.ToInt32(tail, colOff);
                            if (len < 0 || colOff + 4 + len > tail.Length) { ok = false; break; }
                            tbl.Text[r][c] = len > 1 ? ReadShortString(tail, colOff + 4, len - 1) : string.Empty;
                            colOff += 4 + len;
                        }
                        if (!ok) break;
                    }
                    if (!ok) break;
                    paramTables.Add(tbl);
                    var asLookup = new Analysis.LookupTable(tblName, colNames);
                    asLookup.Rows.AddRange(tbl.Rows.Select(r => (double[])r.Clone()));
                    lookupStore.AddTable(asLookup); // TableValue('Table 1', row, 'Col')
                    pos = colOff;
                }
            }
            else if (nParam > 32)
            {
                return pos;
            }

            // 2. Decode all nLookup Lookup Tables following Parametric Tables (skipping any 0-padding bytes if needed)
            if (pos + 4 <= tail.Length)
            {
                // Advance past small zero padding (0..16 bytes) before uint32 nLookup
                int scanEnd = Math.Min(tail.Length - 18, pos + 24);
                int lookupStart = pos;
                for (int p = pos; p <= scanEnd; p++)
                {
                    uint candN = BitConverter.ToUInt32(tail, p);
                    if (candN >= 1 && candN <= 32 && p + 13 <= tail.Length)
                    {
                        uint candHdr = BitConverter.ToUInt32(tail, p + 9);
                        if (candHdr >= 200 && candHdr <= 2048)
                        {
                            lookupStart = p;
                            break;
                        }
                    }
                }
                pos = lookupStart;

                uint nLookup = BitConverter.ToUInt32(tail, pos);
                if (nLookup >= 1 && nLookup <= 32)
                {
                    int hdrSizeOff = pos + 9; // +4 flag(1) + id(4) -> +9 uint32 hdrSize
                    for (int t = 0; t < nLookup; t++)
                    {
                        if (hdrSizeOff + 60 >= tail.Length) break;
                        uint hdrSize = BitConverter.ToUInt32(tail, hdrSizeOff);
                        if (hdrSize < 100 || hdrSize > 4096) break;

                        string tblName = ReadShortString(tail, hdrSizeOff + 52, 40).Trim();
                        if (string.IsNullOrWhiteSpace(tblName)) tblName = $"Lookup {t + 1}";

                        int dimOff = hdrSizeOff + 4 + (int)hdrSize;
                        if (dimOff + 4 >= tail.Length) break;
                        ushort nCols = BitConverter.ToUInt16(tail, dimOff);
                        short signedRows = BitConverter.ToInt16(tail, dimOff + 2);
                        int nRows;
                        int colOff;
                        if (signedRows < 0 && -signedRows <= 50000)
                        {
                            // 2D Matrix / styled Lookup Table (e.g. Tungsten.EES): int16(-nRows) followed by nRows*4 row-meta bytes
                            nRows = -signedRows;
                            colOff = dimOff + 4 + nRows * 4;
                        }
                        else
                        {
                            nRows = (ushort)signedRows;
                            colOff = dimOff + 4;
                        }
                        if (nCols == 0 || nCols > 100 || nRows == 0 || nRows > 50000) break;
                        var colNames = new List<string>(nCols);
                        var colData = new List<double[]>(nCols);
                        bool ok = true;

                        for (int c = 0; c < nCols; c++)
                        {
                            if (colOff + ColHeaderBytes + nRows * 10 > tail.Length) { ok = false; break; }
                            string rawHdr = ReadShortString(tail, colOff, 48);
                            string colName = rawHdr.Split(new[] { '\r', '\n', '[' }, StringSplitOptions.RemoveEmptyEntries)
                                .FirstOrDefault()?.Trim() ?? $"Col{c + 1}";
                            if (string.IsNullOrWhiteSpace(colName)) colName = $"Col{c + 1}";
                            colNames.Add(colName);

                            int dataOff = colOff + ColHeaderBytes;
                            var vals = new double[nRows];
                            for (int r = 0; r < nRows; r++)
                            {
                                double v = ReadFloat80(tail, dataOff + r * 10);
                                vals[r] = (double.IsFinite(v) && Math.Abs(v - (-9999.0)) > 1e-9 && Math.Abs(v) < 1e200) ? v : double.NaN;
                            }
                            colData.Add(vals);
                            colOff = dataOff + nRows * 11 + 3;
                        }

                        if (ok && colNames.Count == nCols)
                        {
                            var tbl = new Analysis.LookupTable(tblName, colNames);
                            for (int r = 0; r < nRows; r++)
                            {
                                var row = new double[nCols];
                                for (int c = 0; c < nCols; c++) row[c] = colData[c][r];
                                tbl.Rows.Add(row);
                            }
                            lookupStore.AddTable(tbl);
                        }
                        hdrSizeOff = colOff;
                    }
                    pos = hdrSizeOff;
                }
            }
        }
        catch
        {
            // Older/variant trailer layouts fall back gracefully without failing file open
        }
        return pos;
    }
}
