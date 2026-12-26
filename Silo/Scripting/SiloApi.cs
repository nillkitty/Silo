using System.Collections;
using System.IO;
using System.Reflection;
using System.Windows.Threading;
using Silo.Actions;
using Silo.Commanding;
using Silo.Contracts.Core;
using Silo.Model;
using Silo.Toolbar;

namespace Silo.Scripting;

/// <summary>
///     Silo as a program sees it: the one object that the Terminal pane, notebooks, playgrounds, Flows and the command line
///     (<c>silo action ...</c>, see <see cref="SiloApiActions" />) all use. It covers the open Silos (open, new, save, save as,
///     reload, close, activate), the items kept in a Silo (<see cref="Items" />: list, read, create, update, rename, delete and
///     open), every command of the menus, the toolbar and the selected node (<see cref="Commands" />), the tools
///     (<see cref="Tools" />), the named actions (<see cref="Actions" />), and any Terminal line (<see cref="Do" />).
/// </summary>
/// <remarks>
///     In a notebook or a playground it is the variable <c>app</c> (<c>$app</c> in PowerShell), so its members complete as you
///     type. Every member can be called from any thread: the work is done on the UI thread. A member that waits for the app
///     (saving, opening) keeps the window responsive while it waits; the <c>...Async</c> forms return the task instead.
/// </remarks>
public sealed class SiloApi
{
    private SiloApi() { }

    /// <summary>The one instance (the <c>app</c> of scripts).</summary>
    public static SiloApi Instance { get; } = new();

    // ---- the Silos ----------------------------------------------------------------------------------------------

    /// <summary>The Silo the window is showing (what the menus act on); setting it switches to another open Silo.</summary>
    public OpenSilo? Active
    {
        get => OnUi(() => App.Instance?.ActiveSilo);
        set => OnUi(() =>
                    {
                        if (App.Instance is { } app) app.ActiveSilo = value;
                        return 0;
                    });
    }

    /// <summary>Every open Silo.</summary>
    public IReadOnlyList<OpenSilo> Silos => OnUi(() => (IReadOnlyList<OpenSilo>) OpenSilo.OpenSilos.ToList());

    /// <summary>The open Silo with this name, file path or number in <see cref="Silos" /> (1 is the first); null when none matches.</summary>
    public OpenSilo? Find(string nameOrPath)
    {
        var silos = Silos;
        if (int.TryParse(nameOrPath, out int n) && n >= 1 && n <= silos.Count) return silos[n - 1];

        return silos.FirstOrDefault(s => string.Equals(s.Name, nameOrPath, StringComparison.OrdinalIgnoreCase))
               ?? silos.FirstOrDefault(s => s.FilePath is { } p && SamePath(p, nameOrPath))
               ?? silos.FirstOrDefault(s => s.Name?.StartsWith(nameOrPath, StringComparison.OrdinalIgnoreCase) == true);
    }

    /// <summary>Makes the open Silo with this name, path or number the active one, and returns it.</summary>
    public OpenSilo Activate(string nameOrPath)
    {
        var silo = Find(nameOrPath) ?? throw new InvalidOperationException($"No open Silo is called '{nameOrPath}'.");
        Active = silo;
        return silo;
    }

    /// <summary>Opens a Silo from a file path or an address (or, with <paramref name="forceReopen" />, closes it without saving and opens it again).</summary>
    public OpenSilo Open(string path, bool forceReopen = false) => Wait(OpenAsync(path, forceReopen));

    /// <inheritdoc cref="Open" />
    public Task<OpenSilo> OpenAsync(string path, bool forceReopen = false)
    {
        return OnUiAsync(async () =>
                         {
                             if (forceReopen && OpenSilo.OpenSilos.FirstOrDefault(o => o.FilePath is { } p && SamePath(p, path)) is { } open)
                                 await open.CloseAsync(false);

                             return await OpenSiloCommand.OpenPathAsync(path) ?? throw new InvalidOperationException($"'{path}' could not be opened.");
                         });
    }

    /// <summary>Creates a new, empty Silo file at <paramref name="path" /> and opens it.</summary>
    public OpenSilo New(string path)
    {
        return OnUi(() =>
                    {
                        string full = Path.GetFullPath(path);
                        if (File.Exists(full)) throw new IOException($"'{full}' already exists.");
                        return OpenSilo.CreateFile(new SiloFile(full));
                    });
    }

    /// <summary>Saves a Silo (the active one when none is given).</summary>
    public void Save(OpenSilo? silo = null) => Wait(SaveAsync(silo));

    /// <inheritdoc cref="Save" />
    public Task SaveAsync(OpenSilo? silo = null) => OnUiAsync(async () =>
                                                              {
                                                                  await Require(silo).SaveAsync(false);
                                                                  return 0;
                                                              });

    /// <summary>Saves a Silo (the active one when none is given) to another file, which it then is.</summary>
    public void SaveAs(string path, OpenSilo? silo = null) => Wait(OnUiAsync(async () =>
                                                                             {
                                                                                 await Require(silo).SaveAsAsync(Path.GetFullPath(path));
                                                                                 return 0;
                                                                             }));

    /// <summary>Saves every open Silo that has unsaved changes.</summary>
    public void SaveAll() => Wait(OnUiAsync(async () =>
                                            {
                                                foreach (var s in OpenSilo.OpenSilos.Where(s => s.IsDirty).ToList()) await s.SaveAsync(false);
                                                return 0;
                                            }));

    /// <summary>
    ///     Closes a Silo (the active one when none is given) and opens its file again, so what is on disk is what shows. A Silo
    ///     with unsaved changes is refused unless <paramref name="discardChanges" />.
    /// </summary>
    public OpenSilo Reload(OpenSilo? silo = null, bool discardChanges = false)
    {
        return Wait(OnUiAsync(async () =>
                              {
                                  var target = Require(silo);
                                  if (target.IsDirty && !discardChanges)
                                      throw new InvalidOperationException($"{target.Name} has unsaved changes: save it first, or reload with discardChanges: true.");

                                  string path = target.FilePath ?? throw new InvalidOperationException($"{target.Name} has no file to reload from.");
                                  await target.CloseAsync(false);
                                  return await OpenSiloCommand.OpenPathAsync(path) ?? throw new InvalidOperationException($"'{path}' could not be opened again.");
                              }));
    }

    /// <summary>
    ///     Closes a Silo (the active one when none is given): saved first when it has changes and <paramref name="saveChanges" />,
    ///     its changes thrown away otherwise.
    /// </summary>
    public void Close(OpenSilo? silo = null, bool saveChanges = true)
    {
        Wait(OnUiAsync(async () =>
                       {
                           var target = Require(silo);
                           if (saveChanges && target.IsDirty) await target.SaveAsync(false);
                           await target.CloseAsync(false);
                           return 0;
                       }));
    }

    /// <summary>Whether a Silo (the active one when none is given) has unsaved changes.</summary>
    public bool IsDirty(OpenSilo? silo = null) => OnUi(() => Require(silo).IsDirty);

    // ---- what is in them, what can be done ---------------------------------------------------------------------

    /// <summary>The items kept in the active Silo: enums, syntaxes, tables, diagrams, connections, notebooks, scripts...</summary>
    public SiloItems Items => new(null);

    /// <summary>The items kept in <paramref name="silo" />.</summary>
    public SiloItems ItemsOf(OpenSilo silo) => new(silo);

    /// <summary>Every command of the menus, the toolbar and the node selected in the Explorer, to list or run.</summary>
    public SiloCommandsApi Commands { get; } = new();

    /// <summary>The tools (panes and windows that can be opened and closed).</summary>
    public SiloToolsApi Tools { get; } = new();

    /// <summary>The named actions (<c>App.SaveAll</c>, <c>Silo.Save</c>, <c>Item.Create</c>...), what <c>silo action</c> runs from outside.</summary>
    public SiloActionsApi Actions { get; } = new();

    /// <summary>Runs a line as the Terminal pane would (<c>show explorer</c>, <c>menu "View/Reset Toolbar"</c>, <c>nav ...</c>) and returns what it printed.</summary>
    public string? Do(string line) => Wait(OnUiAsync(() => Terminal().ExecuteAsync(line)));

    /// <summary>A summary of what this object offers.</summary>
    public string Help() =>
        """
        app.Active / app.Silos / app.Find(name) / app.Activate(name)
        app.Open(path) / app.New(path) / app.Save() / app.SaveAs(path) / app.SaveAll() / app.Reload() / app.Close()
        app.Items.Kinds / .List(kind) / .Get(kind, name) / .Read(kind, name) / .Create(kind, name, content)
                 .Update(kind, name, content) / .Rename(kind, name, newName) / .Delete(kind, name) / .Open(kind, name)
        app.Commands.List(filter) / .Run(idOrName) / .CanRun(idOrName) / .Menu("View/Reset Toolbar")
        app.Tools.List() / .Open(name) / .Close(name) / .Toggle(name)
        app.Actions.List() / .Invoke(name, new { Arg = value })
        app.Do("show explorer")   (any Terminal line)
        """;

    public override string ToString() => $"Silo ({Silos.Count} open, active: {Active?.Name ?? "none"})";

    // ---- plumbing -------------------------------------------------------------------------------------------------

    internal static OpenSilo Require(OpenSilo? silo) => silo ?? App.Instance?.ActiveSilo ?? throw new InvalidOperationException("No Silo is open.");

    internal static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static Ui.MainTerminal Terminal() =>
        (System.Windows.Application.Current?.MainWindow as MainWindow)?.Terminal ?? throw new InvalidOperationException("The main window is not open.");

    internal static Dispatcher? UiDispatcher => System.Windows.Application.Current?.Dispatcher;

    /// <summary>Runs <paramref name="work" /> on the UI thread and returns its result.</summary>
    internal static T OnUi<T>(Func<T> work)
    {
        var d = UiDispatcher;
        return d is null || d.CheckAccess() ? work() : d.Invoke(work);
    }

    internal static Task<T> OnUiAsync<T>(Func<Task<T>> work)
    {
        var d = UiDispatcher;
        return d is null || d.CheckAccess() ? work() : d.InvokeAsync(work).Task.Unwrap();
    }

    /// <summary>Waits for a task: off the UI thread by blocking, on it by keeping the window's messages going until it is done.</summary>
    internal static T Wait<T>(Task<T> task)
    {
        if (!task.IsCompleted && UiDispatcher is { } d && d.CheckAccess())
        {
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }

        return task.GetAwaiter().GetResult();
    }

    internal static void Wait(Task task) => Wait(task.ContinueWith(t =>
                                                                   {
                                                                       t.GetAwaiter().GetResult();
                                                                       return 0;
                                                                   }, TaskScheduler.Default));
}

/// <summary>One command of the menus, the toolbar, a tool or the selected node.</summary>
/// <param name="Id">What runs it: <c>file.save</c>.</param>
/// <param name="Name">Its text, without access keys: <c>Save Silo</c>.</param>
/// <param name="Where">Where it is offered: <c>Toolbar</c>, <c>Silo/Import</c>, <c>Node</c>.</param>
/// <param name="Available">Whether it can run right now.</param>
public sealed record SiloCommandInfo(string Id, string Name, string Where, bool Available)
{
    public override string ToString() => $"{Id,-28} {Name}{(Available ? "" : "  (not now)")}  [{Where}]";
}

/// <summary>Every command of the menus, the toolbar and the selected node (see <see cref="SiloApi.Commands" />).</summary>
public sealed class SiloCommandsApi
{
    internal SiloCommandsApi() { }

    private sealed record Entry(SiloCommandInfo Info, System.Windows.Input.ICommand Command, object? Parameter);

    /// <summary>The commands whose id, name or place contains <paramref name="filter" /> (all of them when null).</summary>
    public IReadOnlyList<SiloCommandInfo> List(string? filter = null)
    {
        return SiloApi.OnUi(() => (IReadOnlyList<SiloCommandInfo>) All()
                                                                   .Select(e => e.Info)
                                                                   .Where(i => string.IsNullOrEmpty(filter) ||
                                                                               i.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                                                               i.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                                                               i.Where.Contains(filter, StringComparison.OrdinalIgnoreCase))
                                                                   .ToList());
    }

    /// <summary>The ids of every command, for completion.</summary>
    public IReadOnlyList<string> Ids() => SiloApi.OnUi(() => (IReadOnlyList<string>) All().Select(e => e.Info.Id).ToList());

    /// <summary>Whether the command with this id or name exists and can run now.</summary>
    public bool CanRun(string idOrName) => SiloApi.OnUi(() => Find(idOrName) is { Info.Available: true });

    /// <summary>Runs the command with this id (<c>file.save</c>) or name (<c>Save Silo</c>, <c>save</c>) as its menu entry or button would.</summary>
    public void Run(string idOrName)
    {
        SiloApi.OnUi(() =>
                     {
                         var entry = Find(idOrName) ?? throw new InvalidOperationException($"There is no command '{idOrName}'. See app.Commands.List().");
                         if (!entry.Command.CanExecute(entry.Parameter)) throw new InvalidOperationException($"{entry.Info.Name} is not available right now.");
                         entry.Command.Execute(entry.Parameter);
                         return 0;
                     });
    }

    /// <summary>Clicks a menu bar entry by its path (<c>View/Reset Toolbar</c>), for the entries that are not commands (the View menu's panes).</summary>
    public void Menu(string path) => SiloApi.Instance.Do($"menu \"{path}\"");

    private static Entry? Find(string text)
    {
        var    all      = All();
        string squeezed = Squeeze(text);
        return all.FirstOrDefault(e => e.Info.Id.Equals(text, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(e => Squeeze(e.Info.Name) == squeezed)
               ?? all.FirstOrDefault(e => Squeeze(e.Info.Name.Replace("Silo", string.Empty, StringComparison.OrdinalIgnoreCase)) == squeezed);
    }

    private static List<Entry> All()
    {
        var list = new List<Entry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string id, string header, System.Windows.Input.ICommand? command, object? parameter, string where)
        {
            if (command is null || string.IsNullOrEmpty(id) || !seen.Add(id)) return;

            bool available;
            try
            {
                available = command.CanExecute(parameter);
            }
            catch (Exception)
            {
                available = false;
            }

            list.Add(new Entry(new SiloCommandInfo(id, ToolbarText.Plain(header), where, available), command, parameter));
        }

        // the menu bar, menu by menu (Silo/Import...), then what only the toolbar has, then the selected node's
        foreach (var menu in MenuSettings.Layout.Menus)
        foreach (var section in menu.Sections)
        {
            string where = ToolbarText.Plain(menu.Header) + (section.Submenu is { Length: > 0 } sub ? "/" + ToolbarText.Plain(sub) : "");
            IReadOnlyList<ProvidedCommand> commands;
            try
            {
                commands = MenuCommands.Commands(section.Group == MenuGroups.Default ? menu.Id : section.Group);
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var c in commands) Walk(c, where);
        }

        void Walk(ProvidedCommand c, string where)
        {
            if (c.Children is { Count: > 0 } children)
            {
                foreach (var child in children) Walk(child, where + "/" + ToolbarText.Plain(c.Header));
                return;
            }

            Add(c.Id, c.Header, c.Command, c.Parameter, where);
        }

        foreach (var def in ToolbarCatalog.All().Where(d => d.Kind == ToolbarItemKind.Command))
            Add(def.Id, def.Header, def.CreateCommand(), def.Parameter, "Toolbar");

        foreach (var c in NodeCommandHub.CommandsFor(NodeCommandHub.Current).SelectMany(c => c.SelfAndDescendants()).Where(c => c.Children is not { Count: > 0 }))
            Add(c.Id, c.Header, c.Command, c.Parameter, "Node");

        return list;
    }

    private static string Squeeze(string? text) => new string((text ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
}

/// <summary>One tool: a pane or window that can be opened and closed.</summary>
public sealed record SiloToolInfo(string Name, string Header, bool IsOpen, bool Available)
{
    public override string ToString() => $"{(IsOpen ? "* " : "  ")}{Name,-24} {Header}{(Available ? "" : "  (not now)")}";
}

/// <summary>The tools (see <see cref="SiloApi.Tools" />).</summary>
public sealed class SiloToolsApi
{
    internal SiloToolsApi() { }

    public IReadOnlyList<SiloToolInfo> List() =>
        SiloApi.OnUi(() => (IReadOnlyList<SiloToolInfo>) All().Select(t => new SiloToolInfo(t.Name, t.Header, t.IsChecked, t.IsEnabled)).ToList());

    /// <summary>Opens the tool (by name or header) unless it is open.</summary>
    public void Open(string name) => Set(name, true);

    /// <summary>Closes the tool (by name or header) if it is open.</summary>
    public void Close(string name) => Set(name, false);

    /// <summary>Opens the tool, or closes it when it is open; returns whether it is open now.</summary>
    public bool Toggle(string name) => SiloApi.OnUi(() =>
                                                    {
                                                        var tool = Require(name);
                                                        tool.Toggle();
                                                        return tool.IsChecked;
                                                    });

    private void Set(string name, bool open) => SiloApi.OnUi(() =>
                                                             {
                                                                 var tool = Require(name);
                                                                 if (tool.IsChecked != open) tool.Toggle();
                                                                 return 0;
                                                             });

    private static ITool Require(string name)
    {
        var tool = All().FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || t.Header.Equals(name, StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidOperationException($"There is no tool '{name}'. See app.Tools.List().");
        if (!tool.IsEnabled) throw new InvalidOperationException($"{tool.Header} is not available right now.");
        return tool;
    }

    internal static IReadOnlyList<ITool> All()
    {
        try
        {
            return App.Instance?.Tools.Tools.Where(t => t.IsVisible).ToList() ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }
}

/// <summary>One named action and its arguments.</summary>
public sealed record SiloActionInfo(string Name, string? Description, IReadOnlyList<string> Parameters)
{
    public override string ToString() => $"{Name}({string.Join(", ", Parameters)})  {Description}";
}

/// <summary>The named actions (see <see cref="SiloApi.Actions" />).</summary>
public sealed class SiloActionsApi
{
    internal SiloActionsApi() { }

    private static ActionRegistry Registry => App.Instance?.Actions ?? throw new InvalidOperationException("The app is not running.");

    public IReadOnlyList<SiloActionInfo> List() =>
        Registry.All.Select(a => new SiloActionInfo(a.Name, a.Description,
                                                    a.Parameters.Select(p => p.Required && p.Default is null ? p.Name : p.Name + "?").ToList()))
                .ToList();

    /// <summary>Runs an action; <paramref name="args" /> is a dictionary or an object whose properties are the arguments (<c>new { Path = "x.silo" }</c>).</summary>
    public object? Invoke(string name, object? args = null) => SiloApi.Wait(InvokeAsync(name, args));

    /// <inheritdoc cref="Invoke" />
    public Task<object?> InvokeAsync(string name, object? args = null) => Registry.InvokeAsync(name, ToArgs(args));

    internal static IReadOnlyDictionary<string, object?> ToArgs(object? args)
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        switch (args)
        {
            case null:
                break;
            case IDictionary d:
                foreach (DictionaryEntry e in d) dict[e.Key.ToString()!] = e.Value is System.Management.Automation.PSObject ps ? ps.BaseObject : e.Value;
                break;
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                foreach (var (k, v) in pairs) dict[k] = v;
                break;
            default:
                foreach (var p in args.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
                    dict[p.Name] = p.GetValue(args);
                break;
        }

        return dict;
    }
}
