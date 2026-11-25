using System.IO;
using DuckDB.NET.Data;
using Silo.Contracts.ConnectorServices;
using Silo.Providers.Data.Source;
using Silo.Providers.Reflection;
using Telefrag.DI;

namespace Silo.Providers.Format.Tables;

/// <summary>A file format whose files DuckDB reads as tables, and (when <see cref="ITableFileWriter" />) writes.</summary>
public abstract class TableFileFormat(string displayName, string fileExtension, string contentType) : IFileFormat, ITableFile, Diagramming.IBindableFormat
{
    public object? Bind(Uri uri) => TableBinding.Bind(this, uri);

    public string DisplayName   { get; } = displayName;
    public string FileExtension { get; } = fileExtension;
    public string ContentType   { get; } = contentType;

    public abstract IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null);

    public IEnumerable<ITabularDataSource> Read(FileStream stream) => OpenTables(stream.Name, this);

    public IEnumerable<DataVerb> GetSupportedVerbs() => [];

    /// <summary>The table a whole file is (a Parquet file, say): named after the file.</summary>
    protected static IReadOnlyList<ITabularDataSource> One(IDataProvider? owner, string path, string from, Action<DuckDBConnection>? prepare = null)
    {
        return [new DuckDbTable(owner, Path.GetFileNameWithoutExtension(path), path, new TableQuery(from, prepare))];
    }

    public override string ToString() => DisplayName;
}

/// <summary>A <see cref="TableFileFormat" /> that tables can be written in too.</summary>
public abstract class WritableTableFileFormat(string displayName, string fileExtension, string contentType)
    : TableFileFormat(displayName, fileExtension, contentType), ITableFileWriter
{
    public virtual bool HoldsSeveral => false;

    public abstract void WriteTables(string path, IReadOnlyList<ITabularDataSource> tables);

    public void Write(Stream stream, IEnumerable<ITabularDataSource> documents)
    {
        var tables = documents.ToList();
        DuckDbWriter.ToStream(stream, this.Extensions().First(), temp => WriteTables(temp, tables));
    }
}

/// <summary>An Apache Parquet file: one table, columnar and typed.</summary>
[Singleton(typeof(IFileFormat))]
public sealed class ParquetFormat() : WritableTableFileFormat("Parquet File", "parquet,pq", "application/vnd.apache.parquet")
{
    public override IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null) =>
        One(owner, path, $"read_parquet({DuckDb.Literal(path)})");

    public override void WriteTables(string path, IReadOnlyList<ITabularDataSource> tables) =>
        DuckDbWriter.Copy(path, tables, "FORMAT parquet, COMPRESSION zstd");
}

/// <summary>JSON Lines: one JSON object per line, each a row.</summary>
[Singleton(typeof(IFileFormat))]
public sealed class JsonLinesFormat() : WritableTableFileFormat("JSON Lines", "jsonl,ndjson", "application/x-ndjson")
{
    public override IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null) =>
        One(owner, path, $"read_json({DuckDb.Literal(path)}, format = 'newline_delimited')");

    public override void WriteTables(string path, IReadOnlyList<ITabularDataSource> tables) =>
        DuckDbWriter.Copy(path, tables, "FORMAT json");
}

/// <summary>An Apache Avro object container file (read with DuckDB's <c>avro</c> extension).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class AvroFormat() : TableFileFormat("Avro File", "avro", "application/avro")
{
    public override IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null) =>
        One(owner, path, $"read_avro({DuckDb.Literal(path)})", c => DuckDb.Load(c, "avro"));
}

/// <summary>An Apache Arrow IPC file or stream, also called Feather (read with the community <c>nanoarrow</c> extension).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class ArrowFormat() : TableFileFormat("Arrow IPC File", "arrow,feather,arrows", "application/vnd.apache.arrow.file")
{
    public override IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null) =>
        One(owner, path, $"read_arrow({DuckDb.Literal(path)})", c => DuckDb.Load(c, "nanoarrow", true));
}

/// <summary>An Excel workbook: a table for each sheet (read and written with DuckDB's <c>excel</c> extension; a written workbook has one sheet).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class ExcelWorkbookFormat() : WritableTableFileFormat("Excel Workbook", "xlsx,xlsm", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
{
    public override IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null)
    {
        return DuckDb.ExcelSheets(path)
                     .Select(sheet => (ITabularDataSource)new DuckDbTable(owner, sheet, path,
                                                                          new TableQuery($"read_xlsx({DuckDb.Literal(path)}, sheet = {DuckDb.Literal(sheet)}, header = true)",
                                                                                         c => DuckDb.Load(c, "excel"))))
                     .ToList();
    }

    public override void WriteTables(string path, IReadOnlyList<ITabularDataSource> tables)
    {
        string sheet = tables.Count > 0 && tables[0].CanonicalName is { Length: > 0 } n ? n : "Sheet1";
        DuckDbWriter.Copy(path, tables, $"FORMAT xlsx, HEADER true, SHEET {DuckDb.Literal(sheet[..Math.Min(31, sheet.Length)])}", c => DuckDb.Load(c, "excel"));
    }
}

/// <summary>A database file attached to DuckDB: a table for each of its tables and views.</summary>
public abstract class DatabaseTableFormat(string displayName, string fileExtension, string contentType, string attachType)
    : WritableTableFileFormat(displayName, fileExtension, contentType)
{
    public override bool HoldsSeveral => true;

    /// <summary>The <c>TYPE</c> of the <c>ATTACH</c> (empty for a DuckDB database).</summary>
    protected string AttachType { get; } = attachType;

    public override IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null)
    {
        string alias   = "src_" + (uint)StringComparer.OrdinalIgnoreCase.GetHashCode(Path.GetFullPath(path));
        var    prepare = Attach(path, alias);

        using var conn = DuckDb.Open();
        prepare(conn);
        var (_, rows) = DuckDb.Query(conn, $"""
                                            SELECT schema_name, table_name FROM duckdb_tables() WHERE database_name = {DuckDb.Literal(alias)}
                                            UNION ALL
                                            SELECT schema_name, view_name FROM duckdb_views() WHERE database_name = {DuckDb.Literal(alias)} AND NOT internal
                                            ORDER BY 1, 2
                                            """);
        bool oneSchema = rows.Select(r => r[0]).Distinct().Count() <= 1;
        return rows.Select(r => (ITabularDataSource)new DuckDbTable(owner, oneSchema ? r[1] : $"{r[0]}.{r[1]}", path,
                                                                    new TableQuery($"{DuckDb.Id(alias)}.{DuckDb.Id(r[0])}.{DuckDb.Id(r[1])}", prepare), r[0]))
                   .ToList();
    }

    public override void WriteTables(string path, IReadOnlyList<ITabularDataSource> tables)
    {
        DuckDbWriter.Database(path, tables, AttachType.Length == 0 ? string.Empty : "TYPE " + AttachType, PrepareWrite);
    }

    /// <summary>What a connection needs before it can write the format (an extension).</summary>
    protected virtual void PrepareWrite(DuckDBConnection conn)
    {
    }

    private Action<DuckDBConnection> Attach(string path, string alias)
    {
        string options = AttachType.Length == 0 ? "READ_ONLY" : $"TYPE {AttachType}, READ_ONLY";
        return conn =>
        {
            PrepareWrite(conn);
            DuckDb.Execute(conn, $"ATTACH IF NOT EXISTS {DuckDb.Literal(Path.GetFullPath(path))} AS {DuckDb.Id(alias)} ({options})");
        };
    }
}

/// <summary>A DuckDB database file.</summary>
[Singleton(typeof(IFileFormat))]
public sealed class DuckDbDatabaseFormat() : DatabaseTableFormat("DuckDB Database", "duckdb,ddb", "application/vnd.duckdb", string.Empty);

/// <summary>A SQLite database file (read and written with DuckDB's <c>sqlite</c> extension).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class SqliteDatabaseFormat() : DatabaseTableFormat("SQLite Database", "sqlite,sqlite3,db3,s3db,sl3", "application/vnd.sqlite3", "sqlite")
{
    /// <summary>Whether the file starts the way every SQLite database does (for <c>.db</c> files, which may be anything).</summary>
    public static bool Sniff(string path)
    {
        try
        {
            Span<byte> head = stackalloc byte[16];
            using var  file = File.OpenRead(path);
            return file.Read(head) == 16 && head.SequenceEqual("SQLite format 3\0"u8);
        }
        catch (IOException)
        {
            return false;
        }
    }

    protected override void PrepareWrite(DuckDBConnection conn) => DuckDb.Load(conn, "sqlite");
}

/// <summary>
///     Tables in a file of a format another class of the application already stands for (CSV, TSV, JSON, GeoJSON), read
///     and written by DuckDB. These are not listed among the formats (the other class is); <see cref="TableFiles" /> uses
///     them.
/// </summary>
public sealed class TextTableFormat(string displayName, string fileExtension, string contentType, string reader, string? copyOptions, bool spatial = false)
    : IFileFormat, ITableFile, ITableFileWriter
{
    public static readonly TextTableFormat Csv     = new("CSV File", "csv", "text/csv", "read_csv({0}, header = true)", "FORMAT csv, HEADER true");
    public static readonly TextTableFormat Tsv     = new("TSV File", "tsv,tab", "text/tab-separated-values", "read_csv({0}, header = true, delim = '\t')", "FORMAT csv, HEADER true, DELIMITER '\t'");
    public static readonly TextTableFormat Json    = new("JSON File", "json", "application/json", "read_json_auto({0})", "FORMAT json, ARRAY true");
    public static readonly TextTableFormat GeoJson = new("GeoJSON File", "geojson", "application/geo+json", "ST_Read({0})", null, true);

    public string DisplayName   { get; } = displayName;
    public string FileExtension { get; } = fileExtension;
    public string ContentType   { get; } = contentType;
    public bool   HoldsSeveral  => false;
    public bool   CanWrite      => copyOptions is not null;

    public IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null)
    {
        Action<DuckDBConnection>? prepare = spatial ? c => DuckDb.Load(c, "spatial") : null;
        return [new DuckDbTable(owner, Path.GetFileNameWithoutExtension(path), path, new TableQuery(string.Format(reader, DuckDb.Literal(path)), prepare))];
    }

    public IEnumerable<ITabularDataSource> Read(FileStream stream) => OpenTables(stream.Name, this);

    public IEnumerable<DataVerb> GetSupportedVerbs() => [];

    public void WriteTables(string path, IReadOnlyList<ITabularDataSource> tables)
    {
        if (copyOptions is null) throw new NotSupportedException($"{DisplayName}s are not written here.");
        DuckDbWriter.Copy(path, tables, copyOptions);
    }

    public void Write(Stream stream, IEnumerable<ITabularDataSource> documents)
    {
        var tables = documents.ToList();
        DuckDbWriter.ToStream(stream, this.Extensions().First(), temp => WriteTables(temp, tables));
    }

    public override string ToString() => DisplayName;
}
