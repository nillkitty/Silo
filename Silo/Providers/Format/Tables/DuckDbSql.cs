using System.Text;
using DuckDB.NET.Data;
using Silo.Providers.Data.Shape;
using Silo.Providers.Script;
using Telefrag.DI;

namespace Silo.Providers.Format.Tables;

/// <summary>
///     SQL run in process by DuckDB (<c>.sql</c>): a context is one in-memory database that lives as long as the context, so
///     tables made by one script are there for the next. A script reads files straight from disk
///     (<c>SELECT * FROM 'sales.parquet'</c>, <c>read_xlsx(...)</c>, <c>ATTACH 'app.sqlite'</c>); each result comes out as a table,
///     and the last one is the script's value. Variables added to the context are DuckDB variables (<c>getvariable('name')</c>).
/// </summary>
[Transient(typeof(IScriptProvider))]
public sealed partial class DuckDbSql : IScriptProvider, IInProcScriptHost
{
    public string? DisplayName       => "SQL (DuckDB)";
    public string  FileExtension     => "sql";
    public string  ContentType       => "application/sql";
    public string? InlineArgTemplate => null;

    public IScriptContext CreateContext() => new DuckDbSqlContext();

    private sealed partial class DuckDbSqlContext : ScriptContextBase
    {
        private const int ShownRows = 100;

        private readonly DuckDBConnection _conn = DuckDb.Open();
        private readonly object           _lock = new();

        public override bool AddVariable(string name, object value)
        {
            string literal = value switch
                             {
                                 bool b                    => b ? "true" : "false",
                                 sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal
                                                           => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!,
                                 _                         => DuckDb.Literal(value.ToString() ?? string.Empty)
                             };
            DuckDb.Execute(_conn, $"SET VARIABLE {DuckDb.Id(name.TrimStart('$', '@'))} = {literal}");
            return true;
        }

        protected override Task<ScriptResult> ExecuteAsync(string script, CancellationToken cancel)
        {
            // one user of the connection at a time: a run, or the assist (see DuckDbSql.Assist.cs)
            lock (_lock) return Execute(script, cancel);
        }

        private Task<ScriptResult> Execute(string script, CancellationToken cancel)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = script;
            using var registration = cancel.Register(() => cmd.Cancel());
            using var reader       = cmd.ExecuteReader();

            TableResult? last = null;
            var          set  = 0;
            do
            {
                if (reader.FieldCount == 0) continue;

                var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
                var rows    = new List<IReadOnlyList<string>>();
                while (reader.Read())
                {
                    var row = new string[reader.FieldCount];
                    for (var i = 0; i < row.Length; i++) row[i] = DuckDb.Cell(reader.GetValue(i));
                    rows.Add(row);
                }

                var copy = rows;
                last = new TableResult($"Result {++set}", new Uri($"silo:duckdb/result/{set}"), () => (columns, copy));
                RaiseObject(last);
                RaiseText(Render(columns, rows));
            } while (reader.NextResult());

            return Task.FromResult(ScriptResult.Ok(last));
        }

        private static string Render(IReadOnlyList<string> columns, List<IReadOnlyList<string>> rows)
        {
            var text = new StringBuilder().AppendLine(string.Join(" | ", columns));
            foreach (var row in rows.Take(ShownRows)) text.AppendLine(string.Join(" | ", row));
            if (rows.Count > ShownRows) text.AppendLine($"... {rows.Count - ShownRows:N0} more row(s)");
            return text.Append($"({rows.Count:N0} row(s))").ToString();
        }

        public override void Dispose()
        {
            _conn.Dispose();
            base.Dispose();
        }
    }
}

/// <summary>A DuckDB type: a built-in one, or one a database defines (an enum, say).</summary>
public sealed record DuckDbType(string Name, string Logical, string? Category, DataKind Kind, DataShape Shape) : IType
{
    public Uri    Namespace => new("duckdb:types");
    public string Prefix    => DuckDbTypeProvider.Prefix;
    public Uri    Uri       => new($"duckdb:types/{Uri.EscapeDataString(Name)}");
}

/// <summary>
///     The types of SQL as DuckDB has them (<c>duckdb:INTEGER</c>, <c>duckdb:TIMESTAMP WITH TIME ZONE</c>, <c>duckdb:STRUCT</c>),
///     read from DuckDB's own catalog, and the DuckDB type a .NET type is stored as.
/// </summary>
[Singleton(typeof(ITypeProvider))]
public sealed class DuckDbTypeProvider : ITypeProvider
{
    public const string Prefix = "duckdb";

    private static readonly Lazy<IReadOnlyDictionary<string, DuckDbType>> Types = new(Load);

    private static readonly Dictionary<Type, string> FromClr = new()
                                                               {
                                                                   [typeof(bool)]           = "BOOLEAN", [typeof(sbyte)]   = "TINYINT", [typeof(byte)] = "UTINYINT",
                                                                   [typeof(short)]          = "SMALLINT", [typeof(ushort)] = "USMALLINT", [typeof(int)] = "INTEGER",
                                                                   [typeof(uint)]           = "UINTEGER", [typeof(long)]   = "BIGINT", [typeof(ulong)] = "UBIGINT",
                                                                   [typeof(float)]          = "FLOAT", [typeof(double)]    = "DOUBLE", [typeof(decimal)] = "DECIMAL",
                                                                   [typeof(string)]         = "VARCHAR", [typeof(Guid)]    = "UUID", [typeof(byte[])] = "BLOB",
                                                                   [typeof(DateTime)]       = "TIMESTAMP", [typeof(DateTimeOffset)] = "TIMESTAMP WITH TIME ZONE",
                                                                   [typeof(DateOnly)]       = "DATE", [typeof(TimeOnly)] = "TIME", [typeof(TimeSpan)] = "INTERVAL",
                                                                   [typeof(System.Numerics.BigInteger)] = "HUGEINT"
                                                               };

    public string? DisplayName => "DuckDB Types";

    /// <summary>Every type DuckDB knows.</summary>
    public static IReadOnlyCollection<DuckDbType> All => Types.Value.Values.ToList();

    public IType? Lookup(TypeLookup lookup)
    {
        if (!string.Equals(lookup.Prefix, Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        return Types.Value.TryGetValue(lookup.Name.Trim(), out var type) ? type : null;
    }

    public IType? Lookup(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return FromClr.TryGetValue(t, out var name) && Types.Value.TryGetValue(name, out var found) ? found : null;
    }

    private static IReadOnlyDictionary<string, DuckDbType> Load()
    {
        var map = new Dictionary<string, DuckDbType>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var conn = DuckDb.Open();
            var (_, rows) = DuckDb.Query(conn, "SELECT DISTINCT type_name, logical_type, type_category FROM duckdb_types() ORDER BY 1");
            foreach (var r in rows)
            {
                var (kind, shape) = r[1] switch
                                    {
                                        "STRUCT" or "MAP" or "UNION" => (DataKind.Structural, DataShape.Object),
                                        "LIST" or "ARRAY"            => (DataKind.Structural, DataShape.Linear),
                                        "ENUM"                       => (DataKind.Nominal, DataShape.Scalar),
                                        _                            => (DataKind.Open, DataShape.Scalar)
                                    };
                map.TryAdd(r[0], new DuckDbType(r[0].ToUpperInvariant(), r[1], r[2].Length == 0 ? null : r[2], kind, shape));
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Reading DuckDB's types failed");
        }

        return map;
    }
}
