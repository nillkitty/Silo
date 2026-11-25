using System.IO;
using Silo.Providers.Conversion;
using Silo.Providers.Reflection;
using Telefrag.DI;

namespace Silo.Providers.Format.Tables;

/// <summary>
///     Turns a file of tables into another format tables are written in, with DuckDB: Parquet, CSV, JSON Lines, Excel, a DuckDB
///     or SQLite database... from any of those, Avro, Arrow, GeoPackage, KML, shapefiles and the rest. A database target gets
///     every table; any other gets the first.
/// </summary>
[Singleton(typeof(IFileConverter))]
public sealed class TableConverter : IFileConverter
{
    public string DisplayName => "Tables (DuckDB)";

    public IFileFormat? SourceFormat(string input) => TableFiles.ReaderFor(input) as IFileFormat;

    public IReadOnlyList<IFileFormat> TargetsFor(string input)
    {
        if (TableFiles.ReaderFor(input) is null) return [];

        string ext = Path.GetExtension(input).TrimStart('.');
        return TableFiles.Writers.Where(w => !w.Extensions().Contains(ext, StringComparer.OrdinalIgnoreCase)).Cast<IFileFormat>().ToList();
    }

    public IReadOnlyList<string> Inspect(string input)
    {
        var tables = TableFiles.Open(input);
        return tables.Select(t => $"{t.CanonicalName}: {t.ColumnNames.Count} columns ({string.Join(", ", t.ColumnNames.Take(8))}{(t.ColumnNames.Count > 8 ? ", ..." : string.Empty)})").ToList();
    }

    public FileConversion Convert(string input, IFileFormat target, string output, CancellationToken cancel = default)
    {
        var writer = target as ITableFileWriter ?? TableFiles.WriterFor(output) ?? throw new NotSupportedException($"Tables are not written as {target.DisplayName}.");
        var tables = TableFiles.Open(input);
        if (tables.Count == 0) throw new InvalidDataException($"{Path.GetFileName(input)} holds no table.");

        cancel.ThrowIfCancellationRequested();
        writer.WriteTables(output, tables);

        var notes = new List<string>();
        if (!writer.HoldsSeveral && tables.Count > 1)
            notes.Add($"Only the first table ({tables[0].CanonicalName}) was written; {writer.DisplayName} files hold one. The others: {string.Join(", ", tables.Skip(1).Select(t => t.CanonicalName))}.");
        else notes.Add($"{tables.Count} table(s) written.");
        return new FileConversion(output, notes);
    }
}
