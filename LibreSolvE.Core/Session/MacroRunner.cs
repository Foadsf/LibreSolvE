using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Connections;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Properties;

namespace LibreSolvE.Core.Session;

/// <summary>
/// Plays EES macros (.emf files and the lines between $RunMacroAfter and $EndMacro) on a <see cref="ModelSession"/>.
/// Excel and Word commands work on the files themselves, so neither program is needed.
/// </summary>
public sealed partial class MacroRunner
{
    private readonly ModelSession _session;
    private readonly IReadOnlyList<string> _arguments;
    private Workbook? _workbook;
    private WordDocument? _word;
    private Queue<string> _files = new();
    private bool _logging = true, _quit;
    private string? _logFile;
    private const int MostLogLines = 20000;

    /// <summary>Every command that was carried out, with what it had to say.</summary>
    public List<string> Log { get; } = new();
    public Action<string>? Logged { get; set; }
    /// <summary>Called with the name of a window that the macro wants in front.</summary>
    public Action<string>? ShowWindow { get; set; }
    /// <summary>Why the macro stopped before its end.</summary>
    public string? Error { get; private set; }

    /// <param name="arguments">What %%1, %%2 ... stand for in the macro.</param>
    public MacroRunner(ModelSession session, IReadOnlyList<string>? arguments = null) => (_session, _arguments) = (session, arguments ?? Array.Empty<string>());

    private ModelScope Scope => _session.Scope;

    public bool RunFile(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"There is no macro file '{path}'.");
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Contains((byte)0)) throw new InvalidDataException($"'{Path.GetFileName(path)}' is not an EES macro. Pictures (Enhanced Metafiles) have the same extension.");
        return Run(System.Text.Encoding.Latin1.GetString(bytes));
    }

    [GeneratedRegex(@"^(?:LABEL\s+)?(\d{1,5})\s*:(?!=)\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex LabelPattern();

    /// <summary>Carries out the commands. Returns false, with <see cref="Error"/>, when one failed.</summary>
    public bool Run(string text)
    {
        Error = null;
        string[] lines = text.Split('\n').Select(l => EesPreprocessor.WithoutLineComments(l.TrimEnd('\r'))).ToArray();
        var labels = new Dictionary<int, int>();
        var starts = new Dictionary<int, int>(); // Until → Repeat
        var open = new Stack<int>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (LabelPattern().Match(lines[i]) is { Success: true } label)
            {
                labels[int.Parse(label.Groups[1].Value, CultureInfo.InvariantCulture)] = i;
                lines[i] = label.Groups[2].Value;
            }
            string first = FirstWord(lines[i]);
            if (first == "REPEAT") open.Push(i);
            else if (first == "UNTIL")
            {
                if (open.Count == 0) { Error = $"line {i + 1}: Until without Repeat"; return false; }
                starts[i] = open.Pop();
            }
        }
        if (open.Count > 0) { Error = $"line {open.Peek() + 1}: Repeat without Until"; return false; }

        int onError = 0;
        for (int at = 0; at < lines.Length && !_quit;)
        {
            string line = lines[at];
            if (line.Length == 0) { at++; continue; }
            _session.Cancellation.ThrowIfCancellationRequested();
            try
            {
                line = WithArguments(line);
                if (_logging) Write(line);
                int next = at + 1;
                switch (FirstWord(line))
                {
                    case "REPEAT": break;
                    case "UNTIL": if (!Scope.Test(line[5..].Trim())) next = starts[at] + 1; break;
                    default: next = Statement(line, at + 1, labels, ref onError); break;
                }
                at = next;
            }
            catch (Exception failure) when (failure is not (OperationCanceledException or OutOfMemoryException))
            {
                Write($"  error: {failure.Message}");
                if (onError == 0) { Error = $"line {at + 1} ({line}): {failure.Message}"; break; }
                at = LineOf(onError, labels);
            }
        }
        if (_logFile != null) ModelFiles.Write(_logFile, _session.Folder, string.Join("\r\n", Log) + "\r\n", append: false);
        return Error == null;
    }

    private void Write(string line)
    {
        if (Log.Count == MostLogLines) Log.Add("... the rest is not logged");
        if (Log.Count > MostLogLines) return;
        Log.Add(line);
        Logged?.Invoke(line);
    }

    [GeneratedRegex(@"%%(\d+)")]
    private static partial Regex ArgumentPattern();
    private string WithArguments(string line) => ArgumentPattern().Replace(line, m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) is var n && n >= 1 && n <= _arguments.Count
        ? _arguments[n - 1] : throw new InvalidOperationException($"the macro needs a value for {m.Value}, which a program that starts it supplies"));

    private static string FirstWord(string line) => Regex.Match(line, @"^[A-Za-z$][\w.$]*").Value.ToUpperInvariant();
    private static int LineOf(int label, Dictionary<int, int> labels) => labels.TryGetValue(label, out int line) ? line : throw new InvalidOperationException($"There is no label {label}:");

    /// <summary>Position of a word outside quotes and brackets, or -1.</summary>
    private static int Find(string line, string word, int from = 0)
    {
        bool quoted = false;
        int depth = 0;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '\'') quoted = !quoted;
            if (quoted) continue;
            if (line[i] is '(' or '[') depth++;
            if (line[i] is ')' or ']') depth--;
            if (i < from || depth != 0 || i + word.Length > line.Length || !line.AsSpan(i, word.Length).Equals(word, StringComparison.OrdinalIgnoreCase)) continue;
            if (char.IsLetter(word[0]) && (i > 0 && (char.IsLetterOrDigit(line[i - 1]) || line[i - 1] is '_' or '$') || i + word.Length < line.Length && (char.IsLetterOrDigit(line[i + word.Length]) || line[i + word.Length] is '_' or '$'))) continue;
            return i;
        }
        return -1;
    }

    /// <summary>Carries out one statement and returns the line to go on with.</summary>
    private int Statement(string line, int next, Dictionary<int, int> labels, ref int onError)
    {
        string first = FirstWord(line);
        if (first == "IF")
        {
            int then = Find(line, "THEN");
            if (then < 0) throw new FormatException("If needs Then on the same line.");
            int otherwise = Find(line, "ELSE", then);
            string yes = line[(then + 4)..(otherwise < 0 ? line.Length : otherwise)].Trim(), no = otherwise < 0 ? "" : line[(otherwise + 4)..].Trim();
            string chosen = Scope.Test(line[2..then].Trim()) ? yes : no;
            return chosen.Length == 0 ? next : Statement(chosen, next, labels, ref onError);
        }
        if (first == "GOTO") return LineOf(Scope.Integer(line[4..]), labels);
        if (first == "ONERROR")
        {
            var m = Regex.Match(line, @"^ONERROR\s+GOTO\s+(\d+)$", RegexOptions.IgnoreCase);
            if (!m.Success) throw new FormatException("Write OnError Goto and a label.");
            onError = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (onError != 0) LineOf(onError, labels);
            return next;
        }
        if (first is "STOP") return int.MaxValue;
        if (first is "QUIT") { _quit = true; return next; }

        if (first == "ASSIGN") line = line[6..].Trim();
        int equals = Find(line, "=");
        if (equals > 0)
        {
            string name = line[..equals].TrimEnd(':', ' ', '\t');
            if (ModelScope.IsName(name.Replace(" ", "")) && Regex.IsMatch(name, @"^[^\s\[]+\s*(\[.*\])?$")) { Assign(name.Replace(" [", "["), line[(equals + 1)..].Trim()); return next; }
            if (Regex.IsMatch(name, @"^(?!EXCEL|WORD|MATLAB|SERIAL)\w+\.[\w.]+\$?\s*(\[[^\]]*\])?$", RegexOptions.IgnoreCase)) { Setting(name, line[(equals + 1)..].Trim()); return next; }
        }
        if (Regex.Match(line, @"^(?!EXCEL|WORD|MATLAB|SERIAL)(\w+)\.(hide|show)\s*(\[[^\]]*\])?$", RegexOptions.IgnoreCase) is { Success: true } shown)
        {
            Setting($"{shown.Groups[1].Value}.hide{shown.Groups[3].Value}", shown.Groups[2].Value.Equals("hide", StringComparison.OrdinalIgnoreCase) ? "1" : "0");
            return next;
        }
        Command(line, first);
        return next;
    }

    /// <summary>Name.left = 100: a setting of an item on the Diagram window.</summary>
    private void Setting(string name, string value)
    {
        name = name.Replace(" ", "");
        if (name.Contains('[')) name = Scope.Element(name);
        if (name.Split('[')[0].EndsWith(".show", StringComparison.OrdinalIgnoreCase)) (name, value) = (Regex.Replace(name, @"\.show(?=$|\[)", ".hide", RegexOptions.IgnoreCase), Scope.Number(value) != 0 ? "0" : "1");
        _session.SetDiagram(name, ModelScope.IsText(name) ? new(double.NaN, Scope.Text(value)) : new(Scope.Number(value)));
    }

    /// <summary>CheckBox 'Name' Check {Execute} and RadioButton 'Name' 2 {Execute}.</summary>
    private void Control(CommandText c, bool isCheckBox)
    {
        string name = Scope.Text(c.Need(0, "the name of the control")), action = c.Need(1, isCheckBox ? "Check or UnCheck" : "the number of a button");
        action = ModelScope.IsTextExpression(action) ? Scope.Text(action) : Regex.IsMatch(action, "^(un)?check$", RegexOptions.IgnoreCase) ? action : Scope.Integer(action).ToString(CultureInfo.InvariantCulture);
        var item = _session.SetControl(name, action);
        if (item.Kind != (isCheckBox ? DiagramKind.CheckBox : DiagramKind.RadioGroup)) throw new ArgumentException($"'{name}' is not a {(isCheckBox ? "check box" : "group of buttons")}.");
    }

    private void Skip(string why) => Write($"  skipped: {why}");

    // ------------------------------------------------------------------ assignments

    private void Assign(string name, string value)
    {
        string bare = name.Split('[')[0].TrimEnd('$').ToUpperInvariant();
        if (bare is "LOOKUP" or "PARAMETRIC" && name.Contains('['))
        {
            var cell = ModelScope.Split(name[(name.IndexOf('[') + 1)..name.LastIndexOf(']')]);
            if (cell.Count == 2) cell.Insert(0, "1");
            if (cell.Count != 3) throw new FormatException($"Write {name.Split('[')[0]}['Table', row, column] = value.");
            DataCell content = Scope.Value(value);
            int row = Scope.Integer(cell[1]);
            string column = ColumnWord(cell[2]);
            if (bare == "LOOKUP")
            {
                var table = _session.Lookup(cell[0]);
                if (row < 1 || row > table.Rows.Count) throw new ArgumentException($"Table '{table.Name}' has no row {row}.");
                TableEdit.Set(table, row, TableEdit.NeedColumn(table, column), content);
            }
            else
            {
                var table = _session.Parametric(cell[0]);
                ParametricEdit.Set(table, row, ParametricEdit.ColumnOf(table, column), content);
            }
            _session.Changed();
            return;
        }

        name = Scope.Element(name);
        string function = FirstWord(value);
        if (function.StartsWith("GETDIRECTORY")) { _session.Assign(name, new(double.NaN, _session.Folder)); return; }
        if (function == "GETFIRSTFILE$")
        {
            string[] wanted = Inside(value).Split(',');
            string pattern = wanted[0].Trim().Trim('\'');
            bool deep = wanted.Length > 1 && wanted[1].Trim().Equals("RECURSE", StringComparison.OrdinalIgnoreCase);
            var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = deep, IgnoreInaccessible = true };
            _files = new Queue<string>(Directory.EnumerateFiles(_session.Folder, pattern, options).Order(StringComparer.OrdinalIgnoreCase));
            function = "GETNEXTFILE$";
        }
        if (function == "GETNEXTFILE$") { _session.Assign(name, new(double.NaN, _files.TryDequeue(out string? file) ? file : "")); return; }
        if (function == "MESSAGEDIALOG") { _session.Assign(name, new(Dialog(value))); return; }
        _session.Assign(name, ModelScope.IsText(name) ? new(double.NaN, Scope.Text(value)) : new(Scope.Number(value)));
    }

    /// <summary>A column is a name in quotes, a text variable, a number, or a variable that holds the number.</summary>
    private string ColumnWord(string word) => ModelScope.IsTextExpression(word) ? Scope.Text(word) : Scope.Integer(word).ToString(CultureInfo.InvariantCulture);

    private static string Inside(string call)
    {
        int open = call.IndexOf('('), close = call.LastIndexOf(')');
        return open < 0 ? "" : close > open ? call[(open + 1)..close] : throw new FormatException($"'{call}' has no closing bracket.");
    }

    private int Dialog(string call)
    {
        var m = Regex.Match(Inside(call), @"^\s*\[(.*?)\]\s*,\s*(.*)$", RegexOptions.Singleline);
        if (!m.Success) throw new FormatException("Write MessageDialog([OK, Cancel], 'text').");
        string question = Scope.Text(m.Groups[2].Value);
        Write($"  message: {question}");
        if (_session.Ask != null) return _session.Ask(m.Groups[1].Value.Split(',').Select(b => b.Trim()).ToList(), question);
        _session.Messages.Add($"Message: {question}");
        return 1;
    }

    // ------------------------------------------------------------------ commands

    /// <summary>A file name may be written without quotes, also when it has spaces.</summary>
    private string FileName(string line, string command)
    {
        string rest = line[command.Length..].Trim();
        if (rest.StartsWith('(')) rest = Inside(rest).Trim();
        if (rest.Length == 0) throw new FormatException($"{command} needs the name of a file.");
        return ModelScope.IsTextExpression(rest) ? Scope.Text(CommandText.Words(rest)[0]) : rest;
    }

    private void NeedPermission(string path)
    {
        if (!_session.MayChangeFiles && File.Exists(path)) throw new UnauthorizedAccessException($"A macro inside a model may not change or remove '{Path.GetFileName(path)}'. Play it as a macro file to allow that.");
    }

    private void Command(string line, string first)
    {
        if (first.StartsWith("EXCEL.")) { Excel(line, first[6..]); return; }
        if (first.StartsWith("WORD.")) { Word(line, first[5..]); return; }
        if (first.StartsWith("MATLAB.")) { Matlab(line, first[7..]); return; }
        var c = CommandText.Parse(line);
        if (first.StartsWith("SERIAL.")) { Serial(c, first[7..]); return; }
        switch (first)
        {
            case "SOLVE":
            {
                var result = _session.Solve();
                if (!result.Succeeded) throw new InvalidOperationException(result.FailureMessage ?? "The equations do not solve.");
                Write("  solved");
                break;
            }
            case "SOLVETABLE":
            {
                var (firstRow, last) = c.Take("Rows") is { } rows ? Scope.Range(rows) : (1, int.MaxValue);
                var table = _session.Parametric(c.Arguments.Count > 0 ? c.Arguments[0] : "1");
                var result = _session.SolveTable(table, new TableRunOptions(firstRow, last, c.Has("R"), c.Has("S"), c.Has("U")));
                Write($"  {result.ConvergedRuns} runs solved");
                foreach (var (row, why) in result.Failures) Write($"  run {row + 1}: {why}");
                if (result.Failures.Count > 0 && (c.Has("S") || result.ConvergedRuns == 0)) throw new InvalidOperationException($"Run {result.Failures.First().Key + 1} of table '{table.Name}' did not solve: {result.Failures.First().Value}");
                break;
            }
            case "CHECK":
                LseEngine.ParseToAst(EesPreprocessor.Process(_session.Document.EquationsText, new EesPreprocessContext { BaseDirectory = _session.Folder }).ExpandedSource);
                break;
            case "MINIMIZE" or "MAXIMIZE" or "MINIMIZETABLE" or "MAXIMIZETABLE": Optimize(c, first); break;
            case "UNCERTAINTY" or "UNCERTAINTYTABLE": Uncertainty(c, first); break;

            case "OPEN":
                _session.Open(Existing(FileName(line, "OPEN")));
                break;
            case "NEW": _session.New(); break;
            case "SAVE":
            {
                string? file = line.Trim().Length > 4 ? FileName(line, "SAVE") : null;
                NeedPermission(file == null ? _session.ModelPath : ModelFiles.Resolve(file, _session.Folder));
                _session.Save(file);
                break;
            }
            case "SAVESOLUTION": _session.SaveSolution(Scope.Text(c.Need(0, "the name of a file")), c.Has("A")); break;
            case "SAVETABLE": _session.SaveTable(c, new[] { $"'{_session.Parametric(c.Need(0, "the name of a table")).Name}'" }.Concat(c.Arguments.Skip(1)).ToList()); break;
            case "SAVELOOKUP": _session.SaveTable(c, new[] { $"'Lookup:{_session.Lookup(c.Need(0, "the name of a table")).Name}'" }.Concat(c.Arguments.Skip(1)).ToList()); break;
            case "SAVEARRAYS": _session.SaveTable(c, new[] { "'Arrays'", c.Arguments[^1] }); break;
            case "SAVEINTEGRAL": _session.SaveTable(c, new[] { "'Integral'", c.Need(0, "the name of a file") }); break;
            case "SAVEPLOT": _session.SavePlot(c.Need(0, "the name of a plot"), Scope.Text(c.Need(1, "the name of a file"))); break;
            case "EXPORT" or "EXPORTTEXT": _session.Export(c, new[] { Scope }); break;
            case "IMPORT" or "IMPORTTEXT":
                foreach (var (name, cell) in InputDirectives.Import(c, Scope, _session.Folder, _session.Clipboard, needClipboard: true)) _session.Assign(name, cell);
                break;
            case "DELETE":
            {
                string path = Existing(FileName(line, "DELETE"));
                NeedPermission(path);
                File.Delete(path);
                _session.Messages.Add($"Deleted {path}");
                break;
            }
            case "RENAME":
            {
                string from = Existing(Scope.Text(c.Need(0, "the name of a file"))), to = ModelFiles.Resolve(Scope.Text(c.Need(1, "a new name")), Path.GetDirectoryName(from));
                NeedPermission(from);
                if (File.Exists(to)) throw new IOException($"'{to}' exists already.");
                File.Move(from, to);
                _session.Messages.Add($"Renamed {from} to {Path.GetFileName(to)}");
                break;
            }
            case "SETDIRECTORY":
            {
                string folder = ModelFiles.Resolve(FileName(line, "SETDIRECTORY"), _session.Folder);
                if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"There is no folder '{folder}'.");
                _session.Folder = folder;
                break;
            }
            case "RUN": Start(line[3..].Trim()); break;

            case "RESET": foreach (string name in c.Arguments) _session.Unassign(Scope.Element(name)); break;
            case "RESETGUESSES": _session.ResetGuesses(); break;
            case "UPDATEGUESSES": _session.UpdateGuesses(); break;
            case "UNITS": _session.SetUnits(line[5..]); break;
            case "STOPCRIT" or "STOPCRITERIA": _session.SetStopCriteria(c); break;
            case "VARINFO" or "DEFVARINFO": VariableInfo(c, first == "DEFVARINFO"); break;

            case "ALTERVALUES": AlterValues(c); break;
            case "NEWTABLE":
            {
                int rows = Scope.Integer(c.Take("Rows") ?? "10");
                var table = new EesParametricTable { Name = Scope.Text(c.Need(0, "the name of a table")) };
                if (_session.Document.ParametricTables.Any(t => t.Name.Equals(table.Name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException($"There is a Parametric table '{table.Name}' already.");
                table.Columns.AddRange(c.Arguments.Skip(1).SelectMany(Scope.Names));
                ParametricEdit.InsertRows(table, 0, rows);
                _session.Document.ParametricTables.Add(table);
                break;
            }
            case "STOREPARAMETRIC":
                _session.StoreParametric(_session.Parametric(c.Need(0, "the name of a table")), Scope.Text(c.Need(1, "the name of a file")));
                break;
            case "RETRIEVEPARAMETRIC":
            {
                var table = _session.RetrieveParametric(Existing(Scope.Text(c.Need(0, "the name of a file"))));
                Write($"  table '{table.Name}': {table.Rows.Count} runs, {table.Columns.Count} variables");
                break;
            }
            case "DELETEPARAMETRIC": _session.Document.ParametricTables.Remove(_session.Parametric(c.Need(0, "the name of a table"))); break;
            case "INSERTPARAMETRICRUNS" or "INSERTPARAMETRICROWS" or "DELETEPARAMETRICRUNS" or "DELETEPARAMETRICROWS":
            {
                var table = _session.Parametric(c.Need(0, "the name of a table"));
                int at = Scope.Integer(c.Need(1, "a run")), count = c.Arguments.Count > 2 ? Scope.Integer(c.Arguments[2]) : 1;
                if (first.StartsWith("DELETE")) ParametricEdit.DeleteRows(table, at, count);
                else if (count < 0) ParametricEdit.DeleteRows(table, at + 1, -count);
                else ParametricEdit.InsertRows(table, at, count);
                if (table.Rows.Count == 0) _session.Document.ParametricTables.Remove(table);
                break;
            }
            case "NEWLOOKUP":
            {
                int rows = Scope.Integer(c.Take("Rows") ?? "10"), columns = Scope.Integer(c.Take("Cols") ?? "2");
                var table = new LookupTable(Scope.Text(c.Need(0, "the name of a table")), Enumerable.Range(1, columns).Select(i => $"Column{i}"));
                TableEdit.InsertRows(table, 0, rows);
                _session.Tables.AddTable(table);
                break;
            }
            case "OPENLOOKUP":
            {
                string path = Existing(Scope.Text(c.Need(0, "the name of a file")));
                if (c.Has("Format")) throw new NotSupportedException("Reading a Lookup file with a format file is not supported.");
                var table = LookupTableStore.LoadFile(path);
                _session.Tables.AddTable(table);
                if (c.Arguments.Count > 1) _session.Assign(c.Arguments[1], new(double.NaN, table.Name));
                Write($"  table '{table.Name}': {table.Rows.Count} rows, {table.Columns.Count} columns");
                break;
            }
            case "DELETELOOKUP": _session.Tables.RemoveTable(_session.Lookup(c.Need(0, "the name of a table")).Name); break;
            case "CLEARLOOKUPCOLUMN" or "DELETELOOKUPCOLUMN" or "DELETELOOKUPCOL":
            {
                var table = _session.Lookup(c.Need(0, "the name of a table"));
                int column = TableEdit.NeedColumn(table, ColumnWord(c.Need(1, "a column")));
                if (first.StartsWith("CLEAR")) TableEdit.Clear(table, c.Arguments.Count > 2 ? Scope.Integer(c.Arguments[2]) : 1, column + 1, c.Arguments.Count > 3 ? Scope.Integer(c.Arguments[3]) : table.Rows.Count, column + 1);
                else if (table.Columns.Count == 1) _session.Tables.RemoveTable(table.Name);
                else TableEdit.DeleteColumn(table, column);
                break;
            }
            case "INSERTLOOKUPROWS" or "DELETELOOKUPROWS":
            {
                var table = _session.Lookup(c.Need(0, "the name of a table"));
                int at = Scope.Integer(c.Need(1, "a row")), count = c.Arguments.Count > 2 ? Scope.Integer(c.Arguments[2]) : 1;
                if (first.StartsWith("DELETE")) TableEdit.DeleteRows(table, at, count);
                else if (count < 0) TableEdit.DeleteRows(table, at + 1, -count);
                else TableEdit.InsertRows(table, at, count);
                if (table.Rows.Count == 0) _session.Tables.RemoveTable(table.Name);
                break;
            }
            case "INSERTLOOKUPCOLUMN" or "INSERTLOOKUPCOL":
            {
                var table = _session.Lookup(c.Need(0, "the name of a table"));
                var (heading, unit) = c.Arguments.Count > 2 ? TableEdit.Heading(Scope.Text(c.Arguments[2])) : ($"Column{table.Columns.Count + 1}", "");
                TableEdit.InsertColumn(table, Scope.Integer(c.Need(1, "the number of a column")), heading, unit);
                break;
            }
            case "LOOKUPCOLINFO":
            {
                var table = _session.Lookup(c.Need(0, "the name of a table"));
                int column = TableEdit.NeedColumn(table, ColumnWord(c.Need(1, "a column")));
                var (heading, unit) = TableEdit.Heading(Scope.Text(c.Need(2, "a name")));
                table.Columns[column] = heading;
                TableEdit.SetUnit(table, column, unit);
                break;
            }

            case "CLEARCLIPBOARD": _session.Clipboard.Text = ""; break;
            case "COPY": Copy(c); break;
            case "PASTE": Paste(c); break;

            case "NEWPLOT" or "OVERLAYPLOT": Curve(c, first == "NEWPLOT"); break;
            case "NEWCONTOURPLOT": Contours(c); break;
            case "PROPPLOT": PropertyPlot(c); break;
            case "MODIFYAXIS": ModifyAxis(c); break;
            case "MODIFYPLOT": _session.Plot(c.Take("Name") ?? c.Need(0, "the name of a plot")); Skip("the size and grid colour of a plot follow the window"); break;
            case "ADDPLOTTEXT": AddText(c); break;
            case "DELETEPLOT":
                // Macros delete a plot before they make it again; the first time there is none.
                try { _session.Plots.Remove(_session.Plot(c.Need(0, "the name of a plot"))); }
                catch (KeyNotFoundException) { Skip("there is no such plot"); }
                break;
            case "RENAMEPLOT": _session.Plot(c.Need(0, "the name of a plot")).Name = Scope.Text(c.Need(1, "a new name")); break;
            case "DUPLICATEPLOT": _session.Plots.Add(_session.Plot(c.Need(0, "the name of a plot")).Copy(Scope.Text(c.Need(1, "a name for the copy")))); break;
            case "UPDATEPLOT": foreach (var plot in c.Arguments.Count > 0 ? new[] { _session.Plot(c.Arguments[0]) } : _session.Plots.ToArray()) plot.Update(); break;

            case "PAUSE": Wait(Scope.Number(line[5..])); break;
            case "DELAY": Wait(Scope.Number(line[5..]) / 1e6); break;
            case "MESSAGEDIALOG": Dialog(line); break;
            case "LOG":
            {
                string rest = line[3..].Trim();
                if (rest.Equals("ON", StringComparison.OrdinalIgnoreCase)) _logging = true;
                else if (rest.Equals("OFF", StringComparison.OrdinalIgnoreCase)) _logging = false;
                else Write(Scope.Text(rest));
                break;
            }
            case "LOGFILENAME": _logFile = line[11..].Trim().Trim('\'') is { Length: > 0 } log ? log : null; break;
            case "SHOWWINDOW" or "SHOW":
                Shown(true);
                ShowWindow?.Invoke(string.Join(' ', c.Arguments.Select((a, i) => i == 0 ? a : Scope.Text(a)))); break;
            case "HIDEWINDOW" or "HIDE": Shown(false); break;
            case "BEEP" or "TABSTOPS": break;
            case "PRINTSETUP":
                _session.Printing = new(c.Take("Printer") is { } printer ? Scope.Text(printer) : _session.Printing.Printer,
                    c.Take("Orientation") is { } way ? way.StartsWith("L", StringComparison.OrdinalIgnoreCase) : _session.Printing.Landscape,
                    c.Take("Copies") is { } copies ? Math.Clamp(Scope.Integer(copies), 1, 99) : _session.Printing.Copies);
                break;
            case "PRINT": Write("  " + _session.Print(c.Arguments)); break;
            case "CHECKBOX" or "RADIOBUTTON": Control(c, first == "CHECKBOX"); break;
            case "LOADLIB": Environment.SetEnvironmentVariable("LSE_USERLIB_DIR", ModelFiles.Resolve(FileName(line, "LOADLIB"), _session.Folder)); break;
            default: throw new NotSupportedException($"'{(first.Length > 0 ? line.Split(' ', '(')[0] : line)}' is not a macro command.");
        }
        _session.Changed();

        // The controls of a Diagram count only while its window is open.
        void Shown(bool shown) { if (c.Arguments.Count > 0 && c.Arguments[0].StartsWith("DIAG", StringComparison.OrdinalIgnoreCase) && _session.Document.Diagram is { } diagram) diagram.IsShown = shown; }
    }

    private string Existing(string file)
    {
        if (file.StartsWith('?')) throw new NotSupportedException("A file name that is asked for with ? is not supported; write the name of the file.");
        string path = ModelFiles.Resolve(file, _session.Folder);
        return File.Exists(path) ? path : throw new FileNotFoundException($"There is no file '{path}'.");
    }

    private void Wait(double seconds)
    {
        if (seconds > 0) _session.Cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Min(seconds, 3600)));
        _session.Cancellation.ThrowIfCancellationRequested();
    }

    private void Start(string command)
    {
        command = Scope.Text(command);
        NeedProgram(command);
        var m = Regex.Match(command, "^\\s*(?:\"([^\"]+)\"|(\\S+))\\s*(.*)$");
        string program = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        using var process = Process.Start(new ProcessStartInfo(program, m.Groups[3].Value) { UseShellExecute = true, WorkingDirectory = _session.Folder });
        Write($"  started {program}");
    }

    private void NeedProgram(string what)
    {
        if (_session.MayRunPrograms || _session.Ask?.Invoke(new[] { "Start it", "Stop the macro" }, $"The macro wants to start another program:\n\n{what}") == 1) return;
        throw new UnauthorizedAccessException("Starting other programs was not allowed. The option --allow-run of lse macro allows it.");
    }

    // ------------------------------------------------------------------ MATLAB language and serial ports

    private void Matlab(string line, string command)
    {
        int bracket = command.IndexOf('(');
        switch (bracket < 0 ? command : command[..bracket])
        {
            case "OPEN":
                if (_session.Octave is { IsOpen: true }) return;
                NeedProgram("OctaLab or GNU Octave, for the MATLAB commands of the macro");
                _session.Octave?.Dispose();
                _session.Octave = null;
                _session.Octave = OctaveSession.Open(_session.Folder, _session.Cancellation);
                Write($"  {_session.Octave.Name} is open");
                break;
            case "EXECUTE":
                if (_session.Octave == null) throw new InvalidOperationException("MATLAB.Open comes before MATLAB.Execute.");
                foreach (string shown in _session.Octave.Execute(Scope.Text(Inside(line)), _session.Cancellation).Split('\n')) Write("  " + shown);
                break;
            case "QUIT" or "CLOSE": _session.Octave?.Dispose(); _session.Octave = null; break;
            default: throw new NotSupportedException($"MATLAB.{command} is not a command.");
        }
    }

    private void Serial(CommandText c, string command)
    {
        if (command == "OPEN")
        {
            string name = Scope.Text(c.Take("Port") ?? c.Need(0, "the name of a port, as in Port=COM1"));
            int Whole(string key, int usual) => c.Take(key) is { } word ? Scope.Integer(word) : usual;
            _session.CloseSerial(name);
            _session.SerialLines[name] = new SerialLine(name, Whole("Baud", 9600), c.Take("Parity") is { Length: > 0 } parity ? Scope.Text(parity)[0] : 'n',
                c.Take("Stop") is { } stop ? Scope.Number(stop) : 1, Whole("BufferSize", 1024), Whole("TimeOut", 1000));
            return;
        }
        string port = Scope.Text(c.Need(0, "the name of a port"));
        if (command == "CLOSE") { _session.CloseSerial(port); return; }
        var line = _session.SerialLines.GetValueOrDefault(port) ?? throw new InvalidOperationException($"The serial port {port} is not open; use Serial.Open first.");
        string Variable() => Scope.Element(c.Need(1, "the name of a variable"));
        switch (command)
        {
            case "READCHAR": _session.Assign(Variable(), new(double.NaN, line.ReadChar())); break;
            case "READSTRING": _session.Assign(Variable(), new(double.NaN, line.ReadLine())); break;
            case "READNUMBER": _session.Assign(Variable(), new(line.ReadNumber())); break;
            case "READTOLOOKUP":
                var table = _session.Lookup(c.Need(1, "the name of a Lookup table"));
                int row = Scope.Integer(c.Need(2, "a row"));
                if (row is < 1 or > 1_000_000) throw new ArgumentException($"Table '{table.Name}' cannot have a row {row}.");
                double value = line.ReadNumber();
                string column = ColumnWord(c.Need(3, "a column"));
                if (int.TryParse(column, out int number) && number > table.Columns.Count) break; // as in EES
                while (table.Rows.Count < row) table.Rows.Add(Enumerable.Repeat(double.NaN, table.Columns.Count).ToArray());
                TableEdit.Set(table, row, TableEdit.NeedColumn(table, column), new(value));
                _session.Changed();
                break;
            case "WRITECHAR": line.Write(Scope.Text(c.Need(1, "a text"))); break;
            case "WRITESTRING": line.Write(Scope.Text(c.Need(1, "a text")) + "\r\n"); break;
            case "WRITENUMBER": line.Write(Scope.Number(c.Need(1, "a number")).ToString("R", CultureInfo.InvariantCulture) + "\r\n"); break;
            default: throw new NotSupportedException($"Serial.{command} is not a command.");
        }
    }

    private void VariableInfo(CommandText c, bool byLetter)
    {
        double? Number(string key) => c.Take(key) is { } word ? Scope.Number(word) : null;
        double? guess = Number("Guess"), lower = Number("Lower"), upper = Number("Upper");
        string? units = c.Take("Units") is { } u ? Scope.Text(u) : null, display = c.Take("Display");
        string name = c.Need(0, "the name of a variable");
        var names = !byLetter ? new List<string> { Scope.Element(name) }
            : _session.Document.Variables.Select(v => v.Name).Concat(_session.Solution?.Store?.GetAllVariableNames() ?? Array.Empty<string>()).Where(v => v.StartsWith(name, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (string variable in names) _session.SetVariableInfo(variable, guess, lower, upper, units, display);
    }

    private void AlterValues(CommandText c)
    {
        var table = _session.Parametric(c.Need(0, "the name of a table"));
        string variable = c.Need(1, "the name of a variable");
        int column = ParametricEdit.ColumnOf(table, ModelScope.IsTextExpression(variable) ? Scope.Text(variable) : variable);
        var (first, last) = c.Take("Rows") is { } rows ? Scope.Range(rows) : (1, table.Rows.Count);
        if (c.TakeWord("Clear")) { for (int r = first; r <= last; r++) ParametricEdit.Set(table, r, column, DataCell.Empty); return; }
        double value = Scope.Number(c.Take("First") ?? throw new FormatException("AlterValues needs First=."));
        double? end = c.Take("Last") is { } l ? Scope.Number(l) : null, step = c.Take("Inc") is { } i ? Scope.Number(i) : null, factor = c.Take("Mult") is { } m ? Scope.Number(m) : null;
        for (int r = first; r <= last; r++)
        {
            int k = r - first;
            double v = factor is { } f ? value * Math.Pow(f, k) : step is { } s ? value + k * s : end is { } e && last > first ? value + (e - value) * k / (last - first) : value;
            ParametricEdit.Set(table, r, column, new DataCell(v));
        }
    }

    private void Optimize(CommandText c, string command)
    {
        var algorithm = (c.Take("Method") ?? "").ToUpperInvariant() switch
        {
            "" => OptimizationAlgorithm.Auto,
            var m when m.StartsWith("GOLD") => OptimizationAlgorithm.GoldenSection,
            var m when m.StartsWith("QUAD") => OptimizationAlgorithm.Quadratic,
            var m when m.StartsWith("DIR") => OptimizationAlgorithm.Direct,
            var m when m.StartsWith("VAR") => OptimizationAlgorithm.VariableMetricBfgs,
            var m when m.StartsWith("GEN") => OptimizationAlgorithm.Genetic,
            var m when m.StartsWith("NELD") => OptimizationAlgorithm.NelderMead,
            var m => throw new FormatException($"'{m}' is not a method. They are Golden, Quadratic, Direct, Variable, Genetic and Nelder.")
        };
        string? tableName = c.Take("Table"), rows = c.Take("Rows");
        string objective = c.Need(0, "the variable to optimize");
        var limits = c.Arguments.Skip(1).Select(v => { var (lower, upper) = _session.LimitsOf(v); return (v, lower, upper); }).ToList();
        if (limits.Count == 0) throw new FormatException($"{c.Name} needs at least one variable to change.");
        var spec = new OptimizationSpec(objective, limits, command.StartsWith("MAX"), algorithm);
        if (command.EndsWith("TABLE"))
        {
            var (first, last) = rows != null ? Scope.Range(rows) : (1, int.MaxValue);
            var result = _session.OptimizeTable(_session.Parametric(tableName ?? "1"), spec, first, last);
            Write($"  {result.ConvergedRuns} runs optimized");
            if (result.Failures.Count > 0) throw new InvalidOperationException(result.Failures.First().Value);
            return;
        }
        var best = _session.Optimize(spec);
        Write($"  {objective} = {ModelFiles.Number(best.OptimalObjective)} at {string.Join(", ", best.OptimalDecisionVariables.Select(v => $"{v.Key} = {ModelFiles.Number(v.Value)}"))}");
    }

    private void Uncertainty(CommandText c, string command)
    {
        string? rows = c.Take("Rows");
        var table = command.EndsWith("TABLE") ? _session.Parametric(c.Need(0, "the name of a table")) : null;
        var targets = new List<string>();
        var inputs = new List<InputUncertainty>();
        foreach (string word in c.Arguments.Skip(table == null ? 0 : 1))
        {
            string[] sides = word.Split('=', 2);
            if (sides.Length == 1) { targets.Add(word); continue; }
            char kind = sides[1].Length > 1 ? char.ToUpperInvariant(sides[1][0]) : ' ';
            if (kind is not ('A' or 'R')) throw new FormatException($"Write the uncertainty as {sides[0]}=A0.5 (absolute) or {sides[0]}=R0.01 (relative).");
            inputs.Add(new InputUncertainty(sides[0], Scope.Number(sides[1][1..]), kind == 'R'));
        }
        if (table == null)
        {
            foreach (var u in _session.Propagate(targets, inputs)) Write($"  {u.TargetVariable} = {ModelFiles.Number(u.NominalValue)} ± {ModelFiles.Number(u.TotalUncertainty)}");
            return;
        }
        var (first, last) = rows != null ? Scope.Range(rows) : (1, int.MaxValue);
        var result = _session.PropagateTable(table, targets, inputs, first, last);
        if (result.Failures.Count > 0) throw new InvalidOperationException(result.Failures.First().Value);
    }

    // ------------------------------------------------------------------ clipboard

    /// <summary>R1 C1:R10 C4, also with text variables for the parts.</summary>
    private List<int> Places(IEnumerable<string> words, string letters) => string.Join(' ', words).Replace(':', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries).Select((w, i) =>
    {
        string place = Scope.Text(w).Trim();
        char letter = letters[i % 2];
        return place.Length > 1 && char.ToUpperInvariant(place[0]) == letter ? Scope.Integer(place[1..]) : throw new FormatException($"'{place}' is not a place such as {letters[0]}1 {letters[1]}1.");
    }).ToList();

    private void Copy(CommandText c)
    {
        string what = c.Need(0, "what to copy").ToUpperInvariant();
        var rest = c.Arguments.Skip(1).ToList();
        if (what.StartsWith("SOL")) { _session.Clipboard.Text = _session.SolutionText(); return; }
        if (what.StartsWith("EQU"))
        {
            string[] lines = _session.Document.EquationsText.Replace("\r", "").Split('\n');
            var place = Places(rest, "LC");
            if (place.Count != 4) { _session.Clipboard.Text = _session.Document.EquationsText; return; }
            var kept = Enumerable.Range(place[0], Math.Max(0, Math.Min(place[2], lines.Length) - place[0] + 1)).Select(l =>
            {
                string line = lines[l - 1];
                int from = l == place[0] ? Math.Min(place[1] - 1, line.Length) : 0, to = l == place[2] ? Math.Min(place[3], line.Length) : line.Length;
                return line[from..Math.Max(from, to)];
            });
            _session.Clipboard.Text = string.Join("\r\n", kept);
            return;
        }
        if (what.StartsWith("DIA")) { _session.Clipboard.Picture = _session.DiagramSvg(_session.DiagramWindow(rest.Count > 0 ? Scope.Text(rest[0]) : "")); return; }
        if (what.StartsWith("PLOT")) { _session.Clipboard.Picture = new SvgPlotRenderer().RenderToSvg(_session.Plot(rest.Count > 0 ? rest[0] : what.Length > 4 && what[4..].All(char.IsDigit) ? what[4..] : "1").Data); return; }
        bool named = rest.Count > 0 && !Regex.IsMatch(rest[0], @"^R\d", RegexOptions.IgnoreCase) && !(rest.Count >= 4 && rest.Count % 2 == 0 && ModelScope.IsTextExpression(rest[0]) && Regex.IsMatch(Scope.Text(rest[0]), @"^R\d+$", RegexOptions.IgnoreCase));
        string name = named ? rest[0] : "1";
        if (named) rest.RemoveAt(0);
        DataTable table = _session.Table(what[..3] switch
        {
            "ARR" => "'Arrays'", "INT" => "'Integral'", "LOO" => $"'Lookup:{_session.Lookup(name).Name}'", "PAR" => $"'Parametric:{_session.Parametric(name).Name}'",
            _ => throw new FormatException($"'{c.Arguments[0]}' cannot be copied.")
        });
        var range = Places(rest, "RC");
        if (range.Count >= 2) table = table.Part(range[0], range[1], range.Count > 2 ? range[2] : range[0], range.Count > 3 ? range[3] : range[1]);
        _session.Clipboard.Text = table.ToText('\t', c.Has("H"), quotes: false);
    }

    private void Paste(CommandText c)
    {
        if (string.IsNullOrEmpty(_session.Clipboard.Text)) throw new InvalidOperationException("The clipboard has no text.");
        var cells = ModelFiles.Grid(_session.Clipboard.Text);
        bool lookup = c.Need(0, "Lookup or Parametric").StartsWith("LOOK", StringComparison.OrdinalIgnoreCase);
        var place = Places(c.Arguments.Skip(2), "RC");
        int row = place.Count > 0 ? place[0] : 1, column = place.Count > 1 ? place[1] : 1;
        void Fill(int rows, int columns, Action<int, int, DataCell> set)
        {
            for (int r = 0; r < cells.Count && row + r <= rows; r++)
                for (int k = 0; k < cells[r].Length && column + k <= columns; k++) set(row + r, column + k - 1, cells[r][k]);
        }
        if (lookup)
        {
            var table = _session.Lookup(c.Need(1, "the name of a table"));
            if (c.Has("A")) TableEdit.InsertRows(table, table.Rows.Count, row + cells.Count - 1 - table.Rows.Count);
            Fill(table.Rows.Count, table.Columns.Count, (r, k, cell) => TableEdit.Set(table, r, k, cell));
        }
        else
        {
            var table = _session.Parametric(c.Need(1, "the name of a table"));
            if (c.Has("A") && row + cells.Count - 1 > table.Rows.Count) ParametricEdit.InsertRows(table, table.Rows.Count, row + cells.Count - 1 - table.Rows.Count);
            Fill(table.Rows.Count, table.Columns.Count, (r, k, cell) => ParametricEdit.Set(table, r, k, cell));
        }
    }

    // ------------------------------------------------------------------ plots

    private string NewName(string? word)
    {
        string name = word != null ? Scope.Text(word) : $"Plot {_session.Plots.Count + 1}";
        for (int i = 2; _session.Plots.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++) name = $"{(word != null ? Scope.Text(word) : "Plot")} {i}";
        return name;
    }

    private int ColorOf(string? word) => word == null ? 0 : word.All(char.IsDigit) ? int.Parse(word, CultureInfo.InvariantCulture) : ModelScope.IsTextExpression(word) ? SessionPlot.ColorCode(Scope.Text(word)) : Scope.Store.HasVariable(word) ? Scope.Integer(word) : SessionPlot.ColorCode(word);

    private static int Column(DataTable table, string name) => table.IndexOf(name) is >= 0 and var i ? i : throw new KeyNotFoundException($"Table '{table.Name}' has no column '{name}'.");

    private void Curve(CommandText c, bool isNew)
    {
        string? name = c.Take("Name");
        DataTable table = _session.Table(c.Take("Table") ?? throw new FormatException($"{c.Name} needs Table=."));
        string x = c.Take("X") ?? throw new FormatException($"{c.Name} needs X=."), y = c.Take("Y") ?? throw new FormatException($"{c.Name} needs Y=.");
        x = ModelScope.IsTextExpression(x) && !x.Contains('[') ? Scope.Text(x) : x;
        y = ModelScope.IsTextExpression(y) && !y.Contains('[') ? Scope.Text(y) : y;
        int cx = Column(table, x), cy = Column(table, y);
        var (first, last) = c.Take("Rows") is { } rows ? Scope.Range(rows) : (1, table.Rows.Count);
        int Code(string key, int otherwise) => c.Take(key) is { } word ? Scope.Integer(word) : otherwise;
        int symbol = Code("Symbol", 0);
        var curve = new EesPlotCurve { Source = table.Kind, TableName = table.Name, FirstRow = Math.Max(1, first), LastRow = Math.Min(last, table.Rows.Count), XName = x, YName = y, Line = Code("Line", symbol > 0 ? 0 : 1), Symbol = symbol, SymbolSize = Code("SymbolSize", 8), Color = ColorOf(c.Take("Color")), OnRightAxis = c.TakeWord("Right") };
        bool legend = c.TakeWord("Legend"), labels = c.TakeWord("PointLabels");
        var part = table.Rows.Skip(Math.Max(1, first) - 1).Take(last - Math.Max(1, first) + 1).ToList();
        double[] xs = part.Select(r => r[cx].Number).ToArray(), ys = part.Select(r => r[cy].Number).ToArray();
        if (!xs.Zip(ys).Any(p => double.IsFinite(p.First + p.Second))) throw new InvalidOperationException($"Columns {x} and {y} of table '{table.Name}' hold no points in rows {first}..{last}. Solve the table first.");
        string Heading(int column) => table.Columns[column].Unit is { Length: > 0 } unit ? $"{table.Columns[column].Name} [{unit}]" : table.Columns[column].Name;

        void Add(PlotData plot)
        {
            var series = EesPlot.SeriesOf(curve, xs, ys);
            plot.Series.Add(series);
            if (legend) plot.Settings.ShowLegend = true;
            if (curve.OnRightAxis && plot.Settings.RightAxis == null && plot.Settings.YAxis == null && plot.Settings.YMin == null)
                plot.Settings.RightAxis = PlotScene.AxisFor(null, null, null, false, false, ys) with { Label = Heading(cy) };
        }
        if (isNew)
        {
            _session.Plots.Add(new SessionPlot(NewName(name), () => new PlotData { Settings = { XLabel = Heading(cx), YLabel = Heading(cy), ShowGrid = false, ShowLegend = false } }));
            _session.Plots[^1].Change(Add);
        }
        else _session.Plot(name ?? c.Need(0, "the name of a plot")).Change(Add);
        if (labels) Skip("numbers beside the points are not drawn");
    }

    private void Contours(CommandText c)
    {
        DataTable table = _session.Table(c.Take("Table") ?? throw new FormatException("NewContourPlot needs Table=."));
        string[] names = { "X", "Y", "Z" };
        int[] at = names.Select(n =>
        {
            string column = c.Take(n) ?? throw new FormatException($"NewContourPlot needs {n}=.");
            return Column(table, ModelScope.IsTextExpression(column) && !column.Contains('[') ? Scope.Text(column) : column);
        }).ToArray();
        string type = c.Take("Type") ?? "Isometric";
        double? Number(string key) => c.Take(key) is { } word ? Scope.Number(word) : null;
        (double, double)? Limits(string axis) => Number(axis + "MIN") is { } low && Number(axis + "MAX") is { } high ? (low, high) : null;
        int resolution = (int)(Number("Resolution") ?? 40);
        var grid = ScatteredGrid.Fit(table.Rows.Select(r => (r[at[0]].Number, r[at[1]].Number, r[at[2]].Number)).ToList(), resolution, Limits("X"), Limits("Y"));
        if (Number("ZMIN") is { } zMin) grid = grid with { ZMin = zMin };
        if (Number("ZMAX") is { } zMax) grid = grid with { ZMax = zMax };
        if (Number("ZINT") is { } zStep) grid = grid with { ZStep = zStep };
        // Isometric lines are drawn over bands of colour, which name the levels.
        grid = grid with { Banded = !type.StartsWith("GRAD", StringComparison.OrdinalIgnoreCase), Name = table.Columns[at[2]].Name };
        string Heading(int i) => table.Columns[at[i]].Unit is { Length: > 0 } unit ? $"{table.Columns[at[i]].Name} [{unit}]" : table.Columns[at[i]].Name;
        _session.Plots.Add(new SessionPlot(NewName(c.Take("Name")), () => new PlotData { Grid = grid, Settings = { Title = Heading(2), XLabel = Heading(0), YLabel = Heading(1), ShowGrid = false } }));
    }

    private void PropertyPlot(CommandText c)
    {
        string fluid = Scope.Text(c.Need(0, "the name of a fluid")), type = c.Need(1, "a type such as TS");
        bool quality = c.TakeWord("DoQLines"), mollier = c.TakeWord("Mollier");
        double? pressure = c.Take("P") is { } p ? Scope.Number(p) : null;
        int next = 2;
        double[] Values()
        {
            if (next >= c.Arguments.Count) return Array.Empty<double>();
            int count = Scope.Integer(c.Arguments[next++]);
            return Enumerable.Range(0, count).Select(_ => Scope.Number(c.Need(next++, $"{count} values after the number of lines"))).ToArray();
        }
        double[] first = Values(), second = Values();
        var units = Scope.Store.UnitSystem;
        bool air = type.StartsWith("PSY", StringComparison.OrdinalIgnoreCase);
        var plot = air ? PropertyChart.Psychrometric(first, second, pressure, mollier, units) : PropertyChart.Create(fluid, type, first, second, quality, units);
        _session.Plots.Add(new SessionPlot(NewName(air ? "'AirH2O'" : $"'{PropertyChart.TitleOf(type)}: {fluid}'"), () => Copied(plot)));
    }

    /// <summary>A plot that can be changed without changing this one.</summary>
    private static PlotData Copied(PlotData plot)
    {
        var s = plot.Settings;
        var copy = new PlotData { Settings = { Title = s.Title, XLabel = s.XLabel, YLabel = s.YLabel, ShowGrid = s.ShowGrid, ShowLegend = s.ShowLegend, LogX = s.LogX, LogY = s.LogY, XMin = s.XMin, XMax = s.XMax, YMin = s.YMin, YMax = s.YMax } };
        copy.Series.AddRange(plot.Series);
        copy.Texts.AddRange(plot.Texts);
        return copy;
    }

    private void ModifyAxis(CommandText c)
    {
        var plot = _session.Plot(c.Take("Name") ?? "0");
        string axis = c.Need(0, "X, Y or Y2").ToUpperInvariant();
        double? Number(string key) => c.Take(key) is { } word ? Scope.Number(word) : null;
        double? min = Number("Min"), max = Number("Max"), step = Number("Int");
        bool linear = c.TakeWord("Linear"), log = c.TakeWord("Log");
        string? grids = c.Take("Grids"), size = c.Take("Size");
        int? digits = size != null ? Scope.Integer(size) : null;
        plot.Change(data =>
        {
            var s = data.Settings;
            PlotAxis? old = axis switch { "X" => s.XAxis, "Y" => s.YAxis, "Y2" => s.RightAxis, _ => throw new FormatException($"'{axis}' is not an axis. They are X, Y and Y2.") };
            bool x = axis == "X", isLog = log || !linear && (old?.IsLog ?? (x ? s.LogX : axis == "Y" && s.LogY));
            var values = data.Series.Where(q => axis != "Y2" || q.OnRightAxis).SelectMany(q => x ? q.XValues : q.YValues);
            old ??= PlotScene.AxisFor(null, x ? s.XMin : axis == "Y" ? s.YMin : null, x ? s.XMax : axis == "Y" ? s.YMax : null, isLog, s.ShowGrid, values);
            PlotAxis changed = old with { Min = min ?? old.Min, Max = max ?? old.Max, Step = step ?? (min == null && max == null ? old.Step : 0), IsLog = isLog, Grid = grids == null ? old.Grid : grids.Equals("on", StringComparison.OrdinalIgnoreCase) };
            if (!changed.IsUsable) throw new InvalidOperationException($"{ModelFiles.Number(changed.Min)} to {ModelFiles.Number(changed.Max)} are no limits for {(isLog ? "a logarithmic" : "an")} axis.");
            if (x) s.XAxis = changed; else if (axis == "Y") s.YAxis = changed; else s.RightAxis = changed;
            if (digits is { } d) s.NumberSize = d;
        });
    }

    private void AddText(CommandText c)
    {
        var plot = _session.Plot(c.Need(0, "the name of a plot"));
        var at = (Scope.Number(c.Need(1, "a place")), Scope.Number(c.Need(2, "a place")));
        string text = Scope.Text(c.Need(3, "a text")), style = c.Arguments.Count > 5 ? c.Arguments[5].ToUpperInvariant() : "PLAIN";
        if (style.Contains("BOLD")) text = "\\b" + text;
        if (style.Contains("ITALIC")) text = "\\i" + text;
        int size = c.Arguments.Count > 4 ? Scope.Integer(c.Arguments[4]) : 12, color = ColorOf(c.Arguments.Count > 6 ? c.Arguments[6] : null);
        plot.Change(data => data.Texts.Add(new PlotText { Text = text, Within = at, Size = size, Color = EesPlot.Colors[Math.Clamp(color, 0, 15)] }));
    }

    // ------------------------------------------------------------------ Excel and Word files

    private void Excel(string line, string command)
    {
        List<string> given = ModelScope.Split(Inside(line));
        string Argument(int i) => i < given.Count && given[i].Length > 0 ? Scope.Text(given[i]) : throw new FormatException($"EXCEL.{command} needs {(i == 0 ? "a value" : "a second value")} between brackets.");
        Workbook Book() => _workbook ?? throw new InvalidOperationException("No workbook is open; use EXCEL.FileOpen or EXCEL.FileNew first.");
        switch (command)
        {
            case "FILENEW": _workbook = new Workbook(); break;
            case "FILEOPEN" or "OPEN": _workbook = new Workbook(Existing(Argument(0))); break;
            case "FILESAVEAS" or "SAVEAS":
            {
                string path = ModelFiles.Resolve(Argument(0), _session.Folder);
                if (!Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Workbooks are saved as .xlsx.");
                NeedPermission(path);
                Book().Save(path);
                _session.Messages.Add($"Wrote {path}");
                break;
            }
            case "CELL":
            {
                var (row, column) = Workbook.CellAt(Argument(0));
                if (given.Count < 2) throw new FormatException("EXCEL.Cell needs a cell and a value.");
                Book()[row, column] = Scope.Value(given[1]);
                break;
            }
            case "RANGE": Book().Selection = Workbook.Range(Argument(0)); break;
            case "COPY": _session.Clipboard.Text = Book().Copy(Workbook.Range(Argument(0))); break;
            case "PASTE": Book().Paste(_session.Clipboard.Text ?? throw new InvalidOperationException("The clipboard has no text.")); break;
            case "SHEET": Book().Select(Argument(0)); break;
            case "SHOW" or "HIDE": break;
            case "QUIT": _workbook = null; break;
            default: throw new NotSupportedException($"'EXCEL.{command}' is not a macro command.");
        }
    }

    private void Word(string line, string command)
    {
        string Argument() => Inside(line) is { Length: > 0 } given ? Scope.Text(given) : throw new FormatException($"WORD.{command} needs a value between brackets.");
        WordDocument Text() => _word ?? throw new InvalidOperationException("No document is open; use WORD.FileOpen or WORD.FileNew first.");
        switch (command)
        {
            case "FILENEW": _word = new WordDocument(); break;
            case "FILEOPEN" or "OPEN": _word = new WordDocument(Existing(Argument())); break;
            case "FILESAVEAS" or "SAVEAS":
            {
                string path = ModelFiles.Resolve(Argument(), _session.Folder);
                if (!Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Documents are saved as .docx.");
                NeedPermission(path);
                Text().Save(path);
                _session.Messages.Add($"Wrote {path}");
                break;
            }
            case "INSERT": Text().Insert(Argument()); break;
            case "PASTE": Text().Insert(_session.Clipboard.Text ?? throw new InvalidOperationException("The clipboard has no text.")); break;
            case "PASTESPECIAL" when Inside(line).Trim().Trim('\'').Equals("TEXT", StringComparison.OrdinalIgnoreCase): Text().Insert(_session.Clipboard.Text ?? ""); break;
            case "PASTESPECIAL": throw new NotSupportedException("Only TEXT can be pasted into a Word document.");
            case "SHOW" or "HIDE": break;
            case "QUIT": _word = null; break;
            default: throw new NotSupportedException($"'WORD.{command}' is not a macro command.");
        }
    }
}
