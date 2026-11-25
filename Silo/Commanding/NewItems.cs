using System.Reflection;
using Serilog;
using Silo.Explorer;
using Silo.Model;

namespace Silo.Commanding;

/// <summary>
///     The places in a Silo new things can be made in: what a container (an Explorer folder) says it is, and what a
///     <see cref="NewItemType" /> says it goes in. The Silo itself takes everything, the way a domain's root does in ADUC.
/// </summary>
public static class NewLocations
{
    /// <summary>The Silo itself (its node in the Explorer, and the Silo menu): every kind of new thing.</summary>
    public const string Silo = "silo";

    public const string Tables      = "tables";
    public const string Diagrams    = "diagrams";
    public const string Bindings    = "bindings";
    public const string Types       = "types";
    public const string Enums       = "types/enums";
    public const string Syntaxes    = "types/syntaxes";
    public const string Notebooks   = "notebooks";
    public const string Playgrounds = "playgrounds";
    public const string Scripts     = "scripts";
    public const string Snippets    = "snippets";
    public const string Keypairs    = "keypairs";
}

/// <summary>The headings the New menu sorts its entries under, in the order they are listed.</summary>
public static class NewCategories
{
    public const string Documents = "Documents", Data = "Data", Types = "Types", Security = "Security", Connections = "Connections";

    internal static readonly string[] Order = [Documents, Data, Types, Security, Connections];
}

/// <summary>Implemented by the model of a container node (a folder): where in the Silo it is, so its New menu offers what can be made there.</summary>
public interface INewItemContainer
{
    /// <summary>One of <see cref="NewLocations" />; null when nothing can be made in it.</summary>
    string? NewLocation { get; }
}

/// <summary>One choice of a <see cref="NewItemType" /> that comes in several kinds (a script's language, a table's template).</summary>
public sealed record NewItemVariant(string Key, string Header, Action Create, string? ToolTip = null, string? IconKey = null);

/// <summary>
///     A kind of thing that can be made in a Silo, for the New menu. Every concrete subclass with a parameterless constructor, in Silo
///     and in any assembly that references it, is found by <see cref="NewItems" />: writing the class is all it takes to add an entry.
/// </summary>
public abstract class NewItemType
{
    public string Id => GetType().FullName ?? GetType().Name;

    /// <summary>The entry's text ("_Notebook"); an underscore marks its access key.</summary>
    public abstract string Header { get; }

    public virtual string? IconKey => null;
    public virtual string? ToolTip => null;

    /// <summary>One of <see cref="NewCategories" /> (another name is listed after them).</summary>
    public virtual string Category => NewCategories.Documents;

    /// <summary>Its place within its category.</summary>
    public virtual int Order => 0;

    /// <summary>The containers it can be made in (<see cref="NewLocations" />); the Silo itself takes everything.</summary>
    public abstract IReadOnlyCollection<string> Locations { get; }

    /// <summary>Whether the Silo can hold it at all (its store has the table it needs); false leaves it out of the menu.</summary>
    public virtual bool IsAvailable(OpenSilo silo) => true;

    /// <summary>Whether it can be made now (false greys the entry out).</summary>
    public virtual bool CanCreate(OpenSilo silo) => silo.IsWritable;

    /// <summary>Its kinds, when it has several: the entry becomes a submenu of them. Empty: the entry runs <see cref="Create" />.</summary>
    public virtual IReadOnlyList<NewItemVariant> Variants(OpenSilo silo) => [];

    public virtual void Create(OpenSilo silo) { }
}

/// <summary>
///     The New menu: every <see cref="NewItemType" /> there is, found by searching the loaded assemblies for them, offered where it can be
///     made. The Silo menu shows the whole of it; a folder's right-click menu (and the Node menu) shows what goes in that folder.
/// </summary>
public static class NewItems
{
    private static volatile IReadOnlyList<NewItemType>? _types;

    static NewItems()
    {
        // an assembly loaded later (a plugin) may bring kinds of its own: search again the next time
        AppDomain.CurrentDomain.AssemblyLoad += (_, _) => _types = null;
    }

    /// <summary>Every kind of new thing, by category then order.</summary>
    public static IReadOnlyList<NewItemType> Types => _types ??= Discover();

    private static IReadOnlyList<NewItemType> Discover()
    {
        var    home  = typeof(NewItemType).Assembly;
        string name  = home.GetName().Name!;
        var    found = new List<NewItemType>();

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic) continue;
            if (assembly != home && !assembly.GetReferencedAssemblies().Any(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))) continue;

            Type?[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Searching {Assembly} for kinds of new things failed", assembly.GetName().Name);
                continue;
            }

            foreach (var type in types)
            {
                if (type is not { IsAbstract: false, IsGenericTypeDefinition: false } || !type.IsSubclassOf(typeof(NewItemType)) ||
                    type.GetConstructor(Type.EmptyTypes) is null) continue;

                try
                {
                    found.Add((NewItemType)Activator.CreateInstance(type)!);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Making the new-item kind {Type} failed", type.FullName);
                }
            }
        }

        return found.OrderBy(t => Rank(t.Category)).ThenBy(t => t.Category, StringComparer.Ordinal).ThenBy(t => t.Order)
                    .ThenBy(t => t.Header.Replace("_", string.Empty), StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static int Rank(string category)
    {
        int i = Array.IndexOf(NewCategories.Order, category);
        return i < 0 ? NewCategories.Order.Length : i;
    }

    /// <summary>Whether a kind can be made in <paramref name="location" />.</summary>
    public static bool Accepts(string location, NewItemType type) =>
        location == NewLocations.Silo || type.Locations.Contains(location, StringComparer.OrdinalIgnoreCase);

    /// <summary>The kinds that can be made in <paramref name="location" /> of <paramref name="silo" />.</summary>
    public static IReadOnlyList<NewItemType> For(OpenSilo? silo, string location) =>
        Types.Where(t => Accepts(location, t) && (silo is null || Safe(() => t.IsAvailable(silo), false))).ToList();

    /// <summary>The entries of the New menu for <paramref name="location" />: under category headings when there is more than one category.</summary>
    public static IReadOnlyList<ProvidedCommand> Entries(OpenSilo? silo, string location)
    {
        var  types    = For(silo, location);
        bool headings = types.Select(t => t.Category).Distinct().Count() > 1;
        var  entries  = new List<ProvidedCommand>();

        foreach (var type in types)
        {
            var     t     = type;
            string? group = headings ? t.Category : null;
            var     id    = "new." + t.Id;

            IReadOnlyList<NewItemVariant> variants = silo is null ? [] : Safe<IReadOnlyList<NewItemVariant>>(() => t.Variants(silo), []);
            if (variants.Count > 0)
            {
                var children = variants.Select(v => ProvidedCommand.From(id + "." + v.Key, v.Header, () => Run(t, v.Create), v.IconKey ?? t.IconKey,
                                                                         () => Safe(() => t.CanCreate(silo!), false), v.ToolTip, null, CommandPlacement.Menu));
                entries.Add(ProvidedCommand.Submenu(id, t.Header, children, group, t.IconKey, t.ToolTip));
            }
            else
            {
                entries.Add(ProvidedCommand.From(id, t.Header, () => Run(t, () => t.Create(silo!)), t.IconKey,
                                                 () => silo is not null && Safe(() => t.CanCreate(silo), false), t.ToolTip, group, CommandPlacement.Menu));
            }
        }

        return entries;
    }

    /// <summary>The New submenu for <paramref name="location" />; null when nothing can be made there.</summary>
    public static ProvidedCommand? Menu(OpenSilo? silo, string? location, string? menuGroup = null)
    {
        if (location is null) return null;

        var entries = Entries(silo, location);
        if (entries.Count == 0) return null;

        string tip = location == NewLocations.Silo ? "Make something new in the Silo" : "Make something new here";
        return ProvidedCommand.Submenu("new", "Ne_w", entries, null, "TbNew", tip) with { MenuGroup = menuGroup };
    }

    /// <summary>Where an Explorer node is, for its New menu: what it says, else what its model says; null for a node that is not a container.</summary>
    public static string? LocationOf(ExplorerNode node) => node.NewLocation ?? (node.Model as INewItemContainer)?.NewLocation;

    private static void Run(NewItemType type, Action create)
    {
        try
        {
            create();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Making a new {Kind} failed", type.Id);
            App.Status($"Could not make the new {type.Header.Replace("_", string.Empty).TrimEnd('.')}: {ex.Message}");
        }
    }

    private static T Safe<T>(Func<T> read, T fallback)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Asking a new-item kind failed");
            return fallback;
        }
    }
}
