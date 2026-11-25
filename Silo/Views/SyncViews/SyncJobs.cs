using Serilog;
using Silo.DbModel.Meta;
using Silo.Model;
using Silo.Sync;
using Silo.Ui.Windows;
using Silo.DbModel.Worlds;
using Silo.Providers.Data;
using Silo.Providers.Data.Validation;
using Silo.Tools.UnicodeExplorer;

namespace Silo.Views.SyncViews;

/// <summary>Making sync jobs and adding data movements to them, from the Sync Jobs pages.</summary>
public static class SyncJobs
{
    private const string AllTypes = "(all mapped types)";

    private static string Label(DataMovementKind kind) => SyncJobRunner.Label(kind);

    private static readonly DataMovementKind[] Kinds = Enum.GetValues<DataMovementKind>();

    /// <summary>Asks for the World type (optional) and interval of a new job, and adds it to the World.</summary>
    public static void NewJob(OpenSilo silo, CsWorld world, string? worldType = null)
    {
        if (silo.Data is not IDatabaseProvider db) return;

        var types = new List<string> { AllTypes };
        types.AddRange(world.Types.Select(t => t.Name));

        var form = new FormDialog(Owner(), "New Sync Job", $"A job that syncs {world.Name}. Add its data movements afterwards.");
        var type = form.AddChoice("World type", types, Math.Max(0, types.FindIndex(t => string.Equals(t, worldType, StringComparison.OrdinalIgnoreCase))),
                                  "One World type, or all the types that are mapped");
        var every = form.AddNumber("Runs every (minutes)", 0, 0, 7 * 24 * 60, "0: the job is run by hand");
        var first = form.AddChoice("First data movement", ["(none)", .. Kinds.Select(Label)], 0);
        if (!form.Ask()) return;

        Save(db, world, type.Index == 0 ? null : world.Types[type.Index - 1], every.Value, first.Index);
    }

    /// <summary>Asks for the name of a new Metaverse type and adds it.</summary>
    public static void NewType(OpenSilo silo)
    {
        if (silo.Data is not (IDatabaseProvider db and IEntityStore store)) return;

        string? name = PromptDialog.Ask("New Type", "The name of the Metaverse type:", "Create");
        if (name is null) return;

        var types = store.ListItems<MvType>();
        if (types.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            App.Status($"The Metaverse already has a type \"{name}\"");
            return;
        }

        if (!db.AddItem(new MvType { Id = types.Select(t => t.Id).DefaultIfEmpty(0).Max() + 1, Name = name })) App.Status("The type could not be added");
    }

    /// <summary>Asks for a World type that is not mapped yet, and maps it to the Metaverse type (every field imported, every object projected).</summary>
    public static void AddPeer(OpenSilo silo, string mvType)
    {
        if (silo.Data is not (IDatabaseProvider db and IEntityStore store)) return;

        var peers = SyncSnapshot.Load(store).Worlds
                                .SelectMany(w => w.Types.Where(t => w.MvTypeOf(t.Name) is null).Select(t => (World: w, Type: t)))
                                .ToList();
        if (peers.Count == 0)
        {
            App.Status("Every World type is mapped already. Use \"Sync to Metaverse...\" on a source to add a World.");
            return;
        }

        var form = new FormDialog(Owner(), "Add Peer World", $"Maps a World type to {mvType}, importing every field and projecting every object.");
        var pick = form.AddChoice("World type", peers.Select(p => $"{p.World.Name} / {p.Type.Name}"), 0);
        if (!form.Ask()) return;

        var (world, type) = peers[pick.Index];
        var sync   = new InboundSync(db, store);
        var fields = store.ListItems<WorldField>(world.Key).Where(f => f.WorldType?.Id == type.Id).ToList();
        sync.EnsureMapping(world.World, type, fields, mvType);
        sync.EnsureJob(world.World, type);
    }

    /// <summary>Asks for one of the sync peers of the Metaverse type, and makes a job for it.</summary>
    public static void NewJobFor(OpenSilo silo, string mvType)
    {
        if (silo.Data is not (IDatabaseProvider db and IEntityStore store)) return;

        var s     = SyncSnapshot.Load(store);
        var peers = s.MvTypes.Where(t => SyncSnapshot.IsType(mvType, t)).SelectMany(s.PeersOf).ToList();
        if (peers.Count == 0)
        {
            App.Status($"No World flows into {mvType} yet: add a peer World first");
            return;
        }

        var form  = new FormDialog(Owner(), "New Sync Job", $"A job that syncs a World type into {mvType}.");
        var pick  = form.AddChoice("Sync peer", peers.Select(p => $"{p.World.Name} / {p.WorldType}"), 0);
        var every = form.AddNumber("Runs every (minutes)", 0, 0, 7 * 24 * 60, "0: the job is run by hand");
        var first = form.AddChoice("First data movement", ["(none)", .. Kinds.Select(Label)], 0);
        if (!form.Ask()) return;

        var peer = peers[pick.Index];
        Save(db, peer.World, peer.World.Types.FirstOrDefault(t => string.Equals(t.Name, peer.WorldType, StringComparison.OrdinalIgnoreCase)), every.Value, first.Index);
    }

    private static void Save(IDatabaseProvider db, CsWorld world, WorldType? type, double minutes, int first)
    {
        var job = new WorldSync
                  {
                      Key          = WorldSync.NewKey(),
                      World        = world.World,
                      WorldType    = type,
                      SyncInterval = TimeSpan.FromMinutes(minutes),
                      SyncType     = SyncType.Default,
                      ImportType   = ImportType.Delta,
                      Movements    = first == 0 ? [] : [Kinds[first - 1]]
                  };
        if (!db.AddItem(job)) App.Status("The sync job could not be added");
    }

    /// <summary>Asks which job and which data movement, and appends the movement to the job's.</summary>
    public static void AddMovement(OpenSilo silo, IReadOnlyList<SyncJob> jobs, string? selected = null)
    {
        if (silo.Data is not IDatabaseProvider db || jobs.Count == 0) return;

        var form = new FormDialog(Owner(), "Add Data Movement", "The movement runs after the ones the job has.");
        var pick = form.AddChoice("Sync job", jobs.Select(j => j.Title), Math.Max(0, jobs.ToList().FindIndex(j => j.Key == selected)));
        var kind = form.AddChoice("Data movement", Kinds.Select(Label), 0);
        if (!form.Ask()) return;

        var job      = jobs[pick.Index].Job;
        string key   = jobs[pick.Index].Key;
        var previous = job.Movements;
        var next     = new List<DataMovementKind>(previous) { Kinds[kind.Index] };

        try
        {
            // a job has no key: it is found by all its values, so the old row goes before the job changes
            db.RemoveItem(job);
            job.Key       = key; // a job made by an older build keeps the key its runs know it by
            job.Movements = next;
            if (!db.AddItem(job)) throw new InvalidOperationException("The job could not be saved");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not add a data movement to a sync job");
            job.Movements = previous;
            db.AddItem(job);
            App.Status("The data movement could not be added: " + ex.Message);
        }
    }

    private static Window? Owner()
    {
        return Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible) ?? Application.Current?.MainWindow;
    }
}
