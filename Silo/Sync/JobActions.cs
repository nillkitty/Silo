using Silo.DbModel.Meta;
using Silo.DbModel.Worlds;
using Silo.Providers.Data;
using Silo.Providers.Data.Sync;
using Silo.Roles;

namespace Silo.Sync;

/// <summary>What a job's actions share while it runs: the sync, the World, the job's stop token, and the World's source (reached once).</summary>
public sealed class JobRun(InboundSync sync, World world, CancellationToken cancel)
{
    private ISchema? _source;
    private bool     _sought;

    public InboundSync       Sync   { get; } = sync;
    public World             World  { get; } = world;
    public CancellationToken Cancel { get; } = cancel;

    /// <summary>The source the World stands for; null when it cannot be reached.</summary>
    public ISchema? Source
    {
        get
        {
            if (_sought) return _source;

            _sought = true;
            return _source = AutoAddService.ContainerFor(World.Uri) as ISchema;
        }
    }
}

/// <summary>The actions a sync job can run, one for each <see cref="DataMovementKind" />.</summary>
internal static class JobActions
{
    public static IReadOnlyList<IJobAction> All { get; } =
    [
        new ImportAction(false), new SyncAction(false), new ExportAction(), new ImportAction(true), new SyncAction(true)
    ];

    public static IJobAction For(DataMovementKind kind) => All.First(a => a.Kind == kind);
}

/// <summary>Reads the source's objects of the type into the World (connector space).</summary>
internal sealed class ImportAction(bool full) : IJobAction
{
    public DataMovementKind Kind => full ? DataMovementKind.FullImport : DataMovementKind.DeltaImport;

    public string DisplayName => full ? "Full Import" : "Delta Import";

    public int Run(JobRun run, WorldType type)
    {
        if (run.Source is not { } source)
        {
            string why = $"The source of {run.World.DisplayName} cannot be reached ({run.World.Uri})";
            run.Sync.Record(MovementKind.Import, run.World, type, true, SyncRunStatus.Failed, why);
            throw new InvalidOperationException(why);
        }

        // a source cannot say what changed, so a delta import reads everything too (it only marks what did change)
        var imported = run.Sync.Import(run.World, type, source.GetObjects(type.Name, run.Cancel), run.Cancel);
        return imported.Added + imported.Updated + imported.Gone;
    }
}

/// <summary>Flows the World's objects of the type into the Metaverse: what changed, or (full) everything.</summary>
internal sealed class SyncAction(bool full) : IJobAction
{
    public DataMovementKind Kind => full ? DataMovementKind.FullSync : DataMovementKind.DeltaSync;

    public string DisplayName => full ? "Full Sync" : "Delta Sync";

    public int Run(JobRun run, WorldType type)
    {
        var synced = run.Sync.Sync(run.World, type, full, run.Cancel);
        return synced.Projected + synced.Joined + synced.Updated;
    }
}

/// <summary>Writes the Metaverse's changes out to the source. Not built yet: the run is recorded as failed, and the job goes on.</summary>
internal sealed class ExportAction : IJobAction
{
    public DataMovementKind Kind => DataMovementKind.Export;

    public string DisplayName => "Export";

    public int Run(JobRun run, WorldType type)
    {
        run.Sync.Record(MovementKind.Export, run.World, type, false, SyncRunStatus.Failed, "Exporting is not built yet: nothing was written to the source");
        return 0;
    }
}
