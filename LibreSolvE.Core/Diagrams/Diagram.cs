using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Diagrams;

public enum DiagramKind
{
    Text, Input, Output, CalculateButton, PlotButton, SaveButton, LoadButton, PrintButton, HelpButton, LinkButton, Movie,
    Line, Box, Ellipse, Picture, FormattedText, CheckBox, RadioGroup, Polygon, Group
}

/// <summary>What a Calculate button does.</summary>
public enum CalculateAction { Solve, SolveTable, MinMax, MinMaxTable, Uncertainty, UncertaintyTable, Update, Reset, Animation }

public enum LinkTarget { Program = 1, EesFile = 2, Distributable = 3, ChildWindow = 4, Macro = 5, LookupFile = 6 }

public readonly record struct DiagramRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public bool Contains(double x, double y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
}

/// <summary>The main Diagram window (number 0) or a child window.</summary>
public sealed class DiagramWindow
{
    public int Number { get; init; }
    public string Name { get; init; } = "";
    /// <summary>The window that a click on the home button leads to first.</summary>
    public int Parent { get; init; }
    /// <summary>The area of the parent that opens this window.</summary>
    public DiagramRect HotArea { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    /// <summary>A Windows metafile behind everything else.</summary>
    internal byte[]? Background { get; init; }
    internal DiagramRect BackgroundPlace { get; init; }
}

/// <summary>
/// One thing on a Diagram window. It keeps the record of the .EES file, so whatever LibreSolvE does not know stays as it is.
/// </summary>
public sealed class DiagramItem
{
    internal EesSections.DiagramText? Text { get; init; }
    internal EesSections.Shape? Shape { get; init; }
    /// <summary>The variables that the record names by number: where the number stands, and the name.</summary>
    internal Dictionary<int, string> References { get; } = new();
    internal byte[] Record => Text?.Record ?? Shape!.Record;

    public DiagramKind Kind { get; internal init; }
    /// <summary>The name its settings have in the equations: Name.left, Name.hide ...</summary>
    public string? Name { get; set; }
    /// <summary>The variable that is entered or shown, or that holds the text.</summary>
    public string? Variable { get; internal set; }
    public IReadOnlyList<DiagramItem> Parts { get; internal init; } = Array.Empty<DiagramItem>();
    public string VariableUnits { get; internal set; } = "";
    /// <summary>How EES shows the value: 3 automatically, 1 with fixed decimals, 2 as a power of ten; then the number of figures.</summary>
    internal (byte Style, byte Digits) Format = (3, 3);
    public (double Low, double High) Limits { get; internal set; } = (double.NegativeInfinity, double.PositiveInfinity);

    internal int I16(int at) => BinaryPrimitives.ReadInt16LittleEndian(Record.AsSpan(at));
    internal int I32(int at) => BinaryPrimitives.ReadInt32LittleEndian(Record.AsSpan(at));
    internal void Put16(int at, double value) => BinaryPrimitives.WriteInt16LittleEndian(Record.AsSpan(at), (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue));
    internal void Put32(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(Record.AsSpan(at), value);

    public int Window => Text != null ? I16(0x3D) : I16(0x39);
    public bool IsButton => Kind is >= DiagramKind.CalculateButton and <= DiagramKind.LinkButton;

    /// <summary>The rectangle. Right and bottom of a text may be unknown (9999); its size is then 0. Those of a line are its ends.</summary>
    public DiagramRect Rect
    {
        get
        {
            if (Text != null)
            {
                int l = I16(0x13), t = I16(0x15), r = I16(0x17), b = I16(0x19);
                return new(l, t, r == 9999 ? 0 : Math.Max(0, r - l), b == 9999 ? 0 : Math.Max(0, b - t));
            }
            int x = I16(5), y = I16(7), z = I16(9), u = I16(11);
            return Kind is DiagramKind.CheckBox or DiagramKind.RadioGroup ? new(x, y, z, u) : new(x, y, z - x, u - y);
        }
        internal set
        {
            if (Text != null) { Put16(0x13, value.Left); Put16(0x15, value.Top); Put16(0x17, value.Width == 0 ? 9999 : value.Right); Put16(0x19, value.Height == 0 ? 9999 : value.Bottom); return; }
            bool sized = Kind is DiagramKind.CheckBox or DiagramKind.RadioGroup;
            Put16(5, value.Left); Put16(7, value.Top); Put16(9, sized ? value.Width : value.Right); Put16(11, sized ? value.Height : value.Bottom);
        }
    }

    public bool IsHidden { get => Record[Text != null ? 0x43 : 0x52] != 0; set => Record[Text != null ? 0x43 : 0x52] = (byte)(value ? 1 : 0); }

    // ------------------------------------------------------------------ texts, inputs and buttons

    private string Raw => EesSections.TextOf(Text!.Text);
    /// <summary>What a text or button says.</summary>
    public string Caption
    {
        get => Shape != null ? (Shape.Strings is { Count: > 0 } s ? Latin(s[0]) : "") : IsButton ? Raw.Split('\x01')[0] : Raw;
        internal set { if (Text != null) Text.Text = EesSections.ToShortString(IsButton && Raw.IndexOf('\x01') is >= 0 and var i ? value + Raw[i..] : value, Record); }
    }
    /// <summary>The file or window a button works with.</summary>
    public string Argument => IsButton && Raw.IndexOf('\x01') is >= 0 and var i ? Raw[(i + 1)..].Trim() : "";
    public CalculateAction Action => (CalculateAction)Math.Clamp(I16(1), 0, 8);
    public bool AsksNothing => Record[0x31] != 0;
    public LinkTarget Target => (LinkTarget)I16(1);
    /// <summary>The plot or table a button belongs to, from 1.</summary>
    public int Number => Kind == DiagramKind.PlotButton ? I16(1) : I16(3) + 1;

    public double FontSize => Text != null ? I16(0x29) is > 0 and < 500 and var s ? s : 10 : I16(1) is > 0 and < 200 and var f ? f : 10;
    private static readonly string?[] Fonts = { null, null, "Times New Roman", "Courier New", "Symbol", "Century Schoolbook", "Bookman Old Style", null };
    internal string? FontName => Text != null && I16(0x2B) is >= 0 and < 8 and var i ? Fonts[i] : null;
    internal bool Bold => Text != null && (Record[0x2D] & 1) != 0;
    internal bool Italic => Text != null && (Record[0x2D] & 2) != 0;
    internal bool Underlined => Text != null && (Record[0x2D] & 4) != 0;
    internal bool Opaque => Record[0x31] != 0;
    internal bool Framed => Record[0x32] != 0;
    internal bool WithName => Record[0x35] != 0;
    internal bool WithUnits => Record[0x34] != 0;
    /// <summary>Width kept for the units, 0 when not known.</summary>
    internal int NameWidth => I16(0x37);
    internal int UnitsWidth => I16(0x39);
    internal uint TextColor => Text != null ? (uint)I32(0x1F) & 0xFFFFFF : (uint)I32(0x0D) & 0xFFFFFF;
    internal uint BackColor => (uint)I32(Text != null ? 0x1B : 0x11) & 0xFFFFFF;

    public bool IsBold => Bold;
    public bool IsItalic => Italic;
    public bool ShowsName => WithName;
    public bool ShowsUnits => WithUnits;
    /// <summary>The colours of the letters or lines, and of what is behind or in them, as #RRGGBB.</summary>
    public string Ink => Metafile.Color(TextColor);
    public string Paper => Metafile.Color(BackColor);
    /// <summary>Lines: 1 thin, 2 thick, 3 dotted, 4 dashed, 5 and 6 the same but thick, 7 and 8 dash-dotted. Areas: 1 thin, 2 thick, 3 dotted, 4 none, -1 raised.</summary>
    public int LineType => I16(1);
    /// <summary>0 none, 1 filled, 2 open, 4 two strokes.</summary>
    public int Arrow => Kind == DiagramKind.Line ? Record[0x35] : 0;
    public bool HasBothArrows => Kind == DiagramKind.Line && Record[0x38] == 0;
    public int Corner => Kind == DiagramKind.Box ? Math.Max(0, I16(0x3B)) : 0;
    public bool IsFilled => Text != null ? Opaque : I16(0x41) != 0;

    public bool IsText => Variable is { } v && Session.ModelScope.IsText(v);
    public bool HasChoices => Kind == DiagramKind.Input && Text!.Options.Count > 0;
    public bool IsSlider => Kind == DiagramKind.Input && !IsText && I16(3) != 0;
    /// <summary>How long the slider is; EES writes one less, and as a negative number when the slider gives whole numbers only.</summary>
    internal int SliderWidth => Math.Clamp(Math.Abs(I16(3)) + 1, 50, 200);
    public bool WholeNumbers => IsSlider && I16(3) < 0;
    public bool PicksFile => Kind == DiagramKind.Input && IsText && !HasChoices && Record[0x33] != 0 && I32(5) == 0;
    public bool TakesEquations => Kind == DiagramKind.Input && !IsText && (Record[0x16D] != 0 || Raw.Trim().Length > 0 && !IsNumber(Raw));
    internal bool ShowsPartOnly => (Record[0x2F] & 0x7F) != 0;

    /// <summary>The entries of a drop-down list as they were entered: text // statements.</summary>
    public IReadOnlyList<string> Options => Text == null ? Array.Empty<string>() : Text.Options.ConvertAll(o => EesSections.TextOf(o.Text));
    /// <summary>The entries as the list shows them.</summary>
    public IReadOnlyList<string> Choices => Kind == DiagramKind.RadioGroup
        ? Enumerable.Range(0, (Shape!.Strings!.Count - 1) / 2).Select(i => Latin(Shape.Strings[1 + 2 * i])).ToArray()
        : Options.Select(o => ShowsPartOnly ? Before(o) : o.Trim()).ToArray();

    /// <summary>The chosen entry of a list or button of a group, from 0.</summary>
    public int Choice
    {
        get => Math.Clamp(I16(3), 0, Math.Max(0, (Kind == DiagramKind.RadioGroup ? (Shape!.Strings!.Count - 1) / 2 : Text!.Options.Count) - 1));
        internal set => Put16(3, value);
    }

    public bool IsChecked { get => Kind == DiagramKind.CheckBox && Record[0x4F] != 0; internal set => Record[0x4F] = (byte)(value ? 1 : 0); }
    internal int Columns => Math.Clamp(I16(0x1B), 1, 4);

    /// <summary>What was entered: a number, an equation or a text; for a list the part before //.</summary>
    public string Entered
    {
        get
        {
            if (HasChoices) return Before(Options[Choice]);
            if (IsText) return Raw;
            return Raw.Trim().Length > 0 ? Raw.Trim() : Value.ToString("G12", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>The number that was entered. The text is what EES solves with; the number behind it can be an earlier one.</summary>
    public double Value => double.TryParse(Raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double typed) ? typed : EesBinaryCodec.ReadFloat80(Record, 9);

    internal void Enter(string text)
    {
        text = text.Trim();
        if (!IsText && IsNumber(text)) EesBinaryCodec.WriteFloat80(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture), Record, 9);
        Text!.Text = EesSections.ToShortString(text, Record);
    }

    /// <summary>The statements that this control adds to the equations as it is set now.</summary>
    public string Statements => Kind switch
    {
        DiagramKind.CheckBox => Latin(Shape!.Strings![IsChecked ? 2 : 1]),
        DiagramKind.RadioGroup when Shape!.Strings!.Count > 2 + 2 * Choice => Latin(Shape.Strings[2 + 2 * Choice]),
        DiagramKind.Input when HasChoices && Options[Choice].IndexOf("//", StringComparison.Ordinal) is >= 0 and var i => Options[Choice][(i + 2)..].Trim(),
        _ => ""
    };

    private static bool IsNumber(string text) => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    private static string Before(string option) => (option.IndexOf("//", StringComparison.Ordinal) is >= 0 and var i ? option[..i] : option).Trim();
    private static string Latin(byte[] text) => EesBinaryCodec.DecodeText(text).TrimEnd('\0');
}

/// <summary>
/// The Diagram windows of a model: texts, pictures and drawings, and the controls through which values enter and leave it.
/// </summary>
public sealed partial class Diagram
{
    private readonly EesSections _sections;
    private readonly List<DiagramItem> _items;
    public IReadOnlyList<DiagramItem> Items => _items;
    public IReadOnlyList<DiagramWindow> Windows { get; }
    /// <summary>Something was entered or moved since the file was read.</summary>
    public bool IsChanged { get => Version > 0 || _opened; private set => Version++; }
    private bool _opened;
    /// <summary>Goes up with every change, so that a program can tell whether it saved the last one.</summary>
    public int Version { get; private set; }

    /// <summary>Whether the main window is open. Only then EES uses what is entered in it.</summary>
    public bool IsShown
    {
        get => _sections.Windows.Count > 6 && _sections.Windows[6].Length > 8 && _sections.Windows[6][8] != 0;
        set { if (IsShown != value && _sections.Windows.Count > 6) { _sections.Windows[6][8] = (byte)(value ? 1 : 0); _opened = true; } }
    }

    /// <summary>The Diagram was in front when the file was saved.</summary>
    public bool IsInFront => IsShown && _sections.AfterWindows == 7;

    /// <summary>Stands behind the drawings on a plot, which no variables change.</summary>
    internal static Diagram OnPlot { get; } = new(new EesSections(), new(), Array.Empty<DiagramWindow>());

    private Diagram(EesSections sections, List<DiagramItem> items, IReadOnlyList<DiagramWindow> windows) => (_sections, _items, Windows) = (sections, items, windows);

    /// <summary>Null when there is nothing on the Diagram window of this model.</summary>
    internal static Diagram? Of(EesDocument document, bool evenEmpty = false)
    {
        if (evenEmpty) document.Sections ??= EesSections.New();
        if (document.Sections is not { } all) return null;
        var numbered = document.Variables.Where(v => v.RecordIndex >= 0).ToDictionary(v => v.RecordIndex + 1);
        EesVariableInfo? Variable(int number) => numbered.GetValueOrDefault(number);
        var items = new List<DiagramItem>();
        var windows = new List<DiagramWindow>();

        static double I(byte[] r, int at) => BinaryPrimitives.ReadInt16LittleEndian(r.AsSpan(at));
        byte[]? main = all.Windows.Count > 6 ? all.Windows[6] : null;
        windows.Add(new DiagramWindow
        {
            Name = "Diagram Window", Width = main != null ? I(main, 4) : 0, Height = main != null ? I(main, 6) : 0,
            Background = all.Background, BackgroundPlace = all.BackgroundFrame is { } f ? new(I(f, 0), I(f, 2), I(f, 4), I(f, 6)) : default
        });
        foreach (var text in all.DiagramTexts.Where(t => (short)I(t.Record, 0x3D) == -1))
        {
            int number = windows.Count;
            var geometry = all.DiagramTexts.FirstOrDefault(t => t.Record[0] == 11 && (int)I(t.Record, 0x3D) == number)?.Record;
            var picture = all.DiagramTexts.Where(t => (short)I(t.Record, 0x3D) == -2).FirstOrDefault(t => t.Picture != null && EesSections.TextOf(t.Text).EndsWith($"_{number}.WMF", StringComparison.OrdinalIgnoreCase));
            windows.Add(new DiagramWindow
            {
                Number = number, Name = EesSections.TextOf(text.Text), Parent = (int)I(text.Record, 1), HotArea = new(I(text.Record, 0x13), I(text.Record, 0x15), I(text.Record, 0x17) - I(text.Record, 0x13), I(text.Record, 0x19) - I(text.Record, 0x15)),
                Width = geometry != null ? I(geometry, 0x1F) : 0, Height = geometry != null ? I(geometry, 0x21) : 0,
                Background = picture?.Picture, BackgroundPlace = picture?.PictureFrame is { } g ? new(I(g, 0), I(g, 2), I(g, 4), I(g, 6)) : default
            });
        }

        void Refer(DiagramItem item, params int[] places)
        {
            foreach (int at in places)
                if (Variable(item.I16(at)) is { } v)
                {
                    item.References[at] = v.Name;
                    if (item.Name == null && Regex.Match(v.Name, @"^([\w#]+)\.\w+\$?(\[.*\])?$") is { Success: true } m) item.Name = m.Groups[1].Value + m.Groups[2].Value;
                }
        }

        DiagramItem? OfText(EesSections.DiagramText text)
        {
            int window = (short)I(text.Record, 0x3D);
            DiagramKind? kind = text.Record[0] switch { 0 => DiagramKind.Text, 1 => DiagramKind.Input, 2 => DiagramKind.Output, 3 => DiagramKind.CalculateButton, 4 => DiagramKind.PlotButton, 5 => DiagramKind.SaveButton, 6 => DiagramKind.HelpButton, 7 => DiagramKind.LinkButton, 8 => DiagramKind.LoadButton, 9 => DiagramKind.PrintButton, 10 => DiagramKind.Movie, _ => null };
            if (kind == null || window < 0) return null;
            var item = new DiagramItem { Text = text, Kind = kind.Value };
            if (kind is DiagramKind.Text or DiagramKind.Input or DiagramKind.Output && Variable(item.I16(1)) is { } v)
            {
                (item.Variable, item.VariableUnits, item.Format, item.References[1]) = (v.Name, v.Units, v.Format, v.Name);
                item.Limits = (v.LowerBound ?? double.NegativeInfinity, v.UpperBound ?? double.PositiveInfinity);
                if (kind == DiagramKind.Text) Refer(item, 1);
            }
            Refer(item, 0x23, 0x25, 0x27, 0x47);
            return item;
        }

        IEnumerable<DiagramItem> OfShapes(IEnumerable<EesSections.Shape> shapes)
        {
            foreach (var shape in shapes)
            {
                if (shape.Texts != null) { foreach (var text in shape.Texts) if (OfText(text) is { } t) yield return t; continue; }
                DiagramKind? kind = shape.Record[0] switch { 0 => DiagramKind.Line, 1 => DiagramKind.Box, 2 => DiagramKind.Ellipse, 3 => DiagramKind.Picture, 5 => DiagramKind.FormattedText, 7 => DiagramKind.CheckBox, 8 => DiagramKind.RadioGroup, 9 => DiagramKind.Polygon, 11 => DiagramKind.Group, _ => null };
                if (kind == null || kind is DiagramKind.CheckBox && shape.Strings is not { Count: >= 3 } || kind == DiagramKind.RadioGroup && shape.Strings is not { Count: >= 3 }) continue;
                // The program keeps an empty formatted text to make others from.
                if (kind == DiagramKind.FormattedText && (shape.Data == null || RichText.Read(EesBinaryCodec.DecodeText(shape.Data)).All(l => l.Cells == null && l.Runs.All(r => string.IsNullOrWhiteSpace(r.Text))))) continue;
                var item = new DiagramItem { Shape = shape, Kind = kind.Value, Parts = shape.Parts != null ? OfShapes(shape.Parts).ToArray() : Array.Empty<DiagramItem>() };
                Refer(item, 0x15, 0x17, 0x25, 0x27, 0x3F, 0x50, 0x53, 0x55, 0x57, 0x59);
                if (kind is not (DiagramKind.CheckBox or DiagramKind.RadioGroup)) Refer(item, 0x1B);
                yield return item;
            }
        }

        items.AddRange(OfShapes(all.DiagramShapes));
        items.AddRange(all.DiagramTexts.Select(OfText).OfType<DiagramItem>());
        bool drawn = items.Any(i => !i.IsHidden || i.Kind != DiagramKind.CalculateButton) || windows.Count > 1 || windows[0].Background != null;
        return drawn || evenEmpty ? new Diagram(all, items, windows) { _formats = document.Variables.DistinctBy(v => v.Name.ToLowerInvariant()).ToDictionary(v => v.Name.ToLowerInvariant(), v => v.Format) } : null;
    }

    /// <summary>The items in the order they are drawn, with the parts of groups.</summary>
    public IEnumerable<DiagramItem> AllItems
    {
        get
        {
            static IEnumerable<DiagramItem> With(DiagramItem item) => item.Parts.SelectMany(With).Prepend(item);
            return Items.SelectMany(With);
        }
    }

    // ------------------------------------------------------------------ what enters the equations

    /// <summary>Items that are hidden or shown by the controls as they are set now, by the name of the item.</summary>
    private Dictionary<string, bool> SetByControls()
    {
        var hidden = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in AllItems)
            foreach (Match m in HideOrShow.Matches(Expanded(item.Statements)))
            {
                bool on = m.Groups["value"].Success ? m.Groups["value"].Value.ToLowerInvariant() is "1" or "true#" or "true" : true;
                hidden[m.Groups["name"].Value + m.Groups["index"].Value.Replace(" ", "")] = m.Groups["what"].Value.Equals("hide", StringComparison.OrdinalIgnoreCase) == on;
            }
        return hidden;
    }

    private static readonly Regex HideOrShow = new(@"(?<=^|[;\r\n])\s*(?<name>[A-Za-z][\w#]*)\.(?<what>hide|show)(?<index>\s*\[[^\]]*\])?\s*(=\s*(?<value>[\w#.]+)\s*)?(?=$|[;\r\n{""])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Duplicate = new(@"\bduplicate\s+(?<index>\w+)\s*=\s*(?<from>\d+)\s*,\s*(?<to>\d+)\s*[;\r\n](?<body>.*?)\bend\b", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Expanded(string statements) => Duplicate.Replace(statements, m =>
    {
        var all = new StringBuilder();
        for (int i = int.Parse(m.Groups["from"].Value, CultureInfo.InvariantCulture); i <= int.Parse(m.Groups["to"].Value, CultureInfo.InvariantCulture) && all.Length < 100_000; i++)
            all.Append(Regex.Replace(m.Groups["body"].Value, @"(?<=\[[^\]]*)\b" + Regex.Escape(m.Groups["index"].Value) + @"\b(?=[^\[]*\])", i.ToString(CultureInfo.InvariantCulture), RegexOptions.IgnoreCase)).Append(';');
        return all.ToString();
    });

    /// <summary>Whether an item is hidden, by a control, by the variable Name.hide or by itself.</summary>
    public bool IsHidden(DiagramItem item, DiagramValues? values = null) => IsHidden(item, values, SetByControls());

    internal bool IsHidden(DiagramItem item, DiagramValues? values, IReadOnlyDictionary<string, bool> controls)
    {
        int at = item.Text != null ? 0x47 : 0x50;
        if (!Settings.IsEmpty && Own(item, "hide", at) is { } own) return own != 0;
        if (item.Name != null && controls.TryGetValue(item.Name, out bool hidden)) return hidden;
        if (values?.Setting(item, "hide", at) is { } set) return set != 0;
        return item.IsHidden;
    }

    internal IReadOnlyDictionary<string, bool> HiddenByControls => SetByControls();

    /// <summary>Name.hide and Name.show stand for equations.</summary>
    private static string AsEquations(string statements) => HideOrShow.Replace(MixedQuotes.Replace(statements, m => $"'{m.Groups[1].Value}{m.Groups[2].Value}'"), m =>
        m.Groups["value"].Success && m.Groups["what"].Value.Equals("hide", StringComparison.OrdinalIgnoreCase) ? m.Value
        : m.Value.Replace(m.Value.Trim(), $"{m.Groups["name"].Value}.hide{m.Groups["index"].Value} = {(m.Groups["what"].Value.Equals("hide", StringComparison.OrdinalIgnoreCase) != (m.Groups["value"].Success && m.Groups["value"].Value.ToLowerInvariant() is "0" or "false#" or "false") ? 1 : 0)}"));

    /// <summary>EES also takes a text that starts with one kind of quote and ends with the other.</summary>
    private static readonly Regex MixedQuotes = new("(?<=\\w\\$\\s*=\\s*)(?:'([^'\"\\r\\n]*)\"|\"([^'\"\\r\\n]*)')", RegexOptions.Compiled);

    /// <summary>x=? in an entry of a list makes x an input.</summary>
    private static readonly Regex AskFor = new(@"(?<=^|;)\s*(?<name>[A-Za-z][\w#]*\$?(\[[^\]]*\])?)\s*=\s*\?\s*(?=$|;)", RegexOptions.Compiled);

    /// <summary>What the Diagram contributes to the model as its controls are set now.</summary>
    public DiagramInputs Inputs(DiagramValues? values = null)
    {
        var controls = SetByControls();
        var inputs = new DiagramInputs();
        var statements = new StringBuilder();
        foreach (var item in AllItems)
        {
            string added = item.Statements;
            foreach (Match m in AskFor.Matches(added)) inputs.Asked.Add(m.Groups["name"].Value);
            added = AskFor.Replace(added, " ").Trim(' ', ';', '\r', '\n', '\t');
            if (added.Length > 0 && !(item.Kind == DiagramKind.Input && IsHidden(item, values, controls))) statements.Append(AsEquations(added)).Append("\r\n");
        }
        foreach (var item in AllItems)
        {
            if (item.Variable is not { } name || item.Kind != DiagramKind.Input && !(item.Kind == DiagramKind.Output && inputs.Asked.Contains(name)) || IsHidden(item, values, controls)) continue;
            if (item.IsText) inputs.Texts[name] = item.Kind == DiagramKind.Input ? item.Entered : item.Caption;
            else if (item.TakesEquations && !item.IsSlider && item.Caption.Trim().Length > 0 && !double.TryParse(item.Caption, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) statements.Append($"{name} = {item.Caption.Trim()}\r\n");
            else if (double.IsFinite(item.Value) && Math.Abs(item.Value) < 1e50) inputs.Numbers[name] = item.Value;
        }
        inputs.Statements = statements.ToString();
        return inputs;
    }

    // ------------------------------------------------------------------ changes

    /// <summary>What an item is called where its control is set.</summary>
    public static string NameOf(DiagramItem item) => item.Variable ?? item.Name ?? (item.Kind == DiagramKind.RadioGroup && item.Caption.Length == 0 ? item.Choices[0] : item.Caption);

    /// <summary>An item by the name of its variable, its own name or its caption.</summary>
    public DiagramItem Find(string name, params DiagramKind[] kinds)
    {
        name = name.Trim().Trim('\'', '"');
        var candidates = AllItems.Where(i => kinds.Length == 0 || kinds.Contains(i.Kind)).ToList();
        return candidates.FirstOrDefault(i => name.Equals(i.Variable, StringComparison.OrdinalIgnoreCase)) ?? candidates.FirstOrDefault(i => name.Equals(i.Name, StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(i => i.Kind is not (DiagramKind.Input or DiagramKind.Output) && name.Equals(i.Caption, StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(i => i.Kind == DiagramKind.RadioGroup && i.Choices.Contains(name, StringComparer.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"There is no {(kinds.Length == 1 ? Words(kinds[0]) : "item")} '{name}' on the Diagram window.{(candidates.Select(NameOf).Where(n => n.Length > 0).Distinct().Take(20).ToList() is { Count: > 0 } known ? $" There is {string.Join(", ", known)}." : "")}");
    }

    /// <summary>Settings that a macro made: Name.left and so on.</summary>
    internal System.Collections.Concurrent.ConcurrentDictionary<string, double> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal System.Collections.Concurrent.ConcurrentDictionary<string, string> TextSettings { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A solution takes the place of what a macro set.</summary>
    internal void Forget(Evaluation.VariableStore solution)
    {
        foreach (string name in Settings.Keys.Where(n => solution.TryGetVariable(n, out _)).ToList()) Settings.TryRemove(name, out _);
        foreach (string name in TextSettings.Keys.Where(solution.HasStringVariable).ToList()) TextSettings.TryRemove(name, out _);
    }

    private double? Own(DiagramItem item, string setting, int at) =>
        item.References.TryGetValue(at, out string? variable) && Settings.TryGetValue(variable, out double value) || item.Name != null && Settings.TryGetValue(DiagramValues.Named(item.Name, setting), out value) ? value : null;

    internal double? SettingOf(DiagramItem item, string setting, int at, DiagramValues values) => (!Settings.IsEmpty ? Own(item, setting, at) : null) ?? values.Setting(item, setting, at);

    internal string? TextOf(DiagramItem item, DiagramValues values)
    {
        string? named = item.Variable ?? (item.Name != null ? DiagramValues.Named(item.Name, "text$") : null);
        return named == null ? null : TextSettings.TryGetValue(named, out string? text) ? text : values.Text(named);
    }

    private Dictionary<string, (byte Style, byte Digits)> _formats = new();
    /// <summary>How a variable is shown, from the Variable Information.</summary>
    internal (byte Style, byte Digits) FormatOf(string variable) => _formats.GetValueOrDefault(variable.ToLowerInvariant(), ((byte)3, (byte)3));

    /// <summary>Between which values a slider moves: the limits of its variable.</summary>
    public (double Low, double High) LimitsOf(DiagramItem item, DiagramValues? values = null)
    {
        double low = item.Limits.Low, high = item.Limits.High;
        if (!double.IsFinite(low)) low = double.IsFinite(high) ? Math.Min(0, high - 1) : Math.Min(0, 2 * item.Value);
        if (!double.IsFinite(high)) high = Math.Max(low + 1, 2 * item.Value);
        return (low, high);
    }

    private static string Words(DiagramKind kind) => Regex.Replace(kind.ToString(), "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();

    /// <summary>Enters a value, an equation, a text or an entry of a list.</summary>
    public void Enter(DiagramItem item, string text)
    {
        text = text.Trim();
        if (item.HasChoices)
        {
            int at = item.Choices.ToList().FindIndex(c => c.Equals(text, StringComparison.OrdinalIgnoreCase));
            if (at < 0) at = item.Options.ToList().FindIndex(o => o.Split("//")[0].Trim().Equals(text, StringComparison.OrdinalIgnoreCase));
            if (at < 0) throw new ArgumentException($"'{text}' is not in the list of {item.Variable}: {string.Join(", ", item.Choices)}.");
            Choose(item, at);
            return;
        }
        if (item.IsText) text = text.Trim('\'');
        else if (text.Length == 0) throw new ArgumentException($"{item.Variable} needs a value.");
        else if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            if (!item.TakesEquations) throw new ArgumentException($"'{text}' is not a number.");
        }
        else if (item.WholeNumbers && value != Math.Round(value)) throw new ArgumentException($"{item.Variable} takes whole numbers.");
        else if (value < item.Limits.Low || value > item.Limits.High) throw new ArgumentException($"{item.Variable} must be between {item.Limits.Low:G6} and {item.Limits.High:G6}.");
        if (text == item.Entered) return;
        item.Enter(text);
        IsChanged = true;
    }

    /// <summary>Selects an entry of a list or a button of a group, from 0.</summary>
    public void Choose(DiagramItem item, int choice)
    {
        if (choice < 0 || choice >= item.Choices.Count) throw new ArgumentException($"There are {item.Choices.Count} choices.");
        if (choice == item.Choice) return;
        item.Choice = choice;
        IsChanged = true;
    }

    public void Check(DiagramItem item, bool on)
    {
        if (item.Kind != DiagramKind.CheckBox) throw new ArgumentException("This is not a check box.");
        if (item.IsChecked == on) return;
        item.IsChecked = on;
        IsChanged = true;
    }

    public void Move(DiagramItem item, DiagramRect to)
    {
        if (to == item.Rect) return;
        double dx = to.Left - item.Rect.Left, dy = to.Top - item.Rect.Top;
        foreach (var part in item.Parts) Move(part, part.Rect with { Left = part.Rect.Left + dx, Top = part.Rect.Top + dy });
        item.Rect = to;
        IsChanged = true;
    }

    // ------------------------------------------------------------------ drawing

    private static byte[] NewRecord(int size, params (int At, int Value)[] fields)
    {
        var record = new byte[size];
        foreach (var (at, value) in fields) record[at] = (byte)value;
        return record;
    }

    /// <summary>Puts a new item on a Diagram window. What it says or shows is set with <see cref="Set"/>.</summary>
    public DiagramItem Add(DiagramKind kind, int window, double left, double top)
    {
        DiagramItem item;
        if (kind is DiagramKind.Line or DiagramKind.Box or DiagramKind.Ellipse or DiagramKind.Polygon)
        {
            var shape = new EesSections.Shape { Record = NewRecord(EesSections.ShapeSize, (0, kind switch { DiagramKind.Line => 0, DiagramKind.Box => 1, DiagramKind.Ellipse => 2, _ => 9 }), (1, 1), (0x11, 0xFF), (0x12, 0xFF), (0x13, 0xFF), (0x38, 1), (0x3B, kind == DiagramKind.Line ? 3 : 0)) };
            _sections.DiagramShapes.Add(shape);
            item = new DiagramItem { Shape = shape, Kind = kind };
            item.Put16(0x39, window);
            item.Rect = new(left, top, kind == DiagramKind.Line ? 120 : 100, kind == DiagramKind.Line ? 0 : 70);
            if (kind == DiagramKind.Polygon) SetCorners(item, new Plotting.ScenePoint[] { new(left, top + 70), new(left + 50, top), new(left + 100, top + 70) });
            // Shapes are drawn before the texts.
            _items.Insert(_items.FindLastIndex(i => i.Shape != null) + 1, item);
        }
        else if (kind is DiagramKind.Text or DiagramKind.Input or DiagramKind.Output or DiagramKind.CalculateButton)
        {
            bool button = kind == DiagramKind.CalculateButton;
            var text = new EesSections.DiagramText
            {
                Record = NewRecord(EesSections.DiagramTextSize, (0, kind switch { DiagramKind.Text => 0, DiagramKind.Input => 1, DiagramKind.Output => 2, _ => 3 }), (0x1B, 0xFF), (0x1C, 0xFF), (0x1D, 0xFF), (0x29, 16), (0x32, button ? 1 : 0), (0x33, 1), (0x34, 1), (0x35, 1), (0x3F, 1))
            };
            _sections.DiagramTexts.Add(text);
            item = new DiagramItem { Text = text, Kind = kind };
            item.Put16(0x3D, window);
            item.Rect = button ? new(left, top, 96, 28) : new(left, top, 0, 0);
            item.Caption = kind switch { DiagramKind.Text => "Text", DiagramKind.Input => "1", DiagramKind.Output => "", _ => "Calculate" };
            if (kind == DiagramKind.Input) item.Enter("1");
            _items.Add(item);
        }
        else if (kind is DiagramKind.CheckBox or DiagramKind.RadioGroup)
        {
            var shape = new EesSections.Shape { Record = NewRecord(EesSections.ShapeSize, (0, kind == DiagramKind.CheckBox ? 7 : 8), (1, 10), (0x11, 0xFF), (0x12, 0xFF), (0x13, 0xFF), (0x1B, kind == DiagramKind.RadioGroup ? 1 : 0), (0x35, 1), (0x38, 1)) };
            shape.Strings = kind == DiagramKind.CheckBox ? new() { "Check box"u8.ToArray(), Array.Empty<byte>(), Array.Empty<byte>() } : new() { Array.Empty<byte>() };
            _sections.DiagramShapes.Add(shape);
            item = new DiagramItem { Shape = shape, Kind = kind };
            item.Put16(0x39, window);
            item.Rect = kind == DiagramKind.CheckBox ? new(left, top, 130, 20) : new(left, top, 170, 60);
            if (kind == DiagramKind.RadioGroup) Set(item, options: new[] { "First", "Second" });
            _items.Insert(_items.FindLastIndex(i => i.Shape != null) + 1, item);
        }
        else throw new NotSupportedException($"A {Words(kind)} cannot be made here.");
        IsChanged = true;
        return item;
    }

    public void Remove(DiagramItem item)
    {
        if (!_items.Remove(item)) throw new InvalidOperationException("Items inside a picture cannot be removed one by one.");
        if (item.Text != null) _sections.DiagramTexts.Remove(item.Text);
        else
        {
            int at = _sections.DiagramShapes.IndexOf(item.Shape!);
            _sections.DiagramShapes.RemoveAt(at);
            // Groups count their members from the start of the list.
            foreach (var group in _sections.DiagramShapes.Where(s => s.Members != null)) group.Members = group.Members!.Where(m => m != at).Select(m => m > at ? m - 1 : m).ToList();
        }
        IsChanged = true;
    }

    /// <summary>The entries of a list or the buttons of a group, each with its equations after //.</summary>
    public static IReadOnlyList<string> OptionsOf(DiagramItem item)
    {
        if (item.Kind != DiagramKind.RadioGroup) return item.Options;
        var strings = item.Shape!.Strings!.ConvertAll(s => EesBinaryCodec.DecodeText(s));
        return Enumerable.Range(0, (strings.Count - 1) / 2).Select(i => strings[1 + 2 * i] + (strings[2 + 2 * i].Trim() is { Length: > 0 } equations ? "//" + string.Join("; ", equations.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(e => e.TrimEnd(';'))) : "")).ToList();
    }

    /// <summary>What a check box adds to the equations when it is off and when it is on.</summary>
    public (string Off, string On) StatementsOf(DiagramItem checkBox) => (EesBinaryCodec.DecodeText(checkBox.Shape!.Strings![1]), EesBinaryCodec.DecodeText(checkBox.Shape.Strings[2]));

    /// <summary>Changes how an item looks and what it is about. Null leaves something as it is.</summary>
    public void Set(DiagramItem item, string? caption = null, EesVariableInfo? variable = null, int? fontSize = null, bool? bold = null, bool? italic = null, uint? textColor = null, uint? backColor = null, bool? filled = null, bool? withName = null, bool? withUnits = null, bool? hidden = null, CalculateAction? action = null, int? table = null, IReadOnlyList<string>? options = null, string? whenOff = null, string? whenOn = null, int? lineType = null, int? arrow = null, bool? bothEnds = null, int? corner = null, double? angle = null)
    {
        void Flag(int at, bool? on) { if (on is { } value) item.Record[at] = (byte)(value ? 1 : 0); }
        bool isText = item.Text != null;
        if (caption != null)
        {
            if (isText) item.Caption = caption;
            else if (item.Shape!.Strings is { Count: > 0 } strings) strings[0] = EesBinaryCodec.EncodeCp1252(caption);
        }
        if (variable != null) (item.Variable, item.VariableUnits, item.Format, item.References[1]) = (variable.Name, variable.Units, variable.Format, variable.Name);
        if (variable != null) item.Limits = (variable.LowerBound ?? double.NegativeInfinity, variable.UpperBound ?? double.PositiveInfinity);
        if (fontSize is { } size && size is >= 6 and <= 120) item.Put16(isText ? 0x29 : 1, size);
        if (isText && bold is { } b) item.Record[0x2D] = (byte)(item.Record[0x2D] & ~1 | (b ? 1 : 0));
        if (isText && italic is { } i) item.Record[0x2D] = (byte)(item.Record[0x2D] & ~2 | (i ? 2 : 0));
        if (textColor is { } ink) item.Put32(isText ? 0x1F : 0x0D, (int)ink);
        if (backColor is { } back) item.Put32(isText ? 0x1B : 0x11, (int)back);
        if (filled is { } fill)
        {
            if (isText) Flag(0x31, fill); else item.Put16(0x41, fill ? 1 : 0);
        }
        if (isText) { Flag(0x35, withName); Flag(0x34, withUnits); }
        if (hidden is { } hide) item.IsHidden = hide;
        if (!isText && item.Kind is DiagramKind.Line or DiagramKind.Box or DiagramKind.Ellipse or DiagramKind.Polygon)
        {
            if (lineType is { } type) item.Put16(1, type);
            if (item.Kind == DiagramKind.Line)
            {
                if (arrow is { } head) item.Record[0x35] = (byte)Math.Clamp(head, 0, 4);
                if (bothEnds is { } both) item.Record[0x38] = (byte)(both ? 0 : 1);
            }
            else if (item.Kind == DiagramKind.Box && corner is { } round) item.Put16(0x3B, Math.Max(0, round));
        }
        if (angle is { } degrees && CanTurn(item) && item.Kind != DiagramKind.Line) Turn(item, degrees - AngleOf(item));
        if (item.Kind == DiagramKind.CalculateButton)
        {
            if (action is { } what) item.Put16(1, (int)what);
            if (table is { } number) item.Put16(3, number - 1);
        }
        if (options != null && item.Kind == DiagramKind.Input)
        {
            string chosen = item.HasChoices ? item.Options[item.Choice] : "";
            item.Text!.Options = options.Select(o => { var entry = new EesSections.DiagramText { Record = (byte[])item.Record.Clone() }; entry.Text = EesSections.ToShortString(o, entry.Record); return entry; }).ToList();
            item.Put16(0x41, options.Count);
            item.Put32(5, options.Count > 0 ? 1 : 0);
            item.Put16(3, Math.Max(0, options.ToList().IndexOf(chosen)));
            if (options.Any(o => o.Contains("//"))) item.Record[0x2F] |= 1;
        }
        if (options != null && item.Kind == DiagramKind.RadioGroup)
        {
            if (options.Count == 0) throw new ArgumentException("A radio group needs a button.");
            var strings = item.Shape!.Strings!;
            strings.RemoveRange(1, strings.Count - 1);
            foreach (string option in options)
            {
                int cut = option.IndexOf("//", StringComparison.Ordinal);
                strings.Add(EesBinaryCodec.EncodeCp1252((cut < 0 ? option : option[..cut]).Trim() + "\0"));
                strings.Add(EesBinaryCodec.EncodeCp1252(cut < 0 ? "" : string.Join("\r\n", option[(cut + 2)..].Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))));
            }
            item.Put16(0x19, options.Count);
            item.Put16(3, Math.Min(item.Choice, options.Count - 1));
        }
        if (item.Shape?.Strings is { Count: 3 } statements && item.Kind == DiagramKind.CheckBox)
        {
            if (whenOff != null) statements[1] = EesBinaryCodec.EncodeCp1252(whenOff);
            if (whenOn != null) statements[2] = EesBinaryCodec.EncodeCp1252(whenOn);
        }
        // The size of a text follows from what it says.
        if (isText && !item.IsButton && (caption != null || variable != null || fontSize != null)) item.Rect = item.Rect with { Width = 0, Height = 0 };
        IsChanged = true;
    }

    /// <summary>All inputs back to 1, as the Reset button does.</summary>
    public void ResetInputs()
    {
        foreach (var item in AllItems.Where(i => i.Kind == DiagramKind.Input && !i.IsText)) if (item.Entered != "1") { item.Enter("1"); IsChanged = true; }
    }

    // ------------------------------------------------------------------ saving inputs

    /// <summary>The inputs as text, one on each line, for the Save button and the command line.</summary>
    public string InputsText()
    {
        var text = new StringBuilder("LibreSolvE Diagram inputs\r\n");
        foreach (var item in AllItems)
            if (item.Kind == DiagramKind.Input && item.Variable != null) text.Append($"{item.Variable} = {item.Entered}\r\n");
            else if (item.Kind == DiagramKind.CheckBox) text.Append($"[{item.Caption}] = {(item.IsChecked ? 1 : 0)}\r\n");
            else if (item.Kind == DiagramKind.RadioGroup) text.Append($"[{item.Choices[0]}] = {item.Choice + 1}\r\n");
        return text.ToString();
    }

    /// <summary>Takes inputs that <see cref="InputsText"/> wrote. Returns how many were found on this Diagram.</summary>
    public int TakeInputs(string text)
    {
        int found = 0;
        foreach (string line in text.Split('\n').Select(l => l.Trim()).Where(l => l.Contains('=')))
        {
            string name = line[..line.IndexOf('=')].Trim(), value = line[(line.IndexOf('=') + 1)..].Trim();
            if (Regex.Match(name, @"^\[(.*)\]$") is { Success: true } m)
            {
                foreach (var item in AllItems)
                    if (item.Kind == DiagramKind.CheckBox && item.Caption == m.Groups[1].Value) { Check(item, value == "1"); found++; }
                    else if (item.Kind == DiagramKind.RadioGroup && item.Choices[0] == m.Groups[1].Value && int.TryParse(value, out int n)) { Choose(item, n - 1); found++; }
            }
            else if (AllItems.FirstOrDefault(i => i.Kind == DiagramKind.Input && name.Equals(i.Variable, StringComparison.OrdinalIgnoreCase)) is { } input) { Enter(input, value); found++; }
        }
        return found;
    }

    /// <summary>Puts the Diagram in the sections of a file whose variables may have other numbers.</summary>
    /// <summary>The variables that the items show or are placed by; the file needs a record of each.</summary>
    internal IEnumerable<string> Variables => AllItems.SelectMany(i => i.References.Values);

    internal void WriteTo(EesSections sections, Func<string, ushort> indexOf)
    {
        foreach (var item in AllItems)
            foreach (var (at, name) in item.References) item.Put16(at, (short)indexOf(name));
        (sections.DiagramTexts, sections.DiagramShapes, sections.DiagramStrings, sections.Windows, sections.AfterWindows) = (_sections.DiagramTexts, _sections.DiagramShapes, _sections.DiagramStrings, _sections.Windows, _sections.AfterWindows);
    }
}

/// <summary>What the controls of a Diagram window give to the model.</summary>
public sealed class DiagramInputs
{
    public const string Source = "Diagram window input";
    public Dictionary<string, double> Numbers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Outputs that the entry of a list made inputs.</summary>
    public HashSet<string> Asked { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Statements that belong to the equations.</summary>
    public string Statements { get; set; } = "";
}

/// <summary>The values that a Diagram shows: those of a solution, or those saved in the file.</summary>
public sealed class DiagramValues
{
    private readonly Func<string, double?> _number;
    private readonly Func<string, string?> _text;
    private readonly Func<string, string?> _units;

    public DiagramValues(Func<string, double?> number, Func<string, string?> text, Func<string, string?> units) => (_number, _text, _units) = (number, text, units);

    public static DiagramValues Of(EesDocument document, Evaluation.VariableStore? solution)
    {
        if (solution != null)
            return new(n => solution.TryGetVariable(n, out double v) && solution.IsSolvedSet(n) | solution.IsExplicitlySet(n) ? v : null, n => solution.HasStringVariable(n) ? solution.GetStringVariable(n) : null, n => solution.HasUnit(n) ? solution.GetUnit(n) : null);
        var saved = document.Variables.Where(v => v.SolveBlock != 0).DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
        return new(n => saved.TryGetValue(n, out var v) && !v.IsStringVariable ? v.SolvedValue : null, _ => null, _ => null);
    }

    /// <summary>The same with the values of a run of a table.</summary>
    public DiagramValues With(IEnumerable<(string Name, double Number, string? Text)> run)
    {
        var cells = run.DistinctBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        return new(n => cells.TryGetValue(n, out var c) && double.IsFinite(c.Number) ? c.Number : _number(n), n => cells.TryGetValue(n, out var c) && c.Text != null ? c.Text : _text(n), _units);
    }

    public double? Number(string name) => _number(name) is { } v && double.IsFinite(v) ? v : null;
    public string? Text(string name) => _text(name);
    public string? Units(string name) => _units(name);

    /// <summary>A setting of an item that a variable controls: the variable in its record, or one with the name of the item.</summary>
    internal double? Setting(DiagramItem item, string setting, int at)
    {
        if (item.References.TryGetValue(at, out string? variable) && Number(variable) is { } value) return value;
        return item.Name != null ? Number(Named(item.Name, setting)) : null;
    }

    /// <summary>Box and left make Box.left; Box[2] and left make Box.left[2].</summary>
    internal static string Named(string item, string setting) => item.IndexOf('[') is >= 0 and var index ? $"{item[..index]}.{setting}{item[index..]}" : $"{item}.{setting}";
}
