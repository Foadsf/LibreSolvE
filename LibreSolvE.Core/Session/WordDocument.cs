using System.IO.Compression;
using System.Xml.Linq;

namespace LibreSolvE.Core.Session;

/// <summary>Adds text to a .docx document without Word. What is in the document already stays as it is.</summary>
public sealed class WordDocument
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private readonly Dictionary<string, byte[]> _parts = new();
    private readonly XDocument _text;

    public WordDocument()
    {
        void Part(string name, string xml) => _parts[name] = System.Text.Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + xml);
        Part("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
        Part("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
        _text = new XDocument(new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W), new XElement(W + "body")));
    }

    public WordDocument(string path)
    {
        if (!Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"'{Path.GetFileName(path)}' is not a .docx document. Save it as .docx first.");
        using var zip = ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
        {
            using var from = entry.Open();
            var to = new MemoryStream();
            from.CopyTo(to);
            _parts[entry.FullName] = to.ToArray();
        }
        if (!_parts.TryGetValue("word/document.xml", out byte[]? text)) throw new InvalidDataException($"'{Path.GetFileName(path)}' is not a Word document.");
        _text = XDocument.Load(new MemoryStream(text));
    }

    /// <summary>Adds paragraphs at the end; tabs stay tabs.</summary>
    public void Insert(string text)
    {
        XElement body = _text.Root!.Element(W + "body")!;
        foreach (string line in text.TrimEnd('\r', '\n').Split('\n').Select(l => l.TrimEnd('\r')))
        {
            var run = new XElement(W + "r");
            foreach (string part in line.Split('\t'))
            {
                if (run.HasElements) run.Add(new XElement(W + "tab"));
                run.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), part));
            }
            var paragraph = new XElement(W + "p", run);
            // The page setup is the last element of the body and has to stay there.
            if (body.Elements().LastOrDefault() is { } last && last.Name == W + "sectPr") last.AddBeforeSelf(paragraph);
            else body.Add(paragraph);
        }
    }

    public void Save(string path)
    {
        var stream = new MemoryStream();
        _text.Save(stream, SaveOptions.DisableFormatting);
        _parts["word/document.xml"] = stream.ToArray();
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
