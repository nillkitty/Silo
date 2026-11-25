using System.Text;
using Microsoft.Win32;
using Serilog;
using Silo.Connectors.Containers;
using Silo.Connectors.Virtual;
using Silo.Contracts.ConnectorServices;
using Silo.Contracts.UI;
using Silo.Providers;
using Silo.Providers.Data.Source;
using Silo.Providers.Diagramming;
using Silo.Providers.Format;
using Silo.Providers.Format.Tables;
using Silo.Providers.Reflection;
using Silo.Ui.Windows.Connecting;
using Silo.ViewModel;
using Telefrag.DI;
using IOFile = System.IO.File;

namespace Silo.Connectors.Tables;

/// <summary>
///     Opens a file that holds tables -- Parquet, Avro, Arrow, JSON Lines, an Excel or OpenDocument workbook, a DuckDB or SQLite
///     database, a GeoPackage, shapefile, KML or GPX file, or CSV, TSV and JSON -- as a connection: a node for each table, which
///     shows its rows and can be exported to any format tables are written in. The location is the file's path or a
///     <c>tables:</c> URI (see <see cref="TableUris" />).
/// </summary>
[Singleton(typeof(IConnector))]
public class TableFileConnector : IConnector, IUriConnector, IConnectorUi
{
    public ConnectorSetupFlags Flags     => ConnectorSetupFlags.Connectionless;
    public Exception?          LastError { get; private set; }
    public List<object>        Metadata  { get; } = [];

    public string DisplayName => "Table File";

    public string? Description => "The tables in a Parquet, Avro, Excel, DuckDB, SQLite, GeoPackage, KML, CSV or other data file";

    public IConnection CreateConnection(ConnectionRequest crq)
    {
        string path = ContainerUris.PathOf(crq.Required().RequestedUri) ?? throw new NotSupportedException("The request names no file.");
        if (!IOFile.Exists(path)) throw new FileNotFoundException($"\"{path}\" was not found.", path);
        if (TableFiles.ReaderFor(path) is null) throw new NotSupportedException($"\"{Path.GetFileName(path)}\" holds no tables this connector reads.");

        return new TableFileConnection(this, path, crq.DisplayName);
    }

    public Type GetStateType() => typeof(object);

    public IConnectionState GetState(object context) => Connectors.ConnectionState.Default;

    public UriSchemeScope HandlesScheme(string scheme)
    {
        return string.Equals(scheme, TableUris.Scheme, StringComparison.OrdinalIgnoreCase) ? UriSchemeScope.Private :
               string.Equals(scheme, Uri.UriSchemeFile, StringComparison.OrdinalIgnoreCase) ? UriSchemeScope.AdHoc : UriSchemeScope.Unknown;
    }

    public string? Validate(Uri uri)
    {
        string? path = ContainerUris.PathOf(uri);
        if (path is null) return "That does not name a file.";
        if (!IOFile.Exists(path)) return $"\"{path}\" does not exist.";
        return TableFiles.HasTables(path) ? null : $"\"{Path.GetFileName(path)}\" holds no tables this connector reads.";
    }

    public IConnectorSetup CreateSetup(ConnectorSetupContext context)
    {
        return new UriFieldSetup(this, Check, "Table file",
                                 "Examples:  C:\\Data\\sales.parquet    D:\\maps\\parcels.gpkg    C:\\Reports\\budget.xlsx    C:\\Apps\\data.sqlite",
                                 pickers: [new UriPicker("Browse...", Pick)]);
    }

    private UriCheck Check(string? text)
    {
        return ContainerUris.Check(text, TableUris.Scheme, this,
                                   path => TableFiles.HasTables(path) ? null : $"\"{Path.GetFileName(path)}\" holds no tables this connector reads.");
    }

    private static string? Pick(Window? owner)
    {
        var readers = Formats.All.OfType<ITableFile>().OfType<IFileFormat>().ToList();
        var open    = new OpenFileDialog { Title = "Open a file of tables", Filter = Formats.Filter(readers, "Table files", true), CheckFileExists = true };
        return (owner is null ? open.ShowDialog() : open.ShowDialog(owner)) is true ? open.FileName : null;
    }
}

/// <summary>
///     A file of tables opened as a connection: the file, expanded, with a node for each of its tables. As a data provider it is
///     flat (every table) and, for a database with several schemas, a tree of them (<see cref="IHierarchicalDataProvider" />,
///     what a bound diagram walks). It tells when the file changes (<see cref="INotifySourceChanged" />), and then reads its
///     tables again.
/// </summary>
public sealed class TableFileConnection : IConnection, INodeProvider<string>, IFlatDataProvider, IHierarchicalDataProvider, INotifySourceChanged,
                                          INodeDetails, INodeViewProvider, ICommandProvider
{
    private readonly FileChangeNotifier                 _file;
    private          IReadOnlyList<ITabularDataSource>? _tables;

    public TableFileConnection(IConnector connector, string path, string? displayText)
    {
        Connector   = connector.Required();
        FilePath    = Path.GetFullPath(path);
        DisplayText = displayText;
        _file       = new FileChangeNotifier(FilePath, () => _tables = null); // tables may have come or gone
    }

    /// <summary>Raised (on a pool thread) when the file changes.</summary>
    public event Action? Changed
    {
        add => _file.Add(value);
        remove => _file.Remove(value);
    }

    /// <summary>The file.</summary>
    public string FilePath { get; }

    /// <summary>The tables of the file (read when first asked for).</summary>
    public IReadOnlyList<ITabularDataSource> Tables => _tables ??= TableFiles.Open(FilePath, this);

    // ---- the connection --------------------------------------------------------------------------------------

    public bool?        ConnectionState  => null;
    public IConnector   Connector        { get; }
    public string?      DisplayText      { get; set; }
    public bool         IsInTree         => Node?.IsVisible ?? false;
    public List<object> Metadata         { get; } = [];
    public SiloNode?    Node             { get; private set; }
    public string?      PersistentConfig => null;
    public object?      State            => null;
    public string?      TempConfig       => null;
    public Container    Components       { get; } = new(Guid.NewGuid().ToString());

    public string? GetHostname() => Uri.TryCreate(FilePath, UriKind.Absolute, out var uri) && uri.IsUnc ? uri.Host : ".";

    public Task<bool> Connect(CancellationToken cancel = default) => Task.FromResult(true);

    public Task<bool> Disconnect() => Task.FromResult(false);

    public Task<bool> Remove() => Task.FromResult(true);

    public Window? BuildWindow() => null;

    public Task InitAsync(ConnectContext context) => Task.CompletedTask;

    public void InitProvider(IReceiver<Container> receiver) => receiver.Required().Receiver(Components);

    // ---- the node --------------------------------------------------------------------------------------------

    public string? Data => FilePath;

    public SiloNode? GetNode()
    {
        return Node ??= new TableNode(this, DisplayText is { Length: > 0 } name ? name : Path.GetFileName(FilePath), TableUris.For(FilePath), TableIcons.File, TypeName, 1, LoadTablesAsync);
    }

    private async Task<IReadOnlyList<SiloNode>> LoadTablesAsync(CancellationToken cancel)
    {
        var tables = await Task.Run(() => Tables, cancel);
        return tables.Select(t => (SiloNode)new TableNode(new TableModel(t), t.CanonicalName, t.DataSourceUri, TableIcons.Table, "Table")).ToList();
    }

    // ---- the provider ----------------------------------------------------------------------------------------

    string? IDisplayName.DisplayName => Path.GetFileName(FilePath);

    public IEnumerable<DataVerb> GetSupportedVerbs() => [];

    /// <summary>Every table of the file.</summary>
    public IEnumerable<IDataSource> GetDataSources() => Tables;

    public string ProviderName => Path.GetFileName(FilePath);

    /// <summary>A database's schemas, when it has more than one (a file of one schema, or none, has its tables right under it).</summary>
    public IEnumerable<IHierarchicalDataProvider> GetChildren()
    {
        var tables = Tables;
        if (tables.Select(t => t.NativeNamespace ?? string.Empty).Distinct(StringComparer.OrdinalIgnoreCase).Count() <= 1) return [];

        return tables.GroupBy(t => t.NativeNamespace ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                     .Select(g => (IHierarchicalDataProvider)new TableSchema(g.Key, g.ToList()))
                     .ToList();
    }

    // as a tree: the tables not under a schema (all of them, when there are no schemas to group them by)
    IEnumerable<IDataSource> IHierarchicalDataProvider.GetDataSources() => GetChildren().Any() ? [] : Tables;

    // ---- details, view, commands -----------------------------------------------------------------------------

    public IconRef? Icon     => TableIcons.File;
    public string   Name     => Path.GetFileName(FilePath);
    public string   TypeName => (TableFiles.ReaderFor(FilePath) as IFileFormat)?.DisplayName ?? "Table File";
    public Uri      Uri      => TableUris.For(FilePath);

    public IEnumerable<(string Name, string Value)> GetDetails()
    {
        yield return ("File", FilePath);
        yield return ("Format", TypeName);
        if (_tables is not null) yield return ("Tables", _tables.Count.ToString());
    }

    public UIElement? BuildView() => Tables.Count == 0 ? null : NetTableView.For(Tables);

    public IEnumerable<ProvidedCommand> GetCommands()
    {
        yield return TableCommands.ExportMenu("tables.export", () => Tables, Path.GetFileNameWithoutExtension(FilePath));
    }
}

/// <summary>A schema of a database file, as a branch of <see cref="TableFileConnection" />'s tree: its tables.</summary>
public sealed class TableSchema(string name, IReadOnlyList<ITabularDataSource> tables) : IHierarchicalDataProvider
{
    public string  ProviderName => name;
    public string? DisplayName  => name.Length == 0 ? "(no schema)" : name;

    public IReadOnlyList<ITabularDataSource> Tables { get; } = tables;

    public IEnumerable<IHierarchicalDataProvider> GetChildren() => [];

    public IEnumerable<IDataSource> GetDataSources() => Tables;

    public IEnumerable<DataVerb> GetSupportedVerbs() => [];

    public override string ToString() => DisplayName!;
}

/// <summary>One table of a file, as a node: its rows as the view, its columns as details, and commands to export and query it.</summary>
public sealed class TableModel(ITabularDataSource table) : INodeProvider<ITabularDataSource>, INodeDetails, INodeViewProvider, ICommandProvider, ICopyable
{
    public ITabularDataSource Table { get; } = table;

    public ITabularDataSource? Data => Table;

    public SiloNode? GetNode() => null;

    public IconRef? Icon     => TableIcons.Table;
    public string   Name     => Table.CanonicalName;
    public string   TypeName => "Table";
    public Uri      Uri      => Table.DataSourceUri;

    public IEnumerable<(string Name, string Value)> GetDetails()
    {
        yield return ("Table", Table.CanonicalName);
        if (Table.NativeNamespace is { Length: > 0 } schema) yield return ("Schema", schema);
        if (Table is DuckDbTable duck) yield return ("SQL", duck.DisplaySql);

        IReadOnlyList<string> columns;
        try
        {
            columns = Table.ColumnNames;
        }
        catch (Exception ex)
        {
            columns = [];
            Log.Debug(ex, "Reading the columns of {Table} failed", Table.CanonicalName);
        }

        yield return ("Columns", string.Join(", ", columns));
    }

    public UIElement? BuildView() => new NetTableView(Table);

    public IEnumerable<ProvidedCommand> GetCommands()
    {
        yield return TableCommands.ExportMenu("table.export", () => [Table], Table.CanonicalName);
        if (Table is DuckDbTable duck)
        {
            yield return ProvidedCommand.From("table.copysql", "Copy _SELECT Statement", () => Clipboard.SetText(duck.DisplaySql), "SqlColumn",
                                              toolTip: "Copies a DuckDB query that reads this table", placement: CommandPlacement.Menu);
            yield return ProvidedCommand.From("table.summarize", "S_ummarize Columns", () => TableCommands.Summarize(duck), "TbTable",
                                              toolTip: "The type, range, distinct count, nulls and quartiles of every column (DuckDB SUMMARIZE)",
                                              placement: CommandPlacement.Menu);
        }
    }

    // ---- copy: the rows as CSV and as tab-separated text -----------------------------------------------------

    public IReadOnlyCollection<string> CopyFormats => [ClipboardFormats.Text, ClipboardFormats.Csv];

    public void Copy(IClipboardWriter clipboard)
    {
        clipboard.SetLazy(ClipboardFormats.Text, () => TableText.Delimited(Table, '\t'));
        clipboard.SetLazy(ClipboardFormats.Csv, () => TableText.Delimited(Table, ','));
    }
}

/// <summary>A node of a table connection.</summary>
public record TableNode : SiloNode
{
    public TableNode(object dataContext, string text, Uri? uri, IconRef? icon, string typeName, int? expand = null,
                     Func<CancellationToken, Task<IReadOnlyList<SiloNode>>>? loader = null) : base(dataContext, text, uri, icon, expand)
    {
        TypeName    = typeName;
        ChildLoader = loader;
    }
}

/// <summary>The icons of table nodes (keys in <c>Resources/NavIcons.xaml</c>).</summary>
internal static class TableIcons
{
    public static readonly Uri File  = new("Database", UriKind.Relative);
    public static readonly Uri Table = new("DatabaseTable", UriKind.Relative);
}

/// <summary>A table as delimited text.</summary>
internal static class TableText
{
    public static string Delimited(ITabularDataSource table, char delimiter, int maxRows = NetTableView.MaxRows)
    {
        var text = new StringBuilder();
        text.AppendLine(string.Join(delimiter, table.ColumnNames.Select(c => Quote(c, delimiter))));
        foreach (var row in table.GetRows().Take(maxRows)) text.AppendLine(string.Join(delimiter, row.Select(c => Quote(c, delimiter))));
        return text.ToString();
    }

    private static string Quote(string cell, char delimiter)
    {
        return cell.IndexOfAny([delimiter, '"', '\r', '\n']) >= 0 ? "\"" + cell.Replace("\"", "\"\"") + "\"" : cell;
    }
}

/// <summary>The commands that export and look into tables.</summary>
public static class TableCommands
{
    /// <summary>An Export submenu: an entry for each format the tables can be written in.</summary>
    public static ProvidedCommand ExportMenu(string id, Func<IReadOnlyList<ITabularDataSource>> tables, string stem)
    {
        var items = TableFiles.Writers.Select(w => ProvidedCommand.From($"{id}.{w.Extensions().First()}", (w.DisplayName ?? w.FileExtension) + "...",
                                                                        () => Export(tables(), w, stem), "TbSave",
                                                                        toolTip: w.HoldsSeveral ? "Writes every table into one file" : "Writes the table to a file",
                                                                        placement: CommandPlacement.Menu))
                              .ToList();
        return ProvidedCommand.Submenu(id, "_Export As", items, null, "TbSave", "Writes the table(s) in another format");
    }

    /// <summary>Asks where, then writes <paramref name="tables" /> in <paramref name="writer" />'s format (in the background).</summary>
    public static void Export(IReadOnlyList<ITabularDataSource> tables, ITableFileWriter writer, string stem)
    {
        var save = new SaveFileDialog { Title = "Export as " + writer.DisplayName, Filter = writer.Filter(), FileName = writer.FileName(stem), AddExtension = true };
        if (save.ShowDialog() is not true) return;

        string path = save.FileName;
        _ = Task.Run(() =>
        {
            try
            {
                writer.WriteTables(path, tables);
                App.Status($"Exported {Path.GetFileName(path)}");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Exporting to {Path} failed", path);
                App.Status($"{Path.GetFileName(path)} could not be written: {ex.Message}");
            }
        });
    }

    /// <summary>Shows DuckDB's summary of the table's columns in a window of its own.</summary>
    public static void Summarize(DuckDbTable table)
    {
        var summary = new TableResult(table.CanonicalName + " (summary)", table.DataSourceUri, () =>
        {
            using var conn = DuckDb.Open();
            return DuckDb.Query(conn, $"SUMMARIZE {table.SelectSql(conn)}");
        });
        var window = new Window { Title = $"Summary of {table.CanonicalName}", Width = 900, Height = 420, Content = new NetTableView(summary), Owner = Application.Current?.MainWindow };
        window.Show();
    }
}
