using System.Globalization;
using System.IO;
using DuckDB.NET.Data;

namespace Silo.Providers.Format.Tables;

/// <summary>
///     The in-process DuckDB engine the table formats read and write with. Each use opens a connection of its own (in memory,
///     unless a database file is named) and closes it again, so nothing holds a file open between calls.
/// </summary>
/// <remarks>
///     Formats that are not built into DuckDB (Excel, Avro, SQLite, the GDAL formats of the spatial extension, Arrow) come
///     from DuckDB extensions, which DuckDB downloads into the user's profile the first time one is needed: reading such a
///     file needs the network once. A failure says which extension could not be had.
/// </remarks>
public static class DuckDb
{
    /// <summary>Opens a connection: in memory, or to the DuckDB database <paramref name="file" />.</summary>
    public static DuckDBConnection Open(string? file = null, bool readOnly = false)
    {
        string source = file is null ? ":memory:" : file;
        var    conn   = new DuckDBConnection($"Data Source={source}" + (readOnly ? ";ACCESS_MODE=READ_ONLY" : string.Empty));
        conn.Open();
        Execute(conn, "SET autoinstall_known_extensions = true; SET autoload_known_extensions = true;");
        return conn;
    }

    /// <summary>A SQL string literal.</summary>
    public static string Literal(string text) => "'" + text.Replace("'", "''") + "'";

    /// <summary>A SQL quoted identifier.</summary>
    public static string Id(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    /// <summary>Runs statements that return nothing.</summary>
    public static void Execute(DuckDBConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    ///     Loads an extension (installing it first if it is not yet there); <paramref name="community" /> for one from the
    ///     community repository.
    /// </summary>
    public static void Load(DuckDBConnection conn, string extension, bool community = false)
    {
        try
        {
            Execute(conn, $"INSTALL {extension}{(community ? " FROM community" : string.Empty)}; LOAD {extension};");
        }
        catch (DuckDBException ex)
        {
            throw new InvalidDataException($"The DuckDB extension \"{extension}\" could not be loaded (it is downloaded the first time it is used): {ex.Message}", ex);
        }
    }

    /// <summary>The first column of every row of a query, as text.</summary>
    public static List<string> Column(DuckDBConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        var       list   = new List<string>();
        while (reader.Read()) list.Add(Cell(reader.GetValue(0)));
        return list;
    }

    /// <summary>A whole query as column names and rows of text (for small results: summaries, metadata).</summary>
    public static (IReadOnlyList<string> Columns, List<IReadOnlyList<string>> Rows) Query(DuckDBConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader  = cmd.ExecuteReader();
        var       columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
        var       rows    = new List<IReadOnlyList<string>>();
        while (reader.Read())
        {
            var row = new string[reader.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = Cell(reader.GetValue(i));
            rows.Add(row);
        }

        return (columns, rows);
    }

    /// <summary>A value as the text a table cell shows: empty for NULL, invariant culture, ISO dates, hex for bytes.</summary>
    public static string Cell(object? value)
    {
        return value switch
               {
                   null or DBNull        => string.Empty,
                   string s              => s,
                   DateTime d            => d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
                   DateTimeOffset o      => o.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
                   DateOnly d            => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                   TimeOnly t            => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
                   byte[] b              => b.Length <= 64 ? "0x" + Convert.ToHexString(b) : "0x" + Convert.ToHexString(b, 0, 64) + "…",
                   bool b                => b ? "true" : "false",
                   IFormattable f        => f.ToString(null, CultureInfo.InvariantCulture),
                   System.Collections.IEnumerable e => "[" + string.Join(", ", e.Cast<object?>().Select(Cell)) + "]",
                   _                     => value.ToString() ?? string.Empty
               };
    }

    /// <summary>The names of the sheets of an Excel workbook (<c>.xlsx</c>, <c>.xlsm</c>), in order, read from the workbook part.</summary>
    public static IReadOnlyList<string> ExcelSheets(string path)
    {
        using var zip   = System.IO.Compression.ZipFile.OpenRead(path);
        var       entry = zip.GetEntry("xl/workbook.xml") ?? throw new InvalidDataException("The file is not an Excel workbook (it has no xl/workbook.xml).");
        using var s     = entry.Open();
        var       doc   = System.Xml.Linq.XDocument.Load(s);
        return doc.Descendants().Where(e => e.Name.LocalName == "sheet").Select(e => (string?)e.Attribute("name")).OfType<string>().ToList();
    }
}
