using Silo.Actions;

namespace Silo.Scripting;

/// <summary>
///     <see cref="SiloApi" /> as named actions, so the command line (<c>silo action Silo.Save</c>,
///     <c>silo action Item.Create Kind=enum Name=Colors Content="Red;Green"</c>), Flows and IPC callers can do what a script does.
///     A <c>Silo</c> argument names an open Silo (its name, path or number); the active one is used when it is left out.
/// </summary>
public static class SiloApiActions
{
    private static readonly ActionParameter SiloArg = new("Silo", typeof(string), false, Description: "An open Silo's name, path or number; the active Silo when left out.");

    public static void Register(ActionRegistry registry)
    {
        var app = SiloApi.Instance;

        // ---- the Silos ----
        Add(registry, "Silo.List", _ => app.Silos.Select(s => new { s.Name, s.FilePath, s.IsDirty, Active = ReferenceEquals(s, app.Active) }).ToList(),
            [], "Lists the open Silos");
        Add(registry, "Silo.Active", _ => app.Active?.Name, [], "The name of the active Silo");
        Add(registry, "Silo.Activate", a => app.Activate(S(a, "Silo")!).Name, [new ActionParameter("Silo", typeof(string))], "Makes an open Silo the active one");
        Add(registry, "Silo.Save", a =>
                                   {
                                       app.Save(Silo(a));
                                       return null;
                                   }, [SiloArg], "Saves a Silo");
        Add(registry, "Silo.SaveAs", a =>
                                     {
                                         app.SaveAs(S(a, "Path")!, Silo(a));
                                         return null;
                                     }, [new ActionParameter("Path", typeof(string)), SiloArg], "Saves a Silo to another file");
        Add(registry, "Silo.Reload", a => app.Reload(Silo(a), a["DiscardChanges"] is true).FilePath,
            [SiloArg, new ActionParameter("DiscardChanges", typeof(bool), false, false)], "Closes a Silo and opens its file again");
        Add(registry, "Silo.Close", a =>
                                    {
                                        app.Close(Silo(a), a["SaveChanges"] is not false);
                                        return null;
                                    }, [SiloArg, new ActionParameter("SaveChanges", typeof(bool), false, true)], "Closes a Silo (saving it first, unless SaveChanges=false)");
        Add(registry, "Silo.IsDirty", a => app.IsDirty(Silo(a)), [SiloArg], "Whether a Silo has unsaved changes");

        // ---- the items in a Silo ----
        ActionParameter kind = new("Kind", typeof(string), Description: "enum, syntax, table, diagram, connection, binding, notebook, playground, script, snippet or stored"),
                        name = new("Name", typeof(string), Description: "The item's name (or its number)");
        const string contentNote = "The content as text: an enum's values one per line (Label or Label = Value); a syntax's regex pattern; a table's sheet JSON; " +
                                   "a diagram's draw.io XML; a connection's address (a path or a URI); a notebook's .ipynb JSON; a playground's, script's or snippet's code; a stored value's text";
        Add(registry, "Item.Kinds", _ => SiloItems.Kinds, [], "The kinds of item a Silo keeps");
        Add(registry, "Item.List", a => Items(a).List(S(a, "Kind")).Select(i => new { i.Kind, i.Name, i.Id, i.Modified }).ToList(),
            [new ActionParameter("Kind", typeof(string), false), SiloArg], "Lists the items of a kind (or all of them)");
        Add(registry, "Item.Get", a => Items(a).Read(S(a, "Kind")!, S(a, "Name")!), [kind, name, SiloArg], "An item's content as text");
        Add(registry, "Item.Create", a => Items(a).Create(S(a, "Kind")!, S(a, "Name")!, S(a, "Content"), S(a, "Language")).Name,
            [kind, name, new ActionParameter("Content", typeof(string), false, Description: contentNote + " (empty when left out)"),
             new ActionParameter("Language", typeof(string), false, Description: "A script's, notebook's or playground's language: csharp, fsharp, powershell, python, batch..."), SiloArg],
            "Makes an item in a Silo (Kind=connection makes a connection to the address given as Content)");
        Add(registry, "Item.Update", a => Items(a).Update(S(a, "Kind")!, S(a, "Name")!, S(a, "Content") ?? string.Empty).Name,
            [kind, name, new ActionParameter("Content", typeof(string), Description: contentNote), SiloArg], "Replaces an item's content");
        Add(registry, "Item.Rename", a => Items(a).Rename(S(a, "Kind")!, S(a, "Name")!, S(a, "NewName")!).Name,
            [kind, name, new ActionParameter("NewName", typeof(string)), SiloArg], "Gives an item another name");
        Add(registry, "Item.Delete", a => Items(a).Delete(S(a, "Kind")!, S(a, "Name")!), [kind, name, SiloArg], "Takes an item out of the Silo");
        Add(registry, "Item.Open", a =>
                                   {
                                       Items(a).Open(S(a, "Kind")!, S(a, "Name")!);
                                       return null;
                                   }, [kind, name, SiloArg], "Opens an item in the window");

        // ---- menus, toolbar, tools, the Terminal ----
        Add(registry, "Command.List", a => app.Commands.List(S(a, "Filter")).ToList(), [new ActionParameter("Filter", typeof(string), false)],
            "Lists the commands of the menus, the toolbar and the selected node");
        Add(registry, "Command.Run", a =>
                                     {
                                         app.Commands.Run(S(a, "Command")!);
                                         return null;
                                     }, [new ActionParameter("Command", typeof(string))], "Runs a menu or toolbar command by id or name");
        Add(registry, "Tool.List", _ => app.Tools.List().ToList(), [], "Lists the tools");
        Add(registry, "Tool.Toggle", a => app.Tools.Toggle(S(a, "Name")!), [name], "Opens or closes a tool; returns whether it is open");
        Add(registry, "Terminal.Run", a => app.Do(S(a, "Line")!), [new ActionParameter("Line", typeof(string))], "Runs a line as the Terminal pane would");
    }

    private static void Add(ActionRegistry registry, string id, Func<IReadOnlyDictionary<string, object?>, object?> run, ActionParameter[] parameters, string description)
    {
        // run off the UI thread: the API puts its work there and waits for it
        registry.Register(new DelegateAction(id, (a, _) => Task.Run(() => run(a)), parameters, description, true));
    }

    private static string? S(IReadOnlyDictionary<string, object?> a, string key) => a.TryGetValue(key, out var v) ? v?.ToString() : null;

    private static Model.OpenSilo? Silo(IReadOnlyDictionary<string, object?> a) =>
        S(a, "Silo") is { Length: > 0 } which ? SiloApi.Instance.Find(which) ?? throw new InvalidOperationException($"No open Silo is called '{which}'.") : null;

    private static SiloItems Items(IReadOnlyDictionary<string, object?> a) => Silo(a) is { } silo ? SiloApi.Instance.ItemsOf(silo) : SiloApi.Instance.Items;
}
