using Silo.Model;
using System.Windows.Controls;
using Serilog;
using Silo.DbModel.Meta;
using Silo.DbModel.Worlds;
using Silo.Providers.Data;
using Silo.Providers.Data.Validation;
using Silo.Sync;
using Silo.Tasks;

namespace Silo.Views.SyncViews;

/// <summary>
///     The pages of the Metaverse (its types, their sync peers, movements, jobs, connectors, disconnectors and faulted objects) and of the
///     Connector Space (its Worlds, their types, movements, jobs and instances). Each is a <see cref="SyncPage" />, so it follows the
///     Silo as it changes.
/// </summary>
public static class SyncPages
{
    private const int Recent = 200; // movements shown at most

    // ---- the Metaverse ---------------------------------------------------------------------------

    /// <summary>The Metaverse at a glance: its types, the sync jobs, the sync peers of one type, and the latest data movements.</summary>
    public static SyncPage Metaverse(OpenSilo silo)
    {
        string? selected = null;
        return new SyncPage(silo, "Metaverse", "The objects the Silo has gathered from its Worlds, and how they got there.", (s, page) =>
               {
                   var type = s.MvTypes.FirstOrDefault(t => SyncSnapshot.IsType(selected, t)) ?? s.MvTypes.FirstOrDefault();
                   var wrap = new WrapPanel();
                   wrap.Children.Add(TypesPanel(s, t =>
                                                   {
                                                       selected = t.Name;
                                                       page.Refresh();
                                                   }));
                   wrap.Children.Add(SyncUi.Panel("Sync Jobs", SyncUi.Table(SyncUi.JobColumns, s.Jobs(), "No sync jobs yet.")));
                   var all = new StackPanel();
                   if (type is not null) all.Children.Add(PeersPanel(s, type));
                   all.Children.Add(MovementsPanel("Data Movements", s.Runs.Take(Recent)));
                   wrap.Children.Add(all);
                   return wrap;
               });
    }

    public static SyncPage TypeHierarchy(OpenSilo silo)
    {
        return new SyncPage(silo, "Type Hierarchy", "The Metaverse types, what they inherit or include, and how many objects each has.", (s, page) =>
               {
                   IReadOnlyList<SyncColumn> columns =
                   [
                       new("Type", 200, r => ((MvType)r).DisplayName is { Length: > 0 } d ? d : ((MvType)r).Name),
                       new("Objects", 90, r => SyncUi.Count(s.CountOf((MvType)r))),
                       new("Inherits", 160, r => string.Join(", ", s.Hierarchy.Where(h => h.Subject?.Id == ((MvType)r).Id && h.Relation == TypeRelation.Inheritance).Select(h => h.Target?.Name))),
                       new("Includes", 160, r => string.Join(", ", s.Hierarchy.Where(h => h.Subject?.Id == ((MvType)r).Id && h.Relation == TypeRelation.Auxiliary).Select(h => h.Target?.Name))),
                       new("Sync peers", 90, r => SyncUi.Count(s.PeersOf((MvType)r).Count)),
                       new("Auxiliary", 80, r => SyncUi.YesNo(((MvType)r).Flags.HasFlag(MvTypeFlags.Auxiliary)))
                   ];
                   page.SetTools(SyncUi.Button("New Type…", () => SyncJobs.NewType(silo), silo.IsWritable));
                   return SyncUi.Panel("Metaverse types", SyncUi.Table(columns, s.MvTypes, "The Metaverse has no types yet. Use \"Sync to Metaverse...\" on a folder or other source to bring its objects in."));
               });
    }

    /// <summary>One Metaverse type: its sync peers, its jobs and its latest movements.</summary>
    public static SyncPage MvTypeOverview(OpenSilo silo, string name)
    {
        return ForType(silo, name, string.Empty, (s, type) =>
                       {
                           var stack = new StackPanel();
                           stack.Children.Add(PeersPanel(s, type));
                           stack.Children.Add(SyncUi.Panel("Sync Jobs", SyncUi.Table(SyncUi.JobColumns, JobsOf(s, type), "No sync job flows into this type.")));
                           stack.Children.Add(MovementsPanel("Data Movements", RunsOf(s, type).Take(Recent)));
                           return stack;
                       });
    }

    public static SyncPage SyncPeers(OpenSilo silo, string name)
    {
        return ForType(silo, name, "Sync Peers", (s, type) => PeersPanel(s, type),
                       (_, _, page) => page.SetTools(SyncUi.Button("Add Peer World…", () => SyncJobs.AddPeer(silo, name), silo.IsWritable)));
    }

    /// <summary>The data movements the type's sync jobs run, and the ones that ran (by a job or by hand).</summary>
    public static SyncPage MvMovements(OpenSilo silo, string name)
    {
        return ForType(silo, name, "Movements", (s, type) => MovementsView(JobsOf(s, type), RunsOf(s, type)));
    }

    public static SyncPage MvJobs(OpenSilo silo, string name)
    {
        return ForType(silo, name, "Sync Jobs", (s, type, page) => JobsView(silo, page, JobsOf(s, type).ToList(), () => SyncJobs.NewJobFor(silo, name),
                                                                           "No sync job flows into this type. Use New Sync Job… to make one."));
    }

    /// <summary>The Metaverse objects of the type, with the World objects linked to each.</summary>
    public static SyncPage Connectors(OpenSilo silo, string name)
    {
        return ForType(silo, name, "Connectors", (s, type) =>
                       {
                           IReadOnlyList<SyncColumn> columns =
                           [
                               new("Name", 220, r => NameOf((MvObj)r)),
                               new("Connectors", 80, r => SyncUi.Count(s.ConnectorsOf((MvObj)r).Count())),
                               new("Linked to", 360, r => string.Join(", ", s.ConnectorsOf((MvObj)r).Select(c => $"w-{c.World} ({c.LinkedVia})"))),
                               new("Modified", 130, r => SyncUi.When(((MvObj)r).Modified)),
                               new("Key", 260, r => ((MvObj)r).Key)
                           ];
                           var rows = s.ObjectsOf(type).OrderBy(NameOf, StringComparer.CurrentCultureIgnoreCase).ToList();
                           return SyncUi.Panel($"Connectors ({SyncUi.Count(rows.Count)})", SyncUi.Table(columns, rows, "The type has no objects yet."));
                       });
    }

    /// <summary>The World objects of the type's sync peers that are not linked to a Metaverse object.</summary>
    public static SyncPage Disconnectors(OpenSilo silo, string name)
    {
        return ForType(silo, name, "Disconnectors", (s, type) =>
                       {
                           var rows = s.PeerObjectsOf(type).Where(p => !p.Obj.State.HasFlag(CsObjState.Gone) && p.Obj.Fault == CsFault.None && s.ConnectorOf(p.World, p.Obj) is null)
                                       .Cast<object>()
                                       .ToList();
                           return SyncUi.Panel($"Disconnectors ({SyncUi.Count(rows.Count)})",
                                               SyncUi.Table(PeerObjectColumns(s, false), rows, "Every object of the sync peers is linked to a Metaverse object."));
                       });
    }

    /// <summary>
    ///     The World objects of the type's sync peers that cannot be synced: join collisions, failed exports and imports, and objects with an
    ///     invalid or missing key or reference.
    /// </summary>
    public static SyncPage Faulted(OpenSilo silo, string name)
    {
        return ForType(silo, name, "Faulted", (s, type) =>
                       {
                           var rows = s.PeerObjectsOf(type).Where(p => p.Obj.Fault != CsFault.None || s.ExportFailure(p.World, p.Obj) is not null).Cast<object>().ToList();
                           return SyncUi.Panel($"Faulted ({SyncUi.Count(rows.Count)})", SyncUi.Table(PeerObjectColumns(s, true), rows, "No object of the sync peers is faulted."));
                       });
    }

    // ---- the Connector Space ---------------------------------------------------------------------

    public static SyncPage ConnectorSpace(OpenSilo silo)
    {
        return new SyncPage(silo, "Connector Space", "The Worlds the Silo syncs with, and their objects as last imported.", (s, _) =>
               {
                   IReadOnlyList<SyncColumn> columns =
                   [
                       new("World", 200, r => ((CsWorld)r).Name),
                       new("Key", 160, r => "w-" + ((CsWorld)r).Key),
                       new("Provider", 100, r => ((CsWorld)r).World.Provider),
                       new("Types", 60, r => SyncUi.Count(((CsWorld)r).Types.Count)),
                       new("Objects", 80, r => SyncUi.Count(((CsWorld)r).Objects.Count(o => !o.State.HasFlag(CsObjState.Gone)))),
                       new("Connectors", 80, r => SyncUi.Count(((CsWorld)r).Objects.Count(o => s.ConnectorOf((CsWorld)r, o) is not null))),
                       new("Pending", 70, r => SyncUi.Count(((CsWorld)r).Objects.Count(o => o.State.HasFlag(CsObjState.PendingInboundSync)))),
                       new("Faulted", 70, r => SyncUi.Count(((CsWorld)r).Objects.Count(o => o.Fault != CsFault.None))),
                       new("Source", 320, r => ((CsWorld)r).World.Uri?.ToString() ?? string.Empty)
                   ];
                   var stack = new StackPanel();
                   stack.Children.Add(SyncUi.Panel("Worlds", SyncUi.Table(columns, s.Worlds, "No World yet. Use \"Sync to Metaverse...\" on a folder or other source to add one.")));
                   stack.Children.Add(MovementsPanel("Data Movements", s.Runs.Take(Recent)));
                   return stack;
               });
    }

    public static SyncPage World(OpenSilo silo, string key, string title)
    {
        return ForWorld(silo, key, title, string.Empty, (s, world, page) =>
                        {
                            IReadOnlyList<SyncColumn> columns =
                            [
                                new("World type", 180, r => ((WorldType)r).Name),
                                new("Metaverse type", 160, r => world.MvTypeOf(((WorldType)r).Name) ?? "(not mapped)"),
                                new("Objects", 80, r => SyncUi.Count(world.ObjectsOf(((WorldType)r).Name).Count(o => !o.State.HasFlag(CsObjState.Gone)))),
                                new("Connectors", 80, r => SyncUi.Count(world.ObjectsOf(((WorldType)r).Name).Count(o => s.ConnectorOf(world, o) is not null))),
                                new("Pending", 70, r => SyncUi.Count(world.ObjectsOf(((WorldType)r).Name).Count(o => o.State.HasFlag(CsObjState.PendingInboundSync)))),
                                new("Faulted", 70, r => SyncUi.Count(world.ObjectsOf(((WorldType)r).Name).Count(o => o.Fault != CsFault.None)))
                            ];
                            var stack = new StackPanel();
                            stack.Children.Add(SyncUi.Panel("Types", SyncUi.Table(columns, world.Types, "The World describes no types.")));
                            stack.Children.Add(JobsView(silo, page, s.Jobs((w, _) => w == world).ToList(), () => SyncJobs.NewJob(silo, world), "No sync jobs."));
                            stack.Children.Add(MovementsPanel("Data Movements", RunsOf(s, world).Take(Recent)));
                            return stack;
                        });
    }

    /// <summary>A World type: what it holds, and buttons to sync it into the Metaverse again.</summary>
    public static SyncPage WorldType(OpenSilo silo, string key, string type)
    {
        return ForWorld(silo, key, type, string.Empty, (s, world) =>
                        {
                            var stack = new StackPanel();
                            var objects = world.ObjectsOf(type).ToList();
                            IReadOnlyList<SyncColumn> columns = [new(string.Empty, 200, r => ((string[])r)[0]), new(string.Empty, 200, r => ((string[])r)[1])];
                            object[] facts =
                            [
                                new[] { "Metaverse type", world.MvTypeOf(type) ?? "(not mapped)" },
                                new[] { "Objects", SyncUi.Count(objects.Count(o => !o.State.HasFlag(CsObjState.Gone))) },
                                new[] { "Connectors", SyncUi.Count(objects.Count(o => s.ConnectorOf(world, o) is not null)) },
                                new[] { "Pending inbound sync", SyncUi.Count(objects.Count(o => o.State.HasFlag(CsObjState.PendingInboundSync))) },
                                new[] { "Faulted", SyncUi.Count(objects.Count(o => o.Fault != CsFault.None)) },
                                new[] { "Gone from the source", SyncUi.Count(objects.Count(o => o.State.HasFlag(CsObjState.Gone))) }
                            ];
                            stack.Children.Add(SyncUi.Panel(type, SyncUi.Table(columns, facts, string.Empty)));
                            stack.Children.Add(MovementsPanel("Data Movements", RunsOf(s, world, type).Take(20)));
                            return stack;
                        }, (s, world, page) =>
                           {
                               var worldType = world.Types.FirstOrDefault(t => string.Equals(t.Name, type, StringComparison.OrdinalIgnoreCase));
                               bool can      = worldType is not null && silo.IsWritable;
                               page.SetTools(SyncUi.Button("Delta Sync", () => RunSync(silo, world.World, worldType!, false), can),
                                             SyncUi.Button("Full Sync",  () => RunSync(silo, world.World, worldType!, true),  can));
                           });
    }

    public static SyncPage WorldMovements(OpenSilo silo, string key, string type)
    {
        return ForWorld(silo, key, type, "Movements", (s, world) => MovementsView(s.Jobs((w, t) => w == world && JobCovers(w, t, type)), RunsOf(s, world, type)));
    }

    public static SyncPage WorldJobs(OpenSilo silo, string key, string type)
    {
        return ForWorld(silo, key, type, "Sync Jobs", (s, world, page) => JobsView(silo, page, s.Jobs((w, t) => w == world && JobCovers(w, t, type)).ToList(),
                                                                                  () => SyncJobs.NewJob(silo, world, type), "No sync jobs. Use New Sync Job… to make one."));
    }

    /// <summary>Whether a job of the World (for one type, or "(all types)") covers the World type.</summary>
    private static bool JobCovers(CsWorld world, string jobType, string type)
    {
        return Is(jobType, type) || (jobType == "(all types)" && world.MvTypeOf(type) is not null);
    }

    /// <summary>
    ///     Sync jobs with the buttons that make them, add data movements, and run or stop the one picked; under them the picked job's data
    ///     movements and its results.
    /// </summary>
    private static StackPanel JobsView(OpenSilo silo, SyncPage page, IReadOnlyList<SyncJob> jobs, Action newJob, string empty)
    {
        var  picked  = jobs.FirstOrDefault(j => j.Key == page.Selected) ?? jobs.FirstOrDefault();
        bool running = picked is not null && SyncJobRunner.IsRunning(picked.Key);
        page.Selected = picked?.Key;

        page.SetTools(SyncUi.Button("New Sync Job…", newJob, silo.IsWritable),
                      SyncUi.Button("Add Data Movement…", () => SyncJobs.AddMovement(silo, jobs, picked?.Key), silo.IsWritable && jobs.Count > 0),
                      SyncUi.Button("▶ Run Job", () => SyncJobRunner.Start(silo, picked!.World.World, picked.Job, picked.Key, picked.Title),
                                    silo.IsWritable && picked is not null && !running && picked.Job.Movements.Count > 0),
                      SyncUi.Button("■ Stop", () => SyncJobRunner.Stop(picked!.Key), running));

        var stack = new StackPanel();
        stack.Children.Add(SyncUi.Panel("Sync Jobs", SyncUi.Table(SyncUi.JobColumns, jobs, empty,
                                                                  select: r =>
                                                                          {
                                                                              if (page.Selected == ((SyncJob)r).Key) return;
                                                                              page.Selected = ((SyncJob)r).Key;
                                                                              page.Refresh();
                                                                          },
                                                                  isSelected: r => ((SyncJob)r).Key == picked?.Key)));
        if (picked is null) return stack;

        stack.Children.Add(SyncUi.Panel($"Data Movements of {picked.Title}",
                                        SyncUi.Table(SyncUi.StepColumns, SyncSnapshot.Steps([picked]), "The job has no data movements yet. Use Add Data Movement… to add one.")));
        stack.Children.Add(SyncUi.Panel($"Results of {picked.Title}",
                                        SyncUi.Table(SyncUi.MovementColumns, picked.Runs.Take(Recent), running ? "Starting…" : "The job has not run yet. Use ▶ Run Job.")));
        return stack;
    }

    /// <summary>The data movements the jobs run (in order), and the movements that ran.</summary>
    private static StackPanel MovementsView(IEnumerable<SyncJob> jobs, IEnumerable<SyncRun> runs)
    {
        var stack = new StackPanel();
        stack.Children.Add(SyncUi.Panel("Sync Job Data Movements", SyncUi.Table(SyncUi.StepColumns, SyncSnapshot.Steps(jobs), "No sync job has data movements.")));
        stack.Children.Add(MovementsPanel("Data Movements Run", runs.Take(Recent)));
        return stack;
    }

    /// <summary>The objects of a World type, whether each is linked, and what waits to flow.</summary>
    public static SyncPage Instances(OpenSilo silo, string key, string type)
    {
        return ForWorld(silo, key, type, "Instance List", (s, world) =>
                        {
                            IReadOnlyList<SyncColumn> columns =
                            [
                                new("Name", 260, r => ((CsObj)r).DisplayName + (((CsObj)r).State.HasFlag(CsObjState.Gone) ? " (gone)" : string.Empty)),
                                new("Connector", 80, r => SyncUi.YesNo(s.ConnectorOf(world, (CsObj)r) is not null)),
                                new("Pending Inbound Sync", 140, r => SyncUi.YesNo(((CsObj)r).State.HasFlag(CsObjState.PendingInboundSync))),
                                new("Pending Outbound Sync", 150, r => SyncUi.YesNo(s.PendingOutbound(world, (CsObj)r))),
                                new("Pending Export", 110, r => SyncUi.YesNo(s.PendingExport(world, (CsObj)r))),
                                new("Fault", 160, r => SyncUi.Fault(((CsObj)r).Fault)),
                                new("Key", 360, r => ((CsObj)r).Key)
                            ];
                            var rows = world.ObjectsOf(type).OrderBy(o => o.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
                            return SyncUi.Panel($"Instances ({SyncUi.Count(rows.Count)})", SyncUi.Table(columns, rows, "Nothing imported yet."));
                        });
    }

    // ---- shared panels ----------------------------------------------------------------------------

    private static Border TypesPanel(SyncSnapshot s, Action<MvType> open)
    {
        IReadOnlyList<SyncColumn> columns =
        [
            new("Type", 200, r => "⊶ " + (((MvType)r).DisplayName is { Length: > 0 } d ? d : ((MvType)r).Name)),
            new("Objects", 100, r => SyncUi.Count(s.CountOf((MvType)r)))
        ];
        return SyncUi.Panel($"Metaverse — {SyncUi.Count(s.MvObjs.Count)} objects",
                            SyncUi.Table(columns, s.MvTypes, "No types yet. Use \"Sync to Metaverse...\" on a folder or other source to bring its objects in.",
                                         open: r => open((MvType)r)));
    }

    /// <summary>"Users (319)": a row per World type flowing into the type, with the totals of the Metaverse and the World space.</summary>
    private static Border PeersPanel(SyncSnapshot s, MvType type)
    {
        var peers = s.PeersOf(type);
        IReadOnlyList<SyncColumn> columns =
        [
            new("World", 220, r => ((SyncPeer)r).World.Name),
            new("World type", 140, r => ((SyncPeer)r).WorldType),
            new("Total", 90, r => SyncUi.Count(((SyncPeer)r).Total)),
            new("Conn'd", 90, r => SyncUi.Count(((SyncPeer)r).Connected)),
            new("Pending", 90, r => ((SyncPeer)r).Pending > 0 ? SyncUi.Count(((SyncPeer)r).Pending) : string.Empty)
        ];
        int total = s.CountOf(type);
        string[][] footer =
        [
            ["Total Metaverse", string.Empty, string.Empty, SyncUi.Count(total)],
            ["Total World Space", string.Empty, SyncUi.Count(peers.Sum(p => p.Total))]
        ];
        return SyncUi.Panel($"{Title(type)} ({SyncUi.Count(total)})", SyncUi.Table(columns, peers, "No World flows into this type.", footer));
    }

    private static Border MovementsPanel(string title, IEnumerable<SyncRun> runs)
    {
        return SyncUi.Panel(title, SyncUi.Table(SyncUi.MovementColumns, runs, "Nothing has moved yet."));
    }

    private static IReadOnlyList<SyncColumn> PeerObjectColumns(SyncSnapshot s, bool faults)
    {
        var columns = new List<SyncColumn>
                      {
                          new("Name", 240, r => (((CsWorld, CsObj))r).Item2.DisplayName),
                          new("World", 180, r => (((CsWorld, CsObj))r).Item1.Name),
                          new("World type", 120, r => (((CsWorld, CsObj))r).Item2.WorldType)
                      };
        if (faults)
        {
            columns.Add(new SyncColumn("Fault", 160, r => FaultOf(s, ((CsWorld, CsObj))r).Fault));
            columns.Add(new SyncColumn("Error", 420, r => FaultOf(s, ((CsWorld, CsObj))r).Error));
            columns.Add(new SyncColumn("Since", 120, r => SyncUi.When((((CsWorld, CsObj))r).Item2.FaultedAt)));
        }
        else
        {
            columns.Add(new SyncColumn("Imported", 120, r => SyncUi.When((((CsWorld, CsObj))r).Item2.Imported)));
            columns.Add(new SyncColumn("Key", 360, r => (((CsWorld, CsObj))r).Item2.Key));
        }

        return columns;
    }

    private static (string Fault, string Error) FaultOf(SyncSnapshot s, (CsWorld World, CsObj Obj) p)
    {
        if (p.Obj.Fault != CsFault.None) return (SyncUi.Fault(p.Obj.Fault), p.Obj.LastError);
        return s.ExportFailure(p.World, p.Obj) is { } failure ? (SyncUi.Fault(CsFault.ExportFailed), $"{failure.Failures}×: {failure.LastFailure}") : (string.Empty, string.Empty);
    }

    // ---- helpers ----------------------------------------------------------------------------------

    private static SyncPage ForType(OpenSilo silo, string name, string part, Func<SyncSnapshot, MvType, UIElement> build,
                                    Action<SyncSnapshot, MvType, SyncPage>? tools = null)
    {
        return ForType(silo, name, part, (s, type, _) => build(s, type), tools);
    }

    private static SyncPage ForType(OpenSilo silo, string name, string part, Func<SyncSnapshot, MvType, SyncPage, UIElement> build,
                                    Action<SyncSnapshot, MvType, SyncPage>? tools = null)
    {
        return new SyncPage(silo, part.Length > 0 ? $"{name} — {part}" : name, "Metaverse type", (s, page) =>
                            {
                                if (s.MvTypes.FirstOrDefault(t => SyncSnapshot.IsType(name, t)) is not { } type)
                                    return SyncUi.Muted($"The Metaverse has no type \"{name}\" any more.");

                                tools?.Invoke(s, type, page);
                                return build(s, type, page);
                            });
    }

    private static SyncPage ForWorld(OpenSilo silo, string key, string title, string part, Func<SyncSnapshot, CsWorld, UIElement> build,
                                     Action<SyncSnapshot, CsWorld, SyncPage>? tools = null)
    {
        return ForWorld(silo, key, title, part, (s, world, _) => build(s, world), tools);
    }

    private static SyncPage ForWorld(OpenSilo silo, string key, string title, string part, Func<SyncSnapshot, CsWorld, SyncPage, UIElement> build,
                                     Action<SyncSnapshot, CsWorld, SyncPage>? tools = null)
    {
        return new SyncPage(silo, part.Length > 0 ? $"{title} — {part}" : title, "w-" + key, (s, page) =>
                            {
                                if (s.Worlds.FirstOrDefault(w => Is(w.Key, key)) is not { } world) return SyncUi.Muted($"The Silo has no World \"{key}\" any more.");

                                tools?.Invoke(s, world, page);
                                return build(s, world, page);
                            });
    }

    private static IEnumerable<SyncJob> JobsOf(SyncSnapshot s, MvType type)
    {
        return s.Jobs((w, t) => SyncSnapshot.IsType(w.MvTypeOf(t), type));
    }

    private static IEnumerable<SyncRun> RunsOf(SyncSnapshot s, MvType type)
    {
        return s.Runs.Where(r => Is(r.MvType, type.Name) || (r.MvType.Length == 0 && s.WorldOf(r) is { } w && SyncSnapshot.IsType(w.MvTypeOf(r.WorldType), type)));
    }

    private static IEnumerable<SyncRun> RunsOf(SyncSnapshot s, CsWorld world, string? type = null)
    {
        return s.Runs.Where(r => Is(r.World, world.Key) && (type is null || Is(r.WorldType, type)));
    }

    private static string NameOf(MvObj obj)
    {
        foreach (var field in (string[])["Name", "DisplayName", "displayName", "cn", "Path"])
            if (obj.FieldValues.TryGetValue(field, out var v) && v?.ToString() is { Length: > 0 } text)
                return text;

        return obj.Key;
    }

    private static string Title(MvType type)
    {
        string name = type.DisplayName is { Length: > 0 } d ? d : type.Name;
        return name.Length > 0 ? char.ToUpperInvariant(name[0]) + name[1..] : name;
    }

    private static bool Is(string? a, string? b)
    {
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Syncs a World type into the Metaverse again, as a task of the Tasks pane (no source needed: it flows what was imported).</summary>
    private static async void RunSync(OpenSilo silo, World world, WorldType type, bool full)
    {
        if (silo.Data is not (IDatabaseProvider db and IEntityStore store)) return;

        try
        {
            var result = await TaskCenter.Run($"{(full ? "Full" : "Delta")} sync of {world.DisplayName} / {type.Name}", "Sync",
                                              t => Task.Run(() => new InboundSync(db, store).Sync(world, type, full, t.Token)), canCancel: true);
            App.Status($"{(full ? "Full" : "Delta")} sync of {type.Name}: {result}");
        }
        catch (OperationCanceledException)
        {
            App.Status("Sync cancelled");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Sync of {World}/{Type} failed", world.Key, type.Name);
            App.Status("Sync failed: " + ex.Message);
        }
    }
}
