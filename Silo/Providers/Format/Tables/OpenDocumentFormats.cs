using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Silo.Contracts.ConnectorServices;
using Silo.Providers.Data.Source;
using Silo.Providers.Document;
using Silo.Providers.Reflection;
using Telefrag.DI;

namespace Silo.Providers.Format.Tables;

/// <summary>
///     Reading and writing the sheets of an OpenDocument spreadsheet (the <c>office:spreadsheet</c> body of a <c>.ods</c>'s
///     <c>content.xml</c>, or of a flat <c>.fods</c>): a table for each sheet, its first row the column names.
/// </summary>
public static class OpenDocumentSheets
{
    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace Table  = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace Text   = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";

    /// <summary>A repeat count above this is a run of empty cells or rows to the edge of the sheet, not data.</summary>
    private const int MaxRepeat = 1000;

    /// <summary>The sheets of a spreadsheet document, each a list of rows of cell text (trailing empty cells and rows left off).</summary>
    public static IReadOnlyList<(string Name, List<List<string>> Rows)> Read(XDocument document)
    {
        var sheets = new List<(string, List<List<string>>)>();
        foreach (var table in document.Descendants(Table + "table"))
        {
            var rows = new List<List<string>>();
            foreach (var row in table.Descendants(Table + "table-row"))
            {
                var cells = new List<string>();
                foreach (var cell in row.Elements().Where(e => e.Name == Table + "table-cell" || e.Name == Table + "covered-table-cell"))
                {
                    int repeat = Math.Min(MaxRepeat, (int?)cell.Attribute(Table + "number-columns-repeated") ?? 1);
                    string value = Value(cell);
                    for (var i = 0; i < repeat; i++) cells.Add(value);
                }

                while (cells.Count > 0 && cells[^1].Length == 0) cells.RemoveAt(cells.Count - 1);
                int rowRepeat = Math.Min(MaxRepeat, (int?)row.Attribute(Table + "number-rows-repeated") ?? 1);
                for (var i = 0; i < rowRepeat; i++) rows.Add(cells);
            }

            while (rows.Count > 0 && rows[^1].Count == 0) rows.RemoveAt(rows.Count - 1);
            sheets.Add(((string?)table.Attribute(Table + "name") ?? $"Sheet{sheets.Count + 1}", rows));
        }

        return sheets;
    }

    private static string Value(XElement cell)
    {
        string? type = (string?)cell.Attribute(Office + "value-type");
        return type switch
               {
                   "float" or "percentage" or "currency" => (string?)cell.Attribute(Office + "value") ?? TextOf(cell),
                   "date"                                => (string?)cell.Attribute(Office + "date-value") ?? TextOf(cell),
                   "time"                                => (string?)cell.Attribute(Office + "time-value") ?? TextOf(cell),
                   "boolean"                             => (string?)cell.Attribute(Office + "boolean-value") ?? TextOf(cell),
                   _                                     => TextOf(cell)
               };
    }

    private static string TextOf(XElement cell) => string.Join("\n", cell.Elements(Text + "p").Select(p => p.Value));

    /// <summary>The sheets as tables: the first row of each gives the column names.</summary>
    public static IReadOnlyList<ITabularDataSource> Tables(string path, Func<XDocument> load)
    {
        return Read(load()).Select(s => (ITabularDataSource)new TableResult(s.Name, TableUris.For(path, s.Name), () =>
                                    {
                                        var sheet   = Read(load()).First(x => x.Name == s.Name).Rows;
                                        var header  = sheet.Count > 0 ? sheet[0] : [];
                                        int width   = sheet.Count == 0 ? 0 : sheet.Max(r => r.Count);
                                        var columns = Enumerable.Range(0, width).Select(i => i < header.Count && header[i].Length > 0 ? header[i] : $"column{i + 1}").ToList();
                                        var rows    = sheet.Skip(1).Select(r => (IReadOnlyList<string>)Enumerable.Range(0, width).Select(i => i < r.Count ? r[i] : string.Empty).ToList()).ToList();
                                        return (columns, rows);
                                    }))
                   .ToList();
    }

    /// <summary>A spreadsheet document holding the tables, a sheet each (numbers are written as numbers).</summary>
    public static XDocument Write(IReadOnlyList<ITabularDataSource> tables, bool flat)
    {
        var spreadsheet = new XElement(Office + "spreadsheet");
        var used        = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tables)
        {
            string name = t.CanonicalName is { Length: > 0 } n ? n : "Sheet";
            for (var i = 2; !used.Add(name); i++) name = $"{t.CanonicalName} ({i})";

            var sheet = new XElement(Table + "table", new XAttribute(Table + "name", name));
            sheet.Add(Row(t.ColumnNames));
            foreach (var row in t.GetRows()) sheet.Add(Row(row));
            spreadsheet.Add(sheet);
        }

        var root = new XElement(Office + (flat ? "document" : "document-content"),
                                new XAttribute(XNamespace.Xmlns + "office", Office), new XAttribute(XNamespace.Xmlns + "table", Table), new XAttribute(XNamespace.Xmlns + "text", Text),
                                new XAttribute(Office + "version", "1.2"),
                                new XElement(Office + "body", spreadsheet));
        if (flat) root.Add(new XAttribute(Office + "mimetype", "application/vnd.oasis.opendocument.spreadsheet"));
        return new XDocument(new XDeclaration("1.0", "UTF-8", null), root);
    }

    private static XElement Row(IEnumerable<string> cells)
    {
        return new XElement(Table + "table-row", cells.Select(c => double.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                                                                       ? new XElement(Table + "table-cell", new XAttribute(Office + "value-type", "float"), new XAttribute(Office + "value", c), new XElement(Text + "p", c))
                                                                       : new XElement(Table + "table-cell", new XAttribute(Office + "value-type", "string"), new XElement(Text + "p", c))));
    }
}

/// <summary>An OpenDocument spreadsheet (<c>.ods</c>, as LibreOffice Calc saves): a table for each sheet; tables are written a sheet each.</summary>
[Singleton(typeof(IFileFormat))]
public sealed class OpenDocumentSpreadsheetFormat() : WritableTableFileFormat("OpenDocument Spreadsheet", "ods", "application/vnd.oasis.opendocument.spreadsheet")
{
    public override bool HoldsSeveral => true;

    public override IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null) =>
        OpenDocumentSheets.Tables(path, () =>
        {
            using var zip   = ZipFile.OpenRead(path);
            var       entry = zip.GetEntry("content.xml") ?? throw new InvalidDataException("The file is not an OpenDocument spreadsheet (it has no content.xml).");
            using var s     = entry.Open();
            return XDocument.Load(s);
        });

    public override void WriteTables(string path, IReadOnlyList<ITabularDataSource> tables)
    {
        using var file = File.Create(path);
        using var zip  = new ZipArchive(file, ZipArchiveMode.Create);

        // the mimetype comes first and uncompressed, so the file says what it is in its first bytes
        Put(zip, "mimetype", "application/vnd.oasis.opendocument.spreadsheet", CompressionLevel.NoCompression);
        Put(zip, "META-INF/manifest.xml", """
                                          <?xml version="1.0" encoding="UTF-8"?>
                                          <manifest:manifest xmlns:manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0" manifest:version="1.2">
                                            <manifest:file-entry manifest:full-path="/" manifest:media-type="application/vnd.oasis.opendocument.spreadsheet"/>
                                            <manifest:file-entry manifest:full-path="content.xml" manifest:media-type="text/xml"/>
                                          </manifest:manifest>
                                          """, CompressionLevel.Optimal);
        var content = zip.CreateEntry("content.xml", CompressionLevel.Optimal);
        using var s = content.Open();
        OpenDocumentSheets.Write(tables, false).Save(s);
    }

    private static void Put(ZipArchive zip, string name, string text, CompressionLevel level)
    {
        using var s = zip.CreateEntry(name, level).Open();
        s.Write(Encoding.UTF8.GetBytes(text));
    }
}

/// <summary>A flat OpenDocument spreadsheet (<c>.fods</c>, one XML file): a dialect of XML, and a table for each sheet.</summary>
[Singleton(typeof(IFileFormat))]
public sealed class FlatOpenDocumentSpreadsheetFormat()
    : DialectFileFormat<XmlFormat>("Flat OpenDocument Spreadsheet", "fods", "application/vnd.oasis.opendocument.spreadsheet"), ITableFile, ITableFileWriter, Diagramming.IBindableFormat
{
    public object? Bind(Uri uri) => TableBinding.Bind(this, uri);

    public bool HoldsSeveral => true;

    public IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null) => OpenDocumentSheets.Tables(path, () => XDocument.Load(path));

    public IEnumerable<ITabularDataSource> Read(FileStream stream) => OpenTables(stream.Name, this);

    public IEnumerable<DataVerb> GetSupportedVerbs() => [];

    public void WriteTables(string path, IReadOnlyList<ITabularDataSource> tables) => OpenDocumentSheets.Write(tables, true).Save(path);

    public void Write(Stream stream, IEnumerable<ITabularDataSource> documents) => OpenDocumentSheets.Write(documents.ToList(), true).Save(stream);
}
