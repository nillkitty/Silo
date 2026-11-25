using Silo.Providers.Data;
using Silo.Providers.Data.Source;

namespace Silo.Providers.Format.Tables;

/// <summary>The result of a query, as a table (read again on each ask).</summary>
public sealed class TableResult(string name, Uri uri, Func<(IReadOnlyList<string> Columns, List<IReadOnlyList<string>> Rows)> run) : ITabularDataSource
{
    private (IReadOnlyList<string> Columns, List<IReadOnlyList<string>> Rows)? _last;

    public string         CanonicalName   { get; } = name;
    public Uri            DataSourceUri   { get; } = uri;
    public string?        DefaultAlias    => TableUris.Alias(CanonicalName);
    public string?        LocalNamespace  => null;
    public string?        NativeNamespace => null;
    public IDataProvider? Provider        => null;
    public Origin         Origin          => Origin.Unknown;

    public IReadOnlyList<string> ColumnNames => (_last ??= run()).Columns;

    public IEnumerable<IReadOnlyList<string>> GetRows()
    {
        _last = run();
        return _last.Value.Rows;
    }
}

/// <summary>Tables as data a bound diagram node reads: one table as an array of row objects, several as an object of them by name.</summary>
public static class TableBinding
{
    public static Newtonsoft.Json.Linq.JToken? Bind(ITableFile format, Uri uri)
    {
        if (!uri.IsFile) return null;

        var tables = format.OpenTables(uri.LocalPath);
        if (tables.Count == 1) return Rows(tables[0]);

        var all = new Newtonsoft.Json.Linq.JObject();
        foreach (var t in tables) all[t.CanonicalName] = Rows(t);
        return all;
    }

    private static Newtonsoft.Json.Linq.JArray Rows(ITabularDataSource table)
    {
        var columns = table.ColumnNames;
        return new Newtonsoft.Json.Linq.JArray(table.GetRows().Take(10_000).Select(r =>
        {
            var o = new Newtonsoft.Json.Linq.JObject();
            for (var i = 0; i < columns.Count; i++) o[columns[i]] = i < r.Count ? r[i] : string.Empty;
            return o;
        }));
    }
}
