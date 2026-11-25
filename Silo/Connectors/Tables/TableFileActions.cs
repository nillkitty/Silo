using Serilog;
using Silo.Connectors.Containers;
using Silo.Connectors.File;
using Silo.Providers.Action;
using Silo.Providers.Format.Tables;
using Silo.Ui.Windows.Connecting;

namespace Silo.Connectors.Tables;

/// <summary>Opens files of tables as connections of the active Silo.</summary>
public static class TableOpen
{
    /// <summary>Adds a connection for the file to the active Silo and returns it; null, with the reason in the status bar, when it cannot.</summary>
    public static IConnection? Open(string path)
    {
        if (App.Instance?.ActiveSilo is not { } silo)
        {
            App.Status("Open or create a Silo first: the file opens as one of its connections.");
            return null;
        }

        try
        {
            var connector  = ConnectorCatalog.Connectors().OfType<TableFileConnector>().FirstOrDefault() ?? new TableFileConnector();
            var uri        = ContainerUris.For(TableUris.Scheme, path);
            var connection = connector.CreateConnection(new ConnectionRequest(uri) { Connector = connector });
            silo.AddConnection(new ConnectionResult(connection, Path.GetFileName(path), uri));
            App.Status($"Opened the tables of {Path.GetFileName(path)}");
            return connection;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Opening {Path} as tables failed", path);
            App.Status($"{Path.GetFileName(path)} could not be opened: {ex.Message}");
            return null;
        }
    }
}

/// <summary>The commands of a file that holds tables: open it as a table connection.</summary>
public class TableFileActions : IActionProvider<FileModel>
{
    public IEnumerable<ProvidedCommand> GetCommands(FileModel f)
    {
        if (f.Kind != FileKind.File || !TableFiles.HasTables(f.Path)) yield break;

        yield return ProvidedCommand.From("file.open.tables", "Open as _Table Connection", () => TableOpen.Open(f.Path), "DatabaseTable",
                                          toolTip: "Shows each table in it, to view, query and export", group: "File", placement: CommandPlacement.Menu);
    }
}
