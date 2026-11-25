using System.Globalization;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Silo.DbModel.Meta;
using Silo.DbModel.Worlds;
using Silo.Providers.Data;
using Silo.Sync;

namespace Silo.Views.SyncViews;

/// <summary>A column of a <see cref="SyncUi.Table" />: its header, width, and the text of a row.</summary>
public sealed record SyncColumn(string Header, double Width, Func<object, string> Text);

/// <summary>The pieces the Metaverse and Connector Space pages are built of: titled panels, tables, and how times and runs are written.</summary>
public static class SyncUi
{
    /// <summary>A panel with a title bar, as in the navigation design.</summary>
    public static Border Panel(string title, UIElement content, double? maxHeight = null)
    {
        var head = new TextBlock { Text = title, FontSize = 15, FontStyle = FontStyles.Italic, FontWeight = FontWeights.SemiBold, Padding = new Thickness(10, 6, 10, 6) };
        head.SetResourceReference(TextBlock.ForegroundProperty, "Theme.AccentForeground");
        var bar = new Border { Child = head, CornerRadius = new CornerRadius(5, 5, 0, 0) };
        bar.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");

        var body = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        body.Children.Add(bar);
        body.Children.Add(content);

        var panel = new Border { Child = body, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 16, 16) };
        panel.SetResourceReference(Border.BorderBrushProperty, "Theme.BorderStrong");
        panel.SetResourceReference(Border.BackgroundProperty,  "Theme.BackgroundAlt");
        if (maxHeight is { } max) panel.MaxHeight = max;
        return panel;
    }

    /// <summary>A table of <paramref name="rows" />; <paramref name="footer" /> rows are shown under it, apart. Shows <paramref name="empty" /> when there are no rows.</summary>
    /// <param name="select">Called when a row is clicked; <paramref name="isSelected" /> says which row starts selected.</param>
    public static UIElement Table(IReadOnlyList<SyncColumn> columns, IEnumerable<object> rows, string empty, IEnumerable<string[]>? footer = null,
                                  Action<object>? open = null, Action<object>? select = null, Func<object, bool>? isSelected = null)
    {
        var items = rows.ToList();
        if (items.Count == 0 && footer is null) return Muted(empty);

        var grid = new GridView();
        for (int i = 0; i < columns.Count; i++)
            grid.Columns.Add(new GridViewColumn { Header = columns[i].Header, Width = columns[i].Width, DisplayMemberBinding = new Binding($"[{i}]") });

        var list = new ListView
                   {
                       View = grid, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Margin = new Thickness(4, 2, 4, 4),
                       ItemsSource = items.Select(r => new SyncRow(r, columns.Select(c => c.Text(r)).ToArray())).ToList()
                   };
        VirtualizingPanel.SetIsVirtualizing(list, true);
        if (open is not null)
            list.MouseDoubleClick += (_, _) =>
                                     {
                                         if (list.SelectedItem is SyncRow row) open(row.Source);
                                     };
        if (isSelected is not null) list.SelectedItem = ((List<SyncRow>)list.ItemsSource).FirstOrDefault(r => isSelected(r.Source));
        if (select is not null)
            list.SelectionChanged += (_, _) =>
                                     {
                                         if (list.SelectedItem is SyncRow row) select(row.Source);
                                     };

        if (footer is null) return list;

        var stack = new DockPanel();
        var foot  = new StackPanel();
        DockPanel.SetDock(foot, Dock.Bottom);
        foreach (var cells in footer)
        {
            var line = new Grid { Margin = new Thickness(10, 0, 10, 0) };
            for (int i = 0; i < columns.Count; i++)
            {
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(columns[i].Width) });
                var cell = new TextBlock { Text = i < cells.Length ? cells[i] : string.Empty, FontFamily = new FontFamily("Consolas"), Padding = new Thickness(2, 6, 2, 6) };
                Grid.SetColumn(cell, i);
                line.Children.Add(cell);
            }

            var rule = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = line };
            rule.SetResourceReference(Border.BorderBrushProperty, "Theme.BorderStrong");
            foot.Children.Add(rule);
        }

        stack.Children.Add(foot);
        stack.Children.Add(items.Count > 0 ? list : Muted(empty));
        return stack;
    }

    public static TextBlock Muted(string text)
    {
        var block = new TextBlock { Text = text, Margin = new Thickness(12, 10, 12, 12), TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");
        return block;
    }

    public static Button Button(string text, Action click, bool enabled = true)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 3, 10, 3), IsEnabled = enabled };
        button.Click += (_, _) => click();
        return button;
    }

    // ---- what is written -------------------------------------------------------------------------

    public static string Count(int n)
    {
        return n.ToString("N0", CultureInfo.CurrentCulture);
    }

    public static string YesNo(bool value)
    {
        return value ? "Y" : "N";
    }

    public static string When(DateTime? utc)
    {
        if (utc is not { } t) return string.Empty;

        var ago = DateTime.UtcNow - t;
        if (ago < TimeSpan.FromMinutes(1)) return "just now";
        if (ago < TimeSpan.FromHours(1)) return $"{(int)ago.TotalMinutes}m ago";
        if (ago < TimeSpan.FromDays(1)) return $"{(int)ago.TotalHours}h {ago.Minutes}m ago";
        return t.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    }

    public static string Span(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes}m {span.Seconds}s";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours}h {span.Minutes}m";
        return $"{(int)span.TotalDays}d {span.Hours}h";
    }

    /// <summary>"I: Full Import", "S: Delta Sync"...</summary>
    public static string Movement(SyncRun run)
    {
        string mode = run.Full ? "Full" : "Delta";
        return run.Kind switch
               {
                   MovementKind.Import => $"▶ I: {mode} Import",
                   MovementKind.Sync   => $"⁕ S: {mode} Sync",
                   _                   => $"◀ E: {mode} Export"
               };
    }

    public static string From(SyncRun run)
    {
        return run.Kind switch
               {
                   MovementKind.Import => run.Source.Length > 0 ? run.Source : run.World,
                   MovementKind.Sync   => "w-" + run.World,
                   _                   => "✦ Metaverse"
               };
    }

    public static string To(SyncRun run)
    {
        return run.Kind switch
               {
                   MovementKind.Import => "w-" + run.World,
                   MovementKind.Sync   => "✦ Metaverse",
                   _                   => run.Source.Length > 0 ? run.Source : run.World
               };
    }

    /// <summary>What a run did, in a few words: "✓ no updates", "✓ 319 objects", "✗ failed: ...".</summary>
    public static string Outcome(SyncRun? run)
    {
        if (run is null) return "never run";

        return run.Status switch
               {
                   SyncRunStatus.Running   => $"… running ({Count(run.Seen)} so far)",
                   SyncRunStatus.Cancelled => "– cancelled",
                   SyncRunStatus.Failed    => "✗ failed: " + run.Message,
                   _ when run.Faulted > 0  => $"⚠ {Count(run.Changes)} objects, {Count(run.Faulted)} faulted",
                   _ when run.Changes == 0 => "✓ no updates",
                   _                       => $"✓ {Count(run.Changes)} objects"
               };
    }

    /// <summary>The counts of a run in full.</summary>
    public static string Detail(SyncRun run)
    {
        return run.Kind == MovementKind.Import
                   ? $"{Count(run.Seen)} read: {run.Added} added, {run.Updated} updated, {run.Gone} gone, {run.Faulted} faulted"
                   : $"{Count(run.Seen)} evaluated: {run.Projected} projected, {run.Joined} joined, {run.Updated} updated, {run.Unlinked} not linked, {run.Faulted} faulted";
    }

    /// <summary>When the job runs next: "manual" for one without an interval.</summary>
    public static string RunsIn(SyncJob job)
    {
        if (SyncJobRunner.IsRunning(job.Key)) return "… running now";
        if (job.Job.SyncInterval <= TimeSpan.Zero) return "manual";

        var last = job.LastRun?.Ended ?? job.LastRun?.Started;
        return last is { } l ? Span(l + job.Job.SyncInterval - DateTime.UtcNow) : "due";
    }

    public static string Fault(DbModel.Worlds.CsFault fault)
    {
        return fault switch
               {
                   DbModel.Worlds.CsFault.JoinCollision   => "Join collision",
                   DbModel.Worlds.CsFault.ExportFailed    => "Export failed",
                   DbModel.Worlds.CsFault.ImportFailed    => "Import failed",
                   DbModel.Worlds.CsFault.InvalidIdentity => "Invalid key / reference",
                   _                                      => string.Empty
               };
    }

    // ---- the columns of the tables that appear on several pages ------------------------------------

    public static IReadOnlyList<SyncColumn> MovementColumns { get; } =
    [
        new("Type", 170, r => Movement((SyncRun)r)),
        new("From", 180, r => From((SyncRun)r)),
        new("To", 160, r => To((SyncRun)r)),
        new("World type", 120, r => ((SyncRun)r).WorldType),
        new("When", 120, r => When(((SyncRun)r).Started)),
        new("Result", 200, r => Outcome((SyncRun)r)),
        new("Detail", 380, r => Detail((SyncRun)r))
    ];

    public static IReadOnlyList<SyncColumn> JobColumns { get; } =
    [
        new("Job", 240, r => ((SyncJob)r).Title),
        new("Data Movements", 280, r => ((SyncJob)r).Job.Movements.Count > 0 ? string.Join(" → ", ((SyncJob)r).Job.Movements.Select(SyncJobRunner.Label)) : "(none: add one)"),
        new("Runs In", 120, r => RunsIn((SyncJob)r)),
        new("Last Run", 220, r => Outcome(((SyncJob)r).LastRun)),
        new("When", 120, r => When(((SyncJob)r).LastRun?.Started))
    ];

    /// <summary>The data movements of sync jobs, one row each, in the order they run.</summary>
    public static IReadOnlyList<SyncColumn> StepColumns { get; } =
    [
        new("Job", 240, r => ((JobStep)r).Job.Title),
        new("#", 40, r => ((JobStep)r).Index.ToString(CultureInfo.CurrentCulture)),
        new("Movement", 170, r => StepLabel((JobStep)r)),
        new("From", 180, r => StepFrom((JobStep)r)),
        new("To", 160, r => StepTo((JobStep)r)),
        new("Last", 200, r => Outcome(LastOf((JobStep)r)))
    ];

    private static string StepLabel(JobStep step)
    {
        return step.Kind switch
               {
                   DataMovementKind.DeltaImport or DataMovementKind.FullImport => "▶ I: " + SyncJobRunner.Label(step.Kind),
                   DataMovementKind.DeltaSync or DataMovementKind.FullSync     => "⁕ S: " + SyncJobRunner.Label(step.Kind),
                   _                                                           => "◀ E: Export"
               };
    }

    private static string StepFrom(JobStep step)
    {
        return step.Kind switch
               {
                   DataMovementKind.DeltaImport or DataMovementKind.FullImport => step.Job.World.Name,
                   DataMovementKind.DeltaSync or DataMovementKind.FullSync     => "w-" + step.Job.World.Key,
                   _                                                           => "✦ Metaverse"
               };
    }

    private static string StepTo(JobStep step)
    {
        return step.Kind switch
               {
                   DataMovementKind.DeltaImport or DataMovementKind.FullImport => "w-" + step.Job.World.Key,
                   DataMovementKind.DeltaSync or DataMovementKind.FullSync     => "✦ Metaverse",
                   _                                                           => step.Job.World.Name
               };
    }

    /// <summary>The last run of the job of the step's kind.</summary>
    private static SyncRun? LastOf(JobStep step)
    {
        var kind = step.Kind switch
                   {
                       DataMovementKind.DeltaImport or DataMovementKind.FullImport => MovementKind.Import,
                       DataMovementKind.DeltaSync or DataMovementKind.FullSync     => MovementKind.Sync,
                       _                                                           => MovementKind.Export
                   };
        return step.Job.Runs.FirstOrDefault(r => r.Kind == kind);
    }
}

/// <summary>A row of a <see cref="SyncUi.Table" />: the item it stands for and the text of its cells (bound by index).</summary>
public sealed class SyncRow(object item, string[] cells)
{
    public object Source => item;
    public string this[int i] => i < cells.Length ? cells[i] : string.Empty;
}

/// <summary>
///     Calls back on the UI thread, at most every <paramref name="delay" />, after the Silo changed: a sync changes it thousands of times,
///     and one refresh for each would bury the UI.
/// </summary>
public sealed class ChangeThrottle : IDisposable
{
    private readonly IDatabaseChanges? _source;
    private readonly DispatcherTimer   _timer;
    private int                        _queued;

    public ChangeThrottle(object? source, TimeSpan delay, Action changed)
    {
        _source = source as IDatabaseChanges;
        _timer  = new DispatcherTimer(DispatcherPriority.Background) { Interval = delay };
        _timer.Tick += (_, _) =>
                       {
                           _timer.Stop();
                           Interlocked.Exchange(ref _queued, 0);
                           changed();
                       };
        if (_source is not null) _source.Changed += OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _queued, 1) == 0) _timer.Dispatcher.BeginInvoke(new Action(_timer.Start));
    }

    public void Dispose()
    {
        if (_source is not null) _source.Changed -= OnChanged;
        _timer.Stop();
    }
}
