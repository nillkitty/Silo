using Silo.DbModel.Meta;
using Silo.DbModel.Worlds;
using Silo.Providers.Data;

namespace Silo.Views.SyncViews;

/// <summary>A World of the connector space with what it holds.</summary>
public sealed record CsWorld(World World, IReadOnlyList<WorldType> Types, IReadOnlyList<CsObj> Objects, IReadOnlyList<WorldMapping> Mappings,
                             IReadOnlyList<WorldSync> Jobs)
{
    public string Key  => World.Key;
    public string Name => World.DisplayName is { Length: > 0 } n ? n : World.Key;

    public IEnumerable<CsObj> ObjectsOf(string worldType)
    {
        return Objects.Where(o => string.Equals(o.WorldType, worldType, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The Metaverse type the World type flows into, if it is mapped.</summary>
    public string? MvTypeOf(string worldType)
    {
        return Mappings.Where(m => string.Equals(m.WorldType?.Name, worldType, StringComparison.OrdinalIgnoreCase))
                       .OrderByDescending(m => m.Priority)
                       .FirstOrDefault()
                      ?.MvTypeName;
    }
}

/// <summary>A sync job of a World type, with its last run and its runs (newest first).</summary>
/// <param name="Key">Identifies the job: its own key, or for a job made by an older build its World and type.</param>
public sealed record SyncJob(CsWorld World, WorldSync Job, string WorldType, string Key, SyncRun? LastRun, IReadOnlyList<SyncRun> Runs)
{
    public string Title => $"{World.Name} / {WorldType}";
}

/// <summary>One data movement of a sync job: the <paramref name="Index" />th it runs.</summary>
public sealed record JobStep(SyncJob Job, int Index, DataMovementKind Kind);

/// <summary>A row of a Metaverse type's sync peers: one World type that flows into it.</summary>
public sealed record SyncPeer(CsWorld World, string WorldType, int Total, int Connected, int Pending);

/// <summary>
///     Everything the Metaverse and Connector Space pages show, read from the Silo at once (off the UI thread), with the questions they
///     ask of it.
/// </summary>
public sealed class SyncSnapshot
{
    public IReadOnlyList<MvType>           MvTypes    { get; private init; } = [];
    public IReadOnlyList<MvTypeHierarchy>  Hierarchy  { get; private init; } = [];
    public IReadOnlyList<MvObj>            MvObjs     { get; private init; } = [];
    public IReadOnlyList<Connector>        Connectors { get; private init; } = [];
    public IReadOnlyList<ConnectorPending> Pending    { get; private init; } = [];
    public IReadOnlyList<SyncRun>          Runs       { get; private init; } = [];
    public IReadOnlyList<CsWorld>          Worlds     { get; private init; } = [];

    private Dictionary<(string World, string WorldType, string Key), Connector> _byCs = new();
    private Dictionary<long, MvObj>                                             _mvById = new();
    private HashSet<long>                                                       _exporting = [];

    public static SyncSnapshot Load(IEntityStore store)
    {
        var worlds = store.ListWorlds()
                          .Where(w => !string.Equals(w.Key, LocalWorld.Key, StringComparison.OrdinalIgnoreCase))
                          .OrderBy(w => w.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                          .Select(w => new CsWorld(w, store.ListItems<WorldType>(w.Key).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                                                   store.ListItems<CsObj>(w.Key), store.ListItems<WorldMapping>(w.Key), store.ListItems<WorldSync>(w.Key)))
                          .ToList();

        var snapshot = new SyncSnapshot
                       {
                           MvTypes    = store.ListItems<MvType>().OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                           Hierarchy  = store.ListItems<MvTypeHierarchy>(),
                           MvObjs     = store.ListItems<MvObj>(),
                           Connectors = store.ListItems<Connector>(),
                           Pending    = store.ListItems<ConnectorPending>(),
                           Runs       = store.ListItems<SyncRun>().OrderByDescending(r => r.Started).ThenByDescending(r => r.Id).ToList(),
                           Worlds     = worlds
                       };

        foreach (var c in snapshot.Connectors) snapshot._byCs.TryAdd((c.World.ToLowerInvariant(), c.WorldType.ToLowerInvariant(), c.Key), c);
        foreach (var o in snapshot.MvObjs) snapshot._mvById[o.Id] = o;
        snapshot._exporting = snapshot.Pending.Where(p => p.Connector is not null && (p.Create is not null || p.Update is not null || p.Delete is not null))
                                      .Select(p => p.Connector.Id)
                                      .ToHashSet();
        return snapshot;
    }

    // ---- the Metaverse --------------------------------------------------------------------------

    public IEnumerable<MvObj> ObjectsOf(MvType type)
    {
        return MvObjs.Where(o => o.Type?.Id == type.Id);
    }

    public int CountOf(MvType type)
    {
        return MvObjs.Count(o => o.Type?.Id == type.Id);
    }

    /// <summary>The connectors of a Metaverse object.</summary>
    public IEnumerable<Connector> ConnectorsOf(MvObj obj)
    {
        return Connectors.Where(c => c.MvObj?.Id == obj.Id);
    }

    /// <summary>The World types that flow into the Metaverse type (by their mapping), with how far they got.</summary>
    public IReadOnlyList<SyncPeer> PeersOf(MvType type)
    {
        var peers = new List<SyncPeer>();
        foreach (var world in Worlds)
        foreach (var worldType in world.Types.Where(t => IsType(world.MvTypeOf(t.Name), type)))
        {
            var objects = world.ObjectsOf(worldType.Name).Where(o => !o.State.HasFlag(CsObjState.Gone)).ToList();
            peers.Add(new SyncPeer(world, worldType.Name, objects.Count, objects.Count(o => ConnectorOf(world, o) is not null),
                                   objects.Count(o => o.State.HasFlag(CsObjState.PendingInboundSync))));
        }

        return peers;
    }

    /// <summary>The connector space objects of the World types that flow into the Metaverse type.</summary>
    public IEnumerable<(CsWorld World, CsObj Obj)> PeerObjectsOf(MvType type)
    {
        foreach (var world in Worlds)
        foreach (var obj in world.Objects.Where(o => IsType(world.MvTypeOf(o.WorldType), type)))
            yield return (world, obj);
    }

    // ---- the connector space --------------------------------------------------------------------

    public Connector? ConnectorOf(CsWorld world, CsObj obj)
    {
        return _byCs.GetValueOrDefault((world.Key.ToLowerInvariant(), obj.WorldType.ToLowerInvariant(), obj.Key));
    }

    /// <summary>
    ///     Whether the object's Metaverse object changed (from another World) since the object last flowed: the change has not been
    ///     evaluated outbound towards this World yet.
    /// </summary>
    public bool PendingOutbound(CsWorld world, CsObj obj)
    {
        return ConnectorOf(world, obj) is { MvObj: { } mv } && _mvById.TryGetValue(mv.Id, out var current) &&
               (obj.Synced is not { } synced || current.Modified > synced.AddSeconds(1));
    }

    /// <summary>Whether a change to the object waits to be exported to its source.</summary>
    public bool PendingExport(CsWorld world, CsObj obj)
    {
        return ConnectorOf(world, obj) is { } c && _exporting.Contains(c.Id);
    }

    /// <summary>The export failures of the object's connector, if it has any.</summary>
    public ConnectorPending? ExportFailure(CsWorld world, CsObj obj)
    {
        return ConnectorOf(world, obj) is { } c ? Pending.FirstOrDefault(p => p.Connector?.Id == c.Id && p.Failures > 0) : null;
    }

    // ---- jobs and movements ----------------------------------------------------------------------

    public IEnumerable<SyncJob> Jobs(Func<CsWorld, string, bool>? where = null)
    {
        foreach (var world in Worlds)
        foreach (var job in world.Jobs)
        {
            string type = job.WorldType?.Name ?? "(all types)";
            if (where is not null && !where(world, type)) continue;

            string key  = KeyOf(world, job);
            var    runs = Runs.Where(r => string.Equals(r.Job, key, StringComparison.OrdinalIgnoreCase)).ToList();

            // a job that has not run yet shows the last movement of its World type made by hand
            var last = runs.FirstOrDefault(r => r.Status != SyncRunStatus.Running) ??
                       Runs.FirstOrDefault(r => r.Status != SyncRunStatus.Running && r.Job.Length == 0 && string.Equals(r.World, world.Key, StringComparison.OrdinalIgnoreCase) &&
                                                (job.WorldType is null || string.Equals(r.WorldType, type, StringComparison.OrdinalIgnoreCase)));
            yield return new SyncJob(world, job, type, key, last, runs);
        }
    }

    /// <summary>The key of a job: its own, or for a job made by an older build (which has none) its World and type.</summary>
    public static string KeyOf(CsWorld world, WorldSync job)
    {
        return job.Key is { Length: > 0 } k ? k : $"{world.Key}/{job.WorldType?.Name ?? "*"}";
    }

    /// <summary>The data movements of the jobs, in the order each job runs them.</summary>
    public static IEnumerable<JobStep> Steps(IEnumerable<SyncJob> jobs)
    {
        return jobs.SelectMany(j => j.Job.Movements.Select((kind, i) => new JobStep(j, i + 1, kind)));
    }

    public CsWorld? WorldOf(SyncRun run)
    {
        return Worlds.FirstOrDefault(w => string.Equals(w.Key, run.World, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsType(string? name, MvType type)
    {
        return name is not null && string.Equals(name, type.Name, StringComparison.OrdinalIgnoreCase);
    }
}
