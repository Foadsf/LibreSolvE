using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LibreSolvE.Core.Session;

/// <summary>
/// Cells of an .xlsx workbook, read and written without Excel. A file that was opened keeps everything else that is in it.
/// </summary>
public sealed partial class Workbook
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Package = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string SheetType = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";

    private readonly Dictionary<string, byte[]> _parts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, XDocument> _sheets = new(StringComparer.OrdinalIgnoreCase); // opened, by part name
    private readonly List<string> _sharedTexts = new();
    private readonly XDocument _workbook, _relations, _types;
    private string _current;

    /// <summary>The cells that Copy and Paste refer to.</summary>
    public (int Row, int Column, int LastRow, int LastColumn) Selection { get; set; } = (1, 1, 1, 1);

    public Workbook()
    {
        _workbook = new XDocument(new XElement(Main + "workbook", new XAttribute(XNamespace.Xmlns + "r", Relations), new XElement(Main + "sheets")));
        _relations = new XDocument(new XElement(Package + "Relationships"));
        _types = new XDocument(new XElement(ContentTypes + "Types",
            new XElement(ContentTypes + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ContentTypes + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(ContentTypes + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"))));
        _parts["_rels/.rels"] = Bytes(new XDocument(new XElement(Package + "Relationships", new XElement(Package + "Relationship", new XAttribute("Id", "rId1"),
            new XAttribute("Type", Relations.NamespaceName + "/officeDocument"), new XAttribute("Target", "xl/workbook.xml")))));
        _current = "";
        Select("Sheet1");
    }

    public Workbook(string path)
    {
        if (!Path.GetExtension(path).StartsWith(".xls", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Length != 5)
            throw new InvalidDataException($"'{Path.GetFileName(path)}' is not an .xlsx workbook. Save it as .xlsx first.");
        using (var zip = ZipFile.OpenRead(path))
            foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
            {
                using var from = entry.Open();
                var to = new MemoryStream();
                from.CopyTo(to);
                _parts[entry.FullName] = to.ToArray();
            }
        _workbook = Part("xl/workbook.xml");
        _relations = Part("xl/_rels/workbook.xml.rels");
        _types = Part("[Content_Types].xml");
        if (_parts.ContainsKey("xl/sharedStrings.xml"))
            _sharedTexts.AddRange(Part("xl/sharedStrings.xml").Root!.Elements(Main + "si").Select(TextOf));
        _current = "";
        Select(Sheets.First());
    }

    private XDocument Part(string name) => _parts.TryGetValue(name, out byte[]? bytes) ? XDocument.Load(new MemoryStream(bytes)) : throw new InvalidDataException($"The workbook has no part {name}.");
    private static byte[] Bytes(XDocument document)
    {
        var stream = new MemoryStream();
        document.Save(stream, SaveOptions.DisableFormatting);
        return stream.ToArray();
    }

    /// <summary>The runs of a rich text, without the phonetic guides.</summary>
    private static string TextOf(XElement item) => string.Concat(item.Elements(Main + "t").Concat(item.Elements(Main + "r").Elements(Main + "t")).Select(t => t.Value));

    public IEnumerable<string> Sheets => _workbook.Root!.Element(Main + "sheets")!.Elements().Select(s => (string)s.Attribute("name")!);

    /// <summary>Goes to a sheet, and makes it when there is none with this name.</summary>
    public void Select(string sheet)
    {
        XElement list = _workbook.Root!.Element(Main + "sheets")!;
        XElement? entry = list.Elements().FirstOrDefault(s => sheet.Equals((string?)s.Attribute("name"), StringComparison.OrdinalIgnoreCase));
        if (entry == null)
        {
            int number = 1;
            while (_parts.ContainsKey($"xl/worksheets/sheet{number}.xml") || _sheets.ContainsKey($"xl/worksheets/sheet{number}.xml")) number++;
            string id = "rIdLse" + number;
            uint sheetId = list.Elements().Select(s => (uint)s.Attribute("sheetId")!).DefaultIfEmpty(0u).Max() + 1;
            list.Add(entry = new XElement(Main + "sheet", new XAttribute("name", sheet), new XAttribute("sheetId", sheetId), new XAttribute(Relations + "id", id)));
            _relations.Root!.Add(new XElement(Package + "Relationship", new XAttribute("Id", id), new XAttribute("Type", Relations.NamespaceName + "/worksheet"), new XAttribute("Target", $"worksheets/sheet{number}.xml")));
            _types.Root!.Add(new XElement(ContentTypes + "Override", new XAttribute("PartName", $"/xl/worksheets/sheet{number}.xml"), new XAttribute("ContentType", SheetType)));
            _sheets[$"xl/worksheets/sheet{number}.xml"] = new XDocument(new XElement(Main + "worksheet", new XElement(Main + "sheetData")));
        }
        string target = (string)_relations.Root!.Elements().First(r => (string?)r.Attribute("Id") == (string?)entry.Attribute(Relations + "id")).Attribute("Target")!;
        _current = target.StartsWith('/') ? target[1..] : "xl/" + target;
        if (!_sheets.ContainsKey(_current)) _sheets[_current] = Part(_current);
        Selection = (1, 1, 1, 1);
    }

    [GeneratedRegex(@"^\$?([A-Za-z]{1,3})\$?([0-9]+)$")]
    private static partial Regex Address();

    public static (int Row, int Column) CellAt(string address)
    {
        var m = Address().Match(address.Trim());
        if (!m.Success) throw new FormatException($"'{address}' is not a cell. Write it as B12.");
        return (int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), m.Groups[1].Value.ToUpperInvariant().Aggregate(0, (n, c) => n * 26 + c - 'A' + 1));
    }

    public static (int Row, int Column, int LastRow, int LastColumn) Range(string address)
    {
        var ends = address.Split(':');
        var (a, b) = (CellAt(ends[0]), CellAt(ends[^1]));
        return (Math.Min(a.Row, b.Row), Math.Min(a.Column, b.Column), Math.Max(a.Row, b.Row), Math.Max(a.Column, b.Column));
    }

    private static string NameOf(int row, int column)
    {
        string letters = "";
        for (; column > 0; column = (column - 1) / 26) letters = (char)('A' + (column - 1) % 26) + letters;
        return letters + row.ToString(CultureInfo.InvariantCulture);
    }

    private XElement Data => _sheets[_current].Root!.Element(Main + "sheetData")!;
    private static int RowOf(XElement row) => (int?)row.Attribute("r") ?? 0;

    public DataCell this[int row, int column]
    {
        get
        {
            string name = NameOf(row, column);
            XElement? cell = Data.Elements().FirstOrDefault(r => RowOf(r) == row)?.Elements().FirstOrDefault(c => (string?)c.Attribute("r") == name);
            string? value = cell?.Element(Main + "v")?.Value;
            return (string?)cell?.Attribute("t") switch
            {
                "s" when int.TryParse(value, out int index) && index < _sharedTexts.Count => new DataCell(double.NaN, _sharedTexts[index]),
                "inlineStr" => new DataCell(double.NaN, TextOf(cell!.Element(Main + "is")!)),
                "str" or "e" => new DataCell(double.NaN, value),
                _ => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? new DataCell(v) : DataCell.Empty
            };
        }
        set
        {
            XElement? line = Data.Elements().FirstOrDefault(r => RowOf(r) >= row);
            if (line == null || RowOf(line) != row)
            {
                var added = new XElement(Main + "row", new XAttribute("r", row));
                if (line == null) Data.Add(added); else line.AddBeforeSelf(added);
                line = added;
            }
            string name = NameOf(row, column);
            XElement? cell = line.Elements().FirstOrDefault(c => CellAt((string)c.Attribute("r")!).Column >= column);
            if (cell == null || (string?)cell.Attribute("r") != name)
            {
                var added = new XElement(Main + "c", new XAttribute("r", name));
                if (cell == null) line.Add(added); else cell.AddBeforeSelf(added);
                cell = added;
            }
            cell.RemoveNodes(); // a formula as well; the style stays
            cell.Attribute("t")?.Remove();
            if (value.Text != null)
            {
                cell.SetAttributeValue("t", "inlineStr");
                cell.Add(new XElement(Main + "is", new XElement(Main + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), value.Text)));
            }
            else if (double.IsFinite(value.Number)) cell.Add(new XElement(Main + "v", value.Number.ToString("R", CultureInfo.InvariantCulture)));
        }
    }

    public string Copy((int Row, int Column, int LastRow, int LastColumn) range) =>
        string.Join("\r\n", Enumerable.Range(range.Row, range.LastRow - range.Row + 1).Select(r =>
            string.Join('\t', Enumerable.Range(range.Column, range.LastColumn - range.Column + 1).Select(c => this[r, c] is var cell && cell.Text != null ? cell.Text : double.IsNaN(cell.Number) ? "" : ModelFiles.Number(cell.Number)))));

    public void Paste(string text)
    {
        var rows = ModelFiles.Grid(text);
        for (int r = 0; r < rows.Count; r++)
            for (int c = 0; c < rows[r].Length; c++)
                if (!rows[r][c].IsEmpty) this[Selection.Row + r, Selection.Column + c] = rows[r][c];
    }

    public void Save(string path)
    {
        foreach (var (name, sheet) in _sheets)
        {
            sheet.Root!.Element(Main + "dimension")?.Remove();
            _parts[name] = Bytes(sheet);
        }
        // Excel keeps a list of the order in which formulas are calculated. It makes it again when it is not there.
        if (_parts.Remove("xl/calcChain.xml"))
        {
            _relations.Root!.Elements().Where(r => ((string?)r.Attribute("Target"))?.EndsWith("calcChain.xml", StringComparison.OrdinalIgnoreCase) == true).Remove();
            _types.Root!.Elements().Where(t => ((string?)t.Attribute("PartName"))?.EndsWith("calcChain.xml", StringComparison.OrdinalIgnoreCase) == true).Remove();
        }
        XElement? calculation = _workbook.Root!.Element(Main + "calcPr");
        if (calculation == null)
        {
            calculation = new XElement(Main + "calcPr");
            (_workbook.Root.Element(Main + "definedNames") ?? _workbook.Root.Element(Main + "sheets"))!.AddAfterSelf(calculation);
        }
        calculation.SetAttributeValue("fullCalcOnLoad", 1); // formulas that use cells that were changed
        _parts["xl/workbook.xml"] = Bytes(_workbook);
        _parts["xl/_rels/workbook.xml.rels"] = Bytes(_relations);
        _parts["[Content_Types].xml"] = Bytes(_types);

        string part = path + ".part";
        using (var zip = new ZipArchive(File.Create(part), ZipArchiveMode.Create))
            foreach (var (name, bytes) in _parts.OrderBy(p => p.Key == "[Content_Types].xml" ? 0 : 1))
            {
                using var to = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                to.Write(bytes);
            }
        File.Move(part, path, overwrite: true);
    }
}
