using Silo.Commanding;
using Silo.Model;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Serilog;
using Silo.DbModel.Meta;
using Silo.DbModel.Worlds;
using Silo.Providers.Data;
using Silo.Views.SyncViews;

namespace Silo.Nav;

/// <summary>
///     The Metaverse and Connector Space branches of a Silo's node. Their lower levels follow the Silo: a node per Metaverse type under
///     Type Hierarchy, and a node per World and World type under Connector Space, added and removed as syncs create them.
/// </summary>
/// <remarks>
///     Metaverse ▸ Type Hierarchy ▸ <c>type</c> ▸ Sync Peers (▸ Movements), Sync Jobs, Connectors, Disconnectors, Faulted.<br />
///     Connector Space ▸ <c>World</c> ▸ <c>World type</c> ▸ Movements, Sync Jobs, Instance List.
/// </remarks>
public static partial class AppNavTree
{
    private static AppNavNode _buildMetaverse(AppNavItem siloParent, OpenSilo silo)
    {
        string id = ViewId(silo);
        var hierarchy = (AppNavNode?)null;
        var metaverse = _group("Metaverse", "DataModelling", siloParent, mv =>
                                                                      {
                                                                          hierarchy = _with(_group("Type Hierarchy", "HierarchyStructure", mv, _ => [],
                                                                                                   "The Metaverse types and how each is synced",
                                                                                                   _syncView("Type Hierarchy", $"{id}/types", () => SyncPages.TypeHierarchy(silo))),
                                                                                            "mv.newType", "_New Type…", () => SyncJobs.NewType(silo));
                                                                          return [hierarchy];
                                                                      }, "The objects the Silo has gathered from its Worlds", _syncView("Metaverse", $"{id}", () => SyncPages.Metaverse(silo)));

        _follow(silo, () => _syncTypes(silo, hierarchy!));
        return metaverse;
    }

    private static AppNavNode _buildConnectorSpace(AppNavItem siloParent, OpenSilo silo)
    {
        string id    = ViewId(silo);
        var    space = _group("Connector Space", "Database5", siloParent, _ => [], "The Worlds the Silo syncs with, as last imported",
                              _syncView("Connector Space", $"{id}/cs", () => SyncPages.ConnectorSpace(silo)));

        _follow(silo, () => _syncWorlds(silo, space));
        return space;
    }

    /// <summary>Calls <paramref name="sync" /> now and whenever the Silo changes (at most once a second).</summary>
    private static void _follow(OpenSilo silo, Action sync)
    {
        void Safe()
        {
            try
            {
                sync();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not bring the Metaverse navigation up to date");
            }
        }

        Safe();
        _ = new ChangeThrottle(silo.Data, TimeSpan.FromSeconds(1), Safe); // kept alive by the provider's Changed event, as long as the Silo is open
    }

    private static void _syncTypes(OpenSilo silo, AppNavNode hierarchy)
    {
        if (silo.Data is not IEntityStore store) return;

        string id    = ViewId(silo);
        var    types = store.ListItems<MvType>().Select(t => t.Name).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();

        _reconcile(hierarchy.Children, types, n => n.Item.Text, name =>
                   {
                       string key = $"{id}/type/{name}";
                       return _with(_group(name, "DataModel", hierarchy.Item, type => new[]
                                                                               {
                                                                                   _group("Sync Peers", "DataExchange", type, peers => new[]
                                                                                                                                  {
                                                                                                                                      _leaf("Movements", "Transfer1", peers, "The data movements into the type",
                                                                                                                                            _syncView($"{name} — Movements", $"{key}/movements", () => SyncPages.MvMovements(silo, name)))
                                                                                                                                  }, "The World types that flow into the type",
                                                                                          _syncView($"{name} — Sync Peers", $"{key}/peers", () => SyncPages.SyncPeers(silo, name))),
                                                                                   _with(_leaf("Sync Jobs", "Schedule", type, "The jobs that sync into the type",
                                                                                               _syncView($"{name} — Sync Jobs", $"{key}/jobs", () => SyncPages.MvJobs(silo, name))),
                                                                                         "mv.newJob", "_New Sync Job…", () => SyncJobs.NewJobFor(silo, name)),
                                                                                   _leaf("Connectors", "Link", type, "The type's objects and the World objects linked to them",
                                                                                         _syncView($"{name} — Connectors", $"{key}/connectors", () => SyncPages.Connectors(silo, name))),
                                                                                   _leaf("Disconnectors", "Exclude", type, "World objects of the sync peers not linked to a Metaverse object",
                                                                                         _syncView($"{name} — Disconnectors", $"{key}/disconnectors", () => SyncPages.Disconnectors(silo, name))),
                                                                                   _leaf("Faulted", "Fire", type, "World objects that cannot be synced: join collisions, failed imports and exports, invalid keys",
                                                                                         _syncView($"{name} — Faulted", $"{key}/faulted", () => SyncPages.Faulted(silo, name)))
                                                                               }, "Metaverse type", _syncView(name, key, () => SyncPages.MvTypeOverview(silo, name))),
                                    "mv.addPeer", "Add _Peer World…", () => SyncJobs.AddPeer(silo, name));
                   });
    }

    /// <summary>Adds a command of its own to the node's right-click menu.</summary>
    private static AppNavNode _with(AppNavNode node, string id, string header, Action run)
    {
        node.Extras.Add(ProvidedCommand.From(id, header, run, placement: CommandPlacement.Menu));
        return node;
    }

    private static void _syncWorlds(OpenSilo silo, AppNavNode space)
    {
        if (silo.Data is not IEntityStore store) return;

        string id = ViewId(silo);
        var worlds = store.ListWorlds()
                          .Where(w => !string.Equals(w.Key, LocalWorld.Key, StringComparison.OrdinalIgnoreCase))
                          .OrderBy(w => w.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                          .ToList();

        _reconcile(space.Children, worlds.Select(w => w.Key).ToList(), n => n.Item.Description, key =>
                   {
                       var world = worlds.First(w => w.Key == key);
                       string title = world.DisplayName is { Length: > 0 } d ? d : key;
                       return _group(title, "Server1", space.Item, _ => [], key, _syncView(title, $"{id}/world/{key}", () => SyncPages.World(silo, key, title)));
                   });

        // the types of each World
        foreach (var node in space.Children)
        {
            string key   = node.Item.Description;
            var    types = store.ListItems<WorldType>(key).Select(t => t.Name).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
            _reconcile(node.Children, types, n => n.Item.Text, name =>
                       {
                           string at = $"{id}/world/{key}/{name}";
                           return _group(name, "DataStructure", node.Item, type => new[]
                                                                                  {
                                                                                      _leaf("Movements", "Transfer1", type, "The data movements of the World type",
                                                                                            _syncView($"{name} — Movements", $"{at}/movements", () => SyncPages.WorldMovements(silo, key, name))),
                                                                                      _leaf("Sync Jobs", "Schedule", type, "The jobs that import and sync the World type",
                                                                                            _syncView($"{name} — Sync Jobs", $"{at}/jobs", () => SyncPages.WorldJobs(silo, key, name))),
                                                                                      _leaf("Instance List", "Checklist", type, "The objects of the World type and what waits to flow",
                                                                                            _syncView($"{name} — Instances", $"{at}/instances", () => SyncPages.Instances(silo, key, name)))
                                                                                  }, "World type", _syncView(name, at, () => SyncPages.WorldType(silo, key, name)));
                       });
        }
    }

    /// <summary>
    ///     Makes <paramref name="children" /> one node per key of <paramref name="keys" />, in that order: nodes that are there already are kept
    ///     (so they stay expanded), the missing ones made, the others removed.
    /// </summary>
    private static void _reconcile(ObservableCollection<AppNavNode> children, IReadOnlyList<string> keys, Func<AppNavNode, string> keyOf,
                                   Func<string, AppNavNode> make)
    {
        for (int i = 0; i < keys.Count; i++)
        {
            int at = -1;
            for (int j = i; j < children.Count; j++)
                if (string.Equals(keyOf(children[j]), keys[i], StringComparison.OrdinalIgnoreCase))
                {
                    at = j;
                    break;
                }

            if (at == i) continue;
            if (at > i) children.Move(at, i);
            else children.Insert(i, make(keys[i]));
        }

        while (children.Count > keys.Count) children.RemoveAt(children.Count - 1);
    }

    /// <summary>A view of a Silo's Metaverse: its tab is the Silo's own (two open Silos do not share one).</summary>
    private static AppView _syncView(string name, string key, Func<UIElement> build)
    {
        return new SimpleAppView(name, build) { Key = "view:mv/" + key };
    }

    private static string ViewId(OpenSilo silo)
    {
        return RuntimeHelpers.GetHashCode(silo).ToString("x");
    }
}
