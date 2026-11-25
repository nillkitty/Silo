using System.IO;
using DuckDB.NET.Data;
using Silo.Providers.Data;
using Silo.Providers.Data.Source;
using Silo.Providers.Document;

namespace Silo.Providers.Format.Tables;

/// <summary>A file format whose files hold tables: each one something <c>SELECT * FROM</c> reads.</summary>
public interface ITableFile : IDocumentProvider<ITabularDataSource>
{
    /// <summary>The tables of the file at <paramref name="path" />, in the order the file has them; <paramref name="owner" /> is their provider.</summary>
    IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null);
}

/// <summary>A file format tables can be written in (the other half of <see cref="ITableFile" />).</summary>
public interface ITableFileWriter : IDocumentWriter<ITabularDataSource>
{
    /// <summary>Whether a file of the format holds more than one table (a database); otherwise only the first is written.</summary>
    bool HoldsSeveral { get; }

    /// <summary>Writes the tables to a new file at <paramref name="path" /> (replacing any file there).</summary>
    void WriteTables(string path, IReadOnlyList<ITabularDataSource> tables);
}

/// <summary>How a table is reached in DuckDB: what to run first on a new connection, and what goes after <c>FROM</c>.</summary>
/// <param name="From">The table expression (<c>read_parquet('a.parquet')</c>, <c>db."main"."orders"</c>).</param>
/// <param name="Prepare">Loads extensions and attaches databases on a connection; it must be safe to run twice on one.</param>
public sealed record TableQuery(string From, Action<DuckDBConnection>? Prepare = null);

/// <summary>
///     A table DuckDB reads: a Parquet, Avro or Excel file, a table of a DuckDB or SQLite database, a layer of a GDAL file. The
///     rows are read from the file each time they are asked for; spatial columns come out as WKT.
/// </summary>
public sealed class DuckDbTable : ITabularDataSource, Diagramming.INotifySourceChanged
{
    private readonly FileChangeNotifier     _file;
    private          IReadOnlyList<string>? _columns;
    private          string?                _select;

    public DuckDbTable(IDataProvider? provider, string name, string path, TableQuery query, string? nativeNamespace = null)
    {
        Provider        = provider;
        CanonicalName   = name;
        FilePath        = Path.GetFullPath(path);
        Query           = query;
        NativeNamespace = nativeNamespace;
        DataSourceUri   = TableUris.For(FilePath, name);
        DefaultAlias    = TableUris.Alias(name);

        // a rewritten file may have other columns: they are described again
        _file = new FileChangeNotifier(FilePath, () =>
                                                 {
                                                     _columns = null;
                                                     _select  = null;
                                                 });
    }

    /// <summary>Raised (on a pool thread) when the file the table is in changes, so a live diagram reads it again at once instead of polling.</summary>
    public event System.Action? Changed
    {
        add => _file.Add(value);
        remove => _file.Remove(value);
    }

    /// <summary>The file the table is in.</summary>
    public string FilePath { get; }

    /// <summary>How DuckDB reaches it.</summary>
    public TableQuery Query { get; }

    public string         CanonicalName   { get; }
    public Uri            DataSourceUri   { get; }
    public string?        DefaultAlias    { get; }
    public string?        LocalNamespace  => Path.GetFileName(FilePath);
    public string?        NativeNamespace { get; }
    public IDataProvider? Provider        { get; }
    public Origin         Origin          => Origin.Unknown;

    public IReadOnlyList<string> ColumnNames
    {
        get
        {
            if (_columns is not null) return _columns;

            using var conn = DuckDb.Open();
            _ = SelectSql(conn);
            return _columns!;
        }
    }

    public IEnumerable<IReadOnlyList<string>> GetRows()
    {
        using var conn = DuckDb.Open();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = SelectSql(conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var row = new string[reader.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = DuckDb.Cell(reader.GetValue(i));
            yield return row;
        }
    }

    /// <summary>
    ///     Readies <paramref name="conn" /> for the table and returns the <c>SELECT</c> that reads it, with every spatial column
    ///     turned into WKT text.
    /// </summary>
    public string SelectSql(DuckDBConnection conn)
    {
        Query.Prepare?.Invoke(conn);
        if (_select is not null) return _select;

        var (_, rows) = DuckDb.Query(conn, $"DESCRIBE SELECT * FROM {Query.From}");
        var names     = rows.Select(r => r[0]).ToList();
        var parts     = rows.Select(r => r[1].StartsWith("GEOMETRY", StringComparison.OrdinalIgnoreCase) ? $"ST_AsText({DuckDb.Id(r[0])}) AS {DuckDb.Id(r[0])}" : DuckDb.Id(r[0]));
        _columns = names;
        return _select = $"SELECT {string.Join(", ", parts)} FROM {Query.From}";
    }

    /// <summary>The query a person would write for the table, to copy into a SQL editor.</summary>
    public string DisplaySql => $"SELECT * FROM {Query.From};";

    public override string ToString() => CanonicalName;
}

/// <summary>The URIs of tables in files: <c>tables:</c> and the file's path, with the table in the fragment.</summary>
public static class TableUris
{
    public const string Scheme = "tables";

    /// <summary>The URI of the file, or of one of its tables.</summary>
    public static Uri For(string path, string? table = null)
    {
        var builder = new UriBuilder(new Uri(Path.GetFullPath(path))) { Scheme = Scheme };
        if (table is { Length: > 0 }) builder.Fragment = Uri.EscapeDataString(table);
        return builder.Uri;
    }

    /// <summary>A short name for the table in a query: its letters and digits, starting with a letter.</summary>
    public static string Alias(string name)
    {
        var chars = name.Where(char.IsLetterOrDigit).Take(24).ToArray();
        string alias = new string(chars).ToLowerInvariant();
        return alias.Length == 0 || char.IsDigit(alias[0]) ? "t" + alias : alias;
    }
}

/// <summary>Writes tables with DuckDB.</summary>
public static class DuckDbWriter
{
    /// <summary>
    ///     Makes <paramref name="table" /> readable on <paramref name="conn" /> and returns the <c>SELECT</c> that reads it: a
    ///     DuckDB table as itself (keeping its column types), any other one copied in as text columns named
    ///     <paramref name="name" />.
    /// </summary>
    public static string Stage(DuckDBConnection conn, ITabularDataSource table, string name)
    {
        if (table is DuckDbTable duck) return duck.SelectSql(conn);

        var columns = UniqueNames(table.ColumnNames);
        DuckDb.Execute(conn, $"CREATE OR REPLACE TEMP TABLE {DuckDb.Id(name)} ({string.Join(", ", columns.Select(c => DuckDb.Id(c) + " VARCHAR"))})");
        using (var appender = conn.CreateAppender(name))
        {
            foreach (var row in table.GetRows())
            {
                var r = appender.CreateRow();
                for (var i = 0; i < columns.Count; i++) r.AppendValue(i < row.Count ? row[i] : null);
                r.EndRow();
            }
        }

        return $"SELECT * FROM {DuckDb.Id(name)}";
    }

    /// <summary>Writes the first table with <c>COPY ... TO</c>, <paramref name="options" /> being the <c>COPY</c> options (<c>FORMAT parquet</c>).</summary>
    public static void Copy(string path, IReadOnlyList<ITabularDataSource> tables, string options, Action<DuckDBConnection>? prepare = null)
    {
        if (tables.Count == 0) throw new InvalidDataException("There is no table to write.");

        Replace(path, target =>
        {
            using var conn = DuckDb.Open();
            prepare?.Invoke(conn);
            string select = Stage(conn, tables[0], "t0");
            DuckDb.Execute(conn, $"COPY ({select}) TO {DuckDb.Literal(target)} ({options})");
        });
    }

    /// <summary>Writes every table into a new database attached with <paramref name="attachOptions" /> (empty for DuckDB, <c>TYPE sqlite</c>).</summary>
    public static void Database(string path, IReadOnlyList<ITabularDataSource> tables, string attachOptions, Action<DuckDBConnection>? prepare = null)
    {
        Replace(path, target =>
        {
            using var conn = DuckDb.Open();
            prepare?.Invoke(conn);
            DuckDb.Execute(conn, $"ATTACH {DuckDb.Literal(target)} AS out_db{(attachOptions.Length > 0 ? " (" + attachOptions + ")" : string.Empty)}");
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < tables.Count; i++)
            {
                string name   = Unique(tables[i].CanonicalName is { Length: > 0 } n ? n : "table" + (i + 1), used);
                string select = Stage(conn, tables[i], "stage" + i);
                DuckDb.Execute(conn, $"CREATE TABLE out_db.{DuckDb.Id(name)} AS {select}");
            }

            DuckDb.Execute(conn, "DETACH out_db");
        });
    }

    /// <summary>Writes through a temporary file beside <paramref name="path" /> that only then takes its place.</summary>
    private static void Replace(string path, Action<string> write)
    {
        string full = Path.GetFullPath(path);
        string temp = Path.Combine(Path.GetDirectoryName(full)!, $".{Path.GetFileNameWithoutExtension(full)}.{Guid.NewGuid():N}{Path.GetExtension(full)}");
        try
        {
            write(temp);
            File.Move(temp, full, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            if (File.Exists(temp + ".wal")) File.Delete(temp + ".wal");
        }
    }

    /// <summary>Writes to a stream by way of a temporary file (DuckDB writes files, not streams).</summary>
    public static void ToStream(Stream stream, string extension, Action<string> write)
    {
        string temp = Path.Combine(Path.GetTempPath(), "silo-" + Guid.NewGuid().ToString("N") + "." + extension.TrimStart('.'));
        try
        {
            write(temp);
            using var file = File.OpenRead(temp);
            file.CopyTo(stream);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static IReadOnlyList<string> UniqueNames(IReadOnlyList<string> names)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return names.Select((n, i) => Unique(string.IsNullOrWhiteSpace(n) ? "column" + (i + 1) : n, used)).ToList();
    }

    private static string Unique(string name, ISet<string> used)
    {
        string candidate = name;
        for (var i = 2; !used.Add(candidate); i++) candidate = $"{name}_{i}";
        return candidate;
    }
}
