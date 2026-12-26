using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Silo.Actions;
using Silo.Connectors;
using Silo.Drawio.Mx;
using Silo.Explorer;
using Silo.Model;
using Silo.Tasks;
using Silo.Sync;
using Silo.Toolbar;
using Silo.Views.SyncViews;

namespace Silo.Scripting;

/// <summary>
///     The named actions an AI assistant needs beyond what scripts already have (<see cref="SiloApiActions" />): the app's state, the
///     Explorer tree as it shows (every node, its details and commands), connections (connect, disconnect, refresh), the Tasks pane,
///     sync jobs, diagrams made from nodes and edges, and the project mode. All are registered, so <c>silo action</c> and the MCP server
///     (<see cref="Connectors.Web.Mcp.McpServerCore" />) reach them too.
/// </summary>
public static class AgentActions
{
    private static readonly ActionParameter SiloArg = new("Silo", typeof(string), false, Description: "An open Silo's name, path or number; the active Silo when left out.");

    private static readonly ActionParameter KeyArg = new("Key", typeof(string), Description: "The node's key, as Explorer.Tree gives it.");

    public static void Register(ActionRegistry registry)
    {
        // ---- the whole app ----
        Add(registry, "App.State", _ => SiloApi.OnUi(State), [],
            "Everything at a glance: the open Silos (unsaved changes, writable, project mode), the open document tabs, the node selected in the Explorer, the running tasks");

        // ---- the Explorer ----
        Add(registry, "Explorer.Tree", a => SiloApi.Wait(SiloApi.OnUiAsync(() => TreeAsync(S(a, "Key"), I(a, "Depth") ?? 2))),
            [
                new ActionParameter("Key", typeof(string), false, Description: "The node to start from; the tree's top when left out."),
                new ActionParameter("Depth", typeof(int), false, 2, "How many levels down to list (children are read as needed; 1 = just the children).")
            ], "The Explorer tree of the active Silo as it shows: each node's key (what the other Explorer actions take), name, kind and children");
        Add(registry, "Explorer.Node", a => SiloApi.OnUi(() => NodeInfo(Node(S(a, "Key")!))), [KeyArg],
            "One Explorer node in full: its path, details (the Properties pane's), its actions and its commands (with whether each can run now)");
        Add(registry, "Explorer.Select", a => SiloApi.OnUi(() => Explorer().SelectNode(S(a, "Key")!)), [KeyArg],
            "Selects a node in the Explorer (its view is previewed and the Node menu acts on it)");
        Add(registry, "Explorer.Open", a => SiloApi.OnUi(() =>
                                                         {
                                                             var node = Node(S(a, "Key")!);
                                                             Explorer().SelectNode(node.Key);
                                                             Explorer().OpenNode(node);
                                                             return node.PathText;
                                                         }), [KeyArg], "Opens a node as double-clicking it does");
        Add(registry, "Explorer.RunCommand", a => SiloApi.OnUi(() => RunNodeCommand(Node(S(a, "Key")!), S(a, "Command")!)),
            [KeyArg, new ActionParameter("Command", typeof(string), Description: "The command's id or header, as Explorer.Node lists it.")],
            "Runs one of a node's commands (its right-click menu's), as clicking it would");
        Add(registry, "Explorer.RunAction", a => SiloApi.OnUi(() => RunNodeAction(Node(S(a, "Key")!), S(a, "Action")!)),
            [KeyArg, new ActionParameter("Action", typeof(string), Description: "The action's header, as Explorer.Node lists it.")],
            "Runs one of a node's actions (the buttons of its view)");
        Add(registry, "Explorer.Refresh", a => SiloApi.Wait(SiloApi.OnUiAsync(async () =>
                                                                             {
                                                                                 var node = S(a, "Key") is { Length: > 0 } key ? Node(key) : null;
                                                                                 if (node is null) Explorer().Refresh(true);
                                                                                 else await node.RefreshAsync();
                                                                                 return (object?) null;
                                                                             })),
            [new ActionParameter("Key", typeof(string), false, Description: "The node to read again; the whole tree when left out.")], "Reads a node (or the whole tree) again");

        // ---- connections ----
        Add(registry, "Connection.List", a => SiloApi.OnUi(() => Silos(S(a, "Silo")).SelectMany(s => s.Connections.Select(c => new
                                                                                                                                   {
                                                                                                                                       Silo      = s.Name,
                                                                                                                                       Name      = NameOf(c),
                                                                                                                                       Connector = c.Connector.DisplayName,
                                                                                                                                       Uri       = c.Node?.Uri?.ToString(),
                                                                                                                                       State     = StateOf(c)
                                                                                                                                   })).ToList()),
            [new ActionParameter("Silo", typeof(string), false, Description: "An open Silo's name, path or number; every open Silo when left out.")],
            "Lists the connections of the open Silos with their state. Make one with Item.Create Kind=connection Content=<path or URI>; remove one with Item.Delete");
        Add(registry, "Connection.Connect", a => SiloApi.Wait(SiloApi.OnUiAsync(async () => StateOf(await Connected(Connection(a), true)))),
            [new ActionParameter("Name", typeof(string), Description: "The connection's name, as Connection.List gives it."), SiloArg], "Connects a connection");
        Add(registry, "Connection.Disconnect", a => SiloApi.Wait(SiloApi.OnUiAsync(async () => StateOf(await Connected(Connection(a), false)))),
            [new ActionParameter("Name", typeof(string), Description: "The connection's name, as Connection.List gives it."), SiloArg], "Disconnects a connection");
        Add(registry, "Connection.Refresh", a => SiloApi.Wait(SiloApi.OnUiAsync(async () =>
                                                                               {
                                                                                   var c = Connection(a);
                                                                                   if (c.Node is { } node) await node.ReloadChildrenAsync();
                                                                                   return (object?) NameOf(c);
                                                                               })),
            [new ActionParameter("Name", typeof(string), Description: "The connection's name, as Connection.List gives it."), SiloArg], "Reads what is in a connection again");
        Add(registry, "Connector.List", _ => ConnectorCatalog.Connectors().Select(c => new { Name = c.DisplayName, TakesAddresses = c is IUriConnector }).ToList(), [],
            "The kinds of connection Silo can make (the New Connection dialog's list)");
        Add(registry, "Connector.ForAddress", a =>
                                              {
                                                  string address = S(a, "Address")!;
                                                  var    uri     = Uri.TryCreate(address, UriKind.Absolute, out var u) ? u : new Uri(System.IO.Path.GetFullPath(address));
                                                  return ConnectionRestore.FindConnector(uri, ConnectorCatalog.Connectors())?.DisplayName;
                                              }, [new ActionParameter("Address", typeof(string), Description: "A path or a URI.")],
            "Which connector would take an address (null when none does): what Item.Create Kind=connection will make of it");

        // ---- the Tasks pane ----
        Add(registry, "Task.List", a => SiloApi.OnUi(() => TaskCenter.Tasks.Where(t => a["All"] is true || !t.State.IsFinished()).Select(TaskInfo).ToList()),
            [new ActionParameter("All", typeof(bool), false, false, "Include the finished ones too.")], "The tasks of the Tasks pane (saving, importing, syncing...): what runs now, or all of them");
        Add(registry, "Task.Cancel", a => SiloApi.OnUi(() =>
                                                       {
                                                           var task = TaskById(I(a, "Id")!.Value);
                                                           if (!task.CanCancel) throw new InvalidOperationException($"'{task.Name}' cannot be stopped.");
                                                           task.Cancel();
                                                           return TaskInfo(task);
                                                       }), [new ActionParameter("Id", typeof(int), Description: "The task's id, as Task.List gives it.")], "Asks a task to stop");
        Add(registry, "Task.Wait", a => WaitForTasks(I(a, "Id"), I(a, "TimeoutSeconds") ?? 60),
            [
                new ActionParameter("Id", typeof(int), false, Description: "The task to wait for; every running task when left out."),
                new ActionParameter("TimeoutSeconds", typeof(int), false, 60, "How long to wait at most.")
            ], "Waits until a task (or every running task) has ended, and says how they ended");

        // ---- sync jobs ----
        Add(registry, "Job.List", a => Jobs(a).Select(j => new
                                                           {
                                                               j.Key, j.Title, World = j.World.Name, j.WorldType,
                                                               Movements = j.Job.Movements.Select(m => m.ToString()).ToList(),
                                                               Running   = SyncJobRunner.IsRunning(j.Key),
                                                               LastRun   = j.LastRun is { } r ? new { r.Status, r.Started, r.Ended } : null
                                                           }).ToList(),
            [SiloArg], "The sync jobs of a Silo (Metaverse and Connector Space): their data movements, whether they run, how the last run went");
        Add(registry, "Job.Run", a =>
                                 {
                                     var silo = Silo(a);
                                     var job  = Job(a, silo);
                                     if (job.Job.Movements.Count == 0) throw new InvalidOperationException($"The job {job.Title} has no data movements.");
                                     SiloApi.OnUi(() =>
                                                  {
                                                      SyncJobRunner.Start(silo, job.World.World, job.Job, job.Key, job.Title);
                                                      return 0;
                                                  });
                                     return $"Started {job.Title}; it is a task of the Tasks pane (Task.List, Task.Wait)";
                                 }, [new ActionParameter("Job", typeof(string), Description: "The job's key or title, as Job.List gives it."), SiloArg], "Starts a sync job");
        Add(registry, "Job.Stop", a =>
                                  {
                                      var job = Job(a, Silo(a));
                                      SyncJobRunner.Stop(job.Key);
                                      return job.Title;
                                  }, [new ActionParameter("Job", typeof(string), Description: "The job's key or title, as Job.List gives it."), SiloArg], "Asks a running sync job to stop");

        // ---- diagrams ----
        Add(registry, "Diagram.Build", BuildDiagram,
            [
                new ActionParameter("Name", typeof(string), Description: "The diagram's name; one that exists is added to (or, with Replace, made again)."),
                new ActionParameter("Nodes", typeof(string), Description: """
                                                                          The boxes: [{"id":"a","label":"Web","x":40,"y":40,"width":120,"height":60,"style":"rounded=1;fillColor=#dae8fc;","parent":null}].
                                                                          Only id and label are needed: boxes without x/y are laid out in a grid; style is a draw.io style.
                                                                          """, JsonType: "array"),
                new ActionParameter("Edges", typeof(string), false, Description: """The connectors: [{"id":"e1","source":"a","target":"b","label":"calls","style":"endArrow=block;"}].""",
                                    JsonType: "array"),
                new ActionParameter("Replace", typeof(bool), false, false, "Start from an empty diagram instead of adding to the one that is there."),
                new ActionParameter("Open", typeof(bool), false, false, "Open the diagram in the window afterwards."),
                SiloArg
            ], "Makes (or adds to) a draw.io diagram in the Silo from boxes and connectors. For anything finer, Item.Create/Item.Update Kind=diagram take draw.io XML");

        // ---- the project mode ----
        Add(registry, "ProjectMode.List", _ => SiloProjectMode.All.Select(m => new { m.Key, m.Name, m.Description }).ToList(), [], "The project modes a Silo can be in");
        Add(registry, "ProjectMode.Get", _ => SiloApi.OnUi(() => Projects.ProjectModes.Active.Key), [], "The active Silo's project mode");
        Add(registry, "ProjectMode.Set", a => SiloApi.OnUi(() =>
                                                           {
                                                               if (App.Instance?.ActiveSilo is null) throw new InvalidOperationException("No Silo is open.");
                                                               var mode = SiloProjectMode.All.FirstOrDefault(m => string.Equals(m.Key, S(a, "Mode"), StringComparison.OrdinalIgnoreCase) ||
                                                                                                                 string.Equals(m.Name, S(a, "Mode"), StringComparison.OrdinalIgnoreCase)) ??
                                                                          throw new KeyNotFoundException($"There is no project mode '{S(a, "Mode")}'. Use ProjectMode.List.");
                                                               Projects.ProjectModes.Choose(mode);
                                                               return mode.Key;
                                                           }), [new ActionParameter("Mode", typeof(string), Description: "A mode's key or name, as ProjectMode.List gives it.")],
            "Puts the active Silo in a project mode (Silo > Project Mode)");
    }

    // ---- the app's state -------------------------------------------------------------------------------

    private static object State()
    {
        var active = App.Instance?.ActiveSilo;
        var window = Application.Current?.MainWindow as MainWindow;
        var node   = NodeCommandHub.Current;
        return new
               {
                   Version = App.Version?.ToString(),
                   Silos = OpenSilo.OpenSilos.Select(s => new
                                                         {
                                                             s.Name, s.FilePath, s.IsDirty, s.IsWritable, Active = ReferenceEquals(s, active),
                                                             Connections = s.Connections.Count,
                                                             ProjectMode = ReferenceEquals(s, active) ? Projects.ProjectModes.Active.Key : null
                                                         }).ToList(),
                   Documents    = window?.Documents.Keys ?? [],
                   ActiveDocument = window?.Documents.SelectedContent?.GetType().Name,
                   SelectedNode = node is null ? null : new { node.Key, Path = node.PathText, node.Kind },
                   RunningTasks = TaskCenter.Tasks.Where(t => !t.State.IsFinished()).Select(TaskInfo).ToList()
               };
    }

    // ---- the Explorer ----------------------------------------------------------------------------------

    private static ExplorerView Explorer() =>
        (Application.Current?.MainWindow as MainWindow)?.ExplorerControl ?? throw new InvalidOperationException("The main window is not open.");

    private static ExplorerNode Node(string key) =>
        Explorer().FindNode(key) ?? throw new KeyNotFoundException($"The Explorer has no node '{key}' (it may not be read yet: list its parent with Explorer.Tree).");

    private static async Task<object> TreeAsync(string? key, int depth)
    {
        var explorer = Explorer();
        if (key is { Length: > 0 }) return await ShapeAsync(Node(key), Math.Max(1, depth));

        var roots = new List<object>();
        foreach (var root in explorer.Roots.ToList()) roots.Add(await ShapeAsync(root, Math.Max(0, depth - 1)));
        return roots;
    }

    private static async Task<object> ShapeAsync(ExplorerNode node, int depth)
    {
        const int limit = 200;
        List<object>? children = null;
        if (depth > 0)
        {
            if (node.Children.Count == 0 && node.LoadChildren is { } load) await load();
            children = [];
            foreach (var child in node.Children.Take(limit).ToList()) children.Add(await ShapeAsync(child, depth - 1));
        }

        return new
               {
                   node.Key, Name = node.Display, node.Kind, Note = node.KindNote,
                   HasChildren = node.Children.Count > 0 || node.LoadChildren is not null,
                   Children    = children,
                   More        = depth > 0 && node.Children.Count > limit ? node.Children.Count - limit : (int?) null
               };
    }

    private static object NodeInfo(ExplorerNode node)
    {
        IEnumerable<(string Name, string Value)> details = [];
        try
        {
            details = node.Details?.Invoke().ToList() ?? [];
        }
        catch (Exception ex)
        {
            details = [("(error)", ex.Message)];
        }

        return new
               {
                   node.Key, Name = node.Display, node.Kind, Note = node.KindNote, Path = node.PathText, Model = node.Model?.GetType().Name,
                   CanOpen  = node.Open is not null || node.Activate is not null || node.DocKey is not null,
                   Details  = details.Select(d => new { d.Name, d.Value }).ToList(),
                   Actions  = (node.Actions?.Invoke() ?? []).Select(x => x.Header.Replace("_", "")).ToList(),
                   Commands = NodeCommandHub.CommandsFor(node).SelectMany(c => c.SelfAndDescendants())
                                            .Where(c => c.Children is not { Count: > 0 })
                                            .Select(c => new { c.Id, Header = c.Header.Replace("_", ""), CanRun = c.Command.CanExecute(c.Parameter), c.IsDestructive })
                                            .ToList()
               };
    }

    private static object RunNodeCommand(ExplorerNode node, string which)
    {
        var command = NodeCommandHub.CommandsFor(node).SelectMany(c => c.SelfAndDescendants())
                                    .FirstOrDefault(c => Is(c.Id, which) || Is(c.Header.Replace("_", "").TrimEnd('.', '…'), which.TrimEnd('.', '…'))) ??
                      throw new KeyNotFoundException($"'{node.Display}' has no command '{which}'. Use Explorer.Node to list them.");
        if (!command.Command.CanExecute(command.Parameter)) throw new InvalidOperationException($"'{command.Header.Replace("_", "")}' cannot run now.");

        command.Command.Execute(command.Parameter);
        return command.Id;
    }

    private static object RunNodeAction(ExplorerNode node, string which)
    {
        var action = (node.Actions?.Invoke() ?? []).FirstOrDefault(x => Is(x.Header.Replace("_", "").TrimEnd('.', '…'), which.TrimEnd('.', '…'))) ??
                     throw new KeyNotFoundException($"'{node.Display}' has no action '{which}'. Use Explorer.Node to list them.");
        action.Run();
        return action.Header.Replace("_", "");
    }

    // ---- connections -----------------------------------------------------------------------------------

    private static IConnection Connection(IReadOnlyDictionary<string, object?> a)
    {
        string name = S(a, "Name")!;
        return SiloApi.OnUi(() => Silos(S(a, "Silo") ?? App.Instance?.ActiveSilo?.FilePath).SelectMany(s => s.Connections).FirstOrDefault(c => Is(NameOf(c), name))) ??
               throw new KeyNotFoundException($"No connection called '{name}'. Use Connection.List to see them.");
    }

    private static async Task<object?> Connected(IConnection connection, bool on)
    {
        bool ok = on ? await connection.Connect() : await connection.Disconnect();
        if (!ok) throw new InvalidOperationException($"'{NameOf(connection)}' could not be {(on ? "connected" : "disconnected")}.");
        return connection;
    }

    private static string StateOf(object? c) => (c as IConnection)?.ConnectionState switch { true => "connected", false => "disconnected", _ => "connectionless" };

    internal static string NameOf(IConnection c) => c.DisplayText is { Length: > 0 } text ? text : c.Node?.Text ?? c.GetHostname() ?? c.Connector.DisplayName;

    // ---- tasks -----------------------------------------------------------------------------------------

    private static readonly ConditionalWeakTable<ITrackedTask, object> TaskIds = new();
    private static          int                                       _nextTaskId;

    private static int IdOf(ITrackedTask task) => (int) TaskIds.GetValue(task, _ => Interlocked.Increment(ref _nextTaskId));

    private static ITrackedTask TaskById(int id) =>
        TaskCenter.Tasks.FirstOrDefault(t => IdOf(t) == id) ?? throw new KeyNotFoundException($"There is no task {id}. Use Task.List to see them.");

    private static object TaskInfo(ITrackedTask t) => new
                                                      {
                                                          Id = IdOf(t), t.Name, t.Source, State = t.State.ToString(), t.Message, t.CanCancel,
                                                          Seconds = Math.Round(t.Duration.TotalSeconds, 1), t.ResultCount, t.ResultBytes
                                                      };

    private static object WaitForTasks(int? id, int timeoutSeconds)
    {
        var wanted = SiloApi.OnUi(() => id is { } one ? [TaskById(one)] : TaskCenter.Tasks.Where(t => !t.State.IsFinished()).ToList());
        var until  = DateTime.UtcNow.AddSeconds(Math.Clamp(timeoutSeconds, 1, 600));
        while (DateTime.UtcNow < until && wanted.Any(t => !t.State.IsFinished())) Thread.Sleep(200);

        return SiloApi.OnUi(() => new { TimedOut = wanted.Any(t => !t.State.IsFinished()), Tasks = wanted.Select(TaskInfo).ToList() });
    }

    // ---- sync jobs -------------------------------------------------------------------------------------

    private static IReadOnlyList<SyncJob> Jobs(IReadOnlyDictionary<string, object?> a) => JobsOf(Silo(a));

    private static IReadOnlyList<SyncJob> JobsOf(OpenSilo silo)
    {
        var store = SiloApi.OnUi(() => silo.Data as Providers.Data.IEntityStore) ?? throw new InvalidOperationException($"{silo.Name} cannot list what it holds.");
        return SyncSnapshot.Load(store).Jobs().ToList();
    }

    private static SyncJob Job(IReadOnlyDictionary<string, object?> a, OpenSilo silo)
    {
        string which = S(a, "Job")!;
        return JobsOf(silo).FirstOrDefault(j => Is(j.Key, which) || Is(j.Title, which)) ??
               throw new KeyNotFoundException($"{silo.Name} has no sync job '{which}'. Use Job.List to see them.");
    }

    // ---- diagrams --------------------------------------------------------------------------------------

    private static object? BuildDiagram(IReadOnlyDictionary<string, object?> a)
    {
        string name  = S(a, "Name")!;
        var    items = Silo(a) is var silo && S(a, "Silo") is { Length: > 0 } ? SiloApi.Instance.ItemsOf(silo) : SiloApi.Instance.Items;
        var    nodes = JsonNode.Parse(S(a, "Nodes") ?? "[]") as JsonArray ?? throw new ArgumentException("'Nodes' must be a JSON array.");
        var    edges = S(a, "Edges") is { Length: > 0 } e ? JsonNode.Parse(e) as JsonArray ?? throw new ArgumentException("'Edges' must be a JSON array.") : [];

        var existing = items.Get("diagram", name);
        var doc      = existing is null || a["Replace"] is true ? DrawioDocument.CreateEmpty() : DrawioDocument.Parse(items.Read("diagram", name));

        var model = new DiagramModel();
        int i     = 0, columns = Math.Max(1, (int) Math.Ceiling(Math.Sqrt(nodes.Count)));
        foreach (var n in nodes.OfType<JsonObject>())
        {
            string id     = Str(n, "id") ?? $"n{i}";
            double width  = Num(n, "width") ?? 140, height = Num(n, "height") ?? 60;
            double x      = Num(n, "x") ?? 40 + i % columns * 200, y = Num(n, "y") ?? 40 + i / columns * 120;
            model.Nodes.Add(new DiagramNode(id, Str(n, "label") ?? id, x, y, width, height,
                                            Str(n, "style") ?? "rounded=1;whiteSpace=wrap;html=1;", DataOf(n), Str(n, "link"), Str(n, "parent")));
            i++;
        }

        int k = 0;
        foreach (var edge in edges.OfType<JsonObject>())
        {
            string source = Str(edge, "source") ?? throw new ArgumentException("Every edge needs a 'source'.");
            string target = Str(edge, "target") ?? throw new ArgumentException("Every edge needs a 'target'.");
            model.Edges.Add(new DiagramEdge(Str(edge, "id") ?? $"e{k++}", source, target, Str(edge, "label"),
                                            Str(edge, "style") ?? "edgeStyle=orthogonalEdgeStyle;rounded=0;html=1;endArrow=block;", DataOf(edge), Str(edge, "parent")));
        }

        doc.AddModel(model, generated: false, locked: false);
        string xml = doc.ToXml();
        if (existing is null) items.Create("diagram", name, xml);
        else items.Update("diagram", name, xml);

        if (a["Open"] is true) items.Open("diagram", name);
        return new { Name = name, Nodes = model.Nodes.Count, Edges = model.Edges.Count, Created = existing is null };
    }

    private static string? Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : o[key]?.ToString();

    private static double? Num(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out double d) ? d : null;

    private static Dictionary<string, string>? DataOf(JsonObject o) =>
        o["data"] is JsonObject data ? data.ToDictionary(p => p.Key, p => p.Value is JsonValue v && v.TryGetValue(out string? s) ? s : p.Value?.ToJsonString() ?? "") : null;

    // ---- plumbing --------------------------------------------------------------------------------------

    private static void Add(ActionRegistry registry, string id, Func<IReadOnlyDictionary<string, object?>, object?> run, ActionParameter[] parameters, string description)
    {
        // run off the UI thread: the API puts its work there and waits for it
        registry.Register(new DelegateAction(id, (a, _) => Task.Run(() => run(a)), parameters, description, true));
    }

    private static string? S(IReadOnlyDictionary<string, object?> a, string key) => a.TryGetValue(key, out var v) ? v?.ToString() : null;

    private static int? I(IReadOnlyDictionary<string, object?> a, string key) => a.TryGetValue(key, out var v) && v is not null ? Convert.ToInt32(v) : null;

    private static bool Is(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static OpenSilo Silo(IReadOnlyDictionary<string, object?> a) =>
        S(a, "Silo") is { Length: > 0 } which
            ? SiloApi.Instance.Find(which) ?? throw new KeyNotFoundException($"No open Silo is called '{which}'.")
            : SiloApi.Require(SiloApi.Instance.Active);

    private static IEnumerable<OpenSilo> Silos(string? which) =>
        which is { Length: > 0 } ? [SiloApi.Instance.Find(which) ?? throw new KeyNotFoundException($"No open Silo is called '{which}'.")] : OpenSilo.OpenSilos.ToList();
}
