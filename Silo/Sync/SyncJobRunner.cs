using Serilog;
using Silo.DbModel.Meta;
using Silo.DbModel.Worlds;
using Silo.Model;
using Silo.Providers.Data.Validation;
using Silo.Roles;
using Silo.Tasks;

namespace Silo.Sync;

/// <summary>
///     Runs a sync job: its data movements in order, for its World type (or every mapped type of its World), as a task of the Tasks pane that can be
///     stopped. Each movement is recorded as a <see cref="SyncRun" /> carrying the job's key, so the job's results can be listed. A movement that
///     fails stops the job (the ones after it depend on it).
/// </summary>
public static class SyncJobRunner
{
    private static readonly Dictionary<string, TrackedTask> Running = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised (on the UI thread) when a job starts or ends.</summary>
    public static event Action? Changed;

    public static bool IsRunning(string job)
    {
        lock (Running) return Running.ContainsKey(job);
    }

    /// <summary>Asks the running job to stop: it does, between objects.</summary>
    public static void Stop(string job)
    {
        TrackedTask? task;
        lock (Running) Running.TryGetValue(job, out task);
        task?.Cancel();
    }

    public static async void Start(OpenSilo silo, World world, WorldSync job, string key, string title)
    {
        if (silo.Data is not (IDatabaseProvider db and IEntityStore store)) return;
        if (job.Movements.Count == 0)
        {
            App.Status($"The job {title} has no data movements: add one first");
            return;
        }

        lock (Running)
            if (Running.ContainsKey(key))
                return;

        try
        {
            string summary = await TaskCenter.Run($"Sync job {title}", "Sync", t =>
                                                                            {
                                                                                lock (Running) Running[key] = t;
                                                                                Changed?.Invoke();
                                                                                return Task.Run(() => Run(db, store, world, job, key, t));
                                                                            }, canCancel: true);
            App.Status($"Sync job {title}: {summary}");
        }
        catch (OperationCanceledException)
        {
            App.Status($"Sync job {title} stopped");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Sync job {Job} failed", title);
            App.Status($"Sync job {title} failed: {ex.Message}");
        }
        finally
        {
            lock (Running) Running.Remove(key);
            Changed?.Invoke();
        }
    }

    private static string Run(IDatabaseProvider db, IEntityStore store, World world, WorldSync job, string key, TrackedTask t)
    {
        var mapped = store.ListItems<WorldMapping>(world.Key).Select(m => m.WorldType?.Id).ToHashSet();
        var types = store.ListItems<WorldType>(world.Key)
                         .Where(wt => job.WorldType is { } one ? wt.Id == one.Id : mapped.Contains(wt.Id))
                         .ToList();
        if (types.Count == 0) throw new InvalidOperationException(job.WorldType is null ? "The World has no mapped types" : "The job's World type is not there any more");

        var run   = new JobRun(new InboundSync(db, store) { Job = key }, world, t.Token);
        int steps = job.Movements.Count * types.Count, step = 0, moved = 0;

        // each movement is an action (see JobActions), run for each type in turn
        foreach (var action in job.Movements.Select(JobActions.For))
        foreach (var type in types)
        {
            t.Token.ThrowIfCancellationRequested();
            t.Report($"{action.DisplayName} of {type.Name} ({++step} of {steps})", moved);

            moved += action.Run(run, type);
            t.SetResult(moved);
        }

        return $"{steps} movement(s), {moved} object(s) changed";
    }

    public static string Label(DataMovementKind kind) => JobActions.For(kind).DisplayName ?? kind.ToString();
}
