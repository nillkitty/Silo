using System.IO;
using Silo.Providers.Data.Source;

namespace Silo.Providers.Format.Tables;

/// <summary>
///     Which files hold tables and which formats tables can be written in: the table formats that are known
///     (<see cref="ITableFile" />, <see cref="ITableFileWriter" />), and DuckDB's reading of the text formats other classes
///     stand for (CSV, TSV, JSON, GeoJSON) and of SQLite databases named <c>.db</c>.
/// </summary>
public static class TableFiles
{
    private static readonly TextTableFormat[] TextFormats = [TextTableFormat.Csv, TextTableFormat.Tsv, TextTableFormat.Json, TextTableFormat.GeoJson];

    /// <summary>The format that reads the file's tables; null when the file holds none that can be read.</summary>
    public static ITableFile? ReaderFor(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;

        if (Formats.ForFile(path).OfType<ITableFile>().FirstOrDefault() is { } known) return known;
        if (TextFormats.FirstOrDefault(f => f.Claims(path)) is { } text) return text;

        if (Mail.TnefFormat.IsWinmail(path)) return Formats.Of<Mail.TnefFormat>();
        if (!File.Exists(path)) return null;
        if (Path.GetExtension(path).Equals(".db", StringComparison.OrdinalIgnoreCase) && SqliteDatabaseFormat.Sniff(path)) return Formats.Of<SqliteDatabaseFormat>();
        return Path.GetExtension(path).Length == 0 && Mail.MboxFormat.Sniff(path) ? Formats.Of<Mail.MboxFormat>() : null;
    }

    /// <summary>Whether the file holds tables a format here reads.</summary>
    public static bool HasTables(string? path) => ReaderFor(path) is not null;

    /// <summary>Every format tables can be written in, the known ones first.</summary>
    public static IReadOnlyList<ITableFileWriter> Writers =>
        Formats.All.OfType<ITableFileWriter>().Concat(TextFormats.Where(f => f.CanWrite)).ToList();

    /// <summary>The writer for a file name (by its extension); null when tables cannot be written in that format.</summary>
    public static ITableFileWriter? WriterFor(string? path) => string.IsNullOrEmpty(path) ? null : Writers.FirstOrDefault(w => w.Claims(path));

    /// <summary>The tables of the file; empty when it holds none that can be read.</summary>
    public static IReadOnlyList<ITabularDataSource> Open(string path, IDataProvider? owner = null) => ReaderFor(path)?.OpenTables(path, owner) ?? [];
}
