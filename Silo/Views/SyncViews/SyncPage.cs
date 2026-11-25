using Silo.Model;
using System.Windows.Controls;
using Serilog;
using Silo.Providers.Data;
using Silo.Sync;

namespace Silo.Views.SyncViews;

/// <summary>
///     A Metaverse or Connector Space page of one open Silo: reads a <see cref="SyncSnapshot" /> off the UI thread and builds its content from
///     it, again whenever the Silo changes while the page is on screen (a sync running, say), keeping the scroll position.
/// </summary>
public sealed class SyncPage : UserControl
{
    private readonly OpenSilo                                   _silo;
    private readonly Func<SyncSnapshot, SyncPage, UIElement>   _build;
    private readonly ScrollViewer                               _scroll;
    private readonly StackPanel                                 _tools;
    private          ChangeThrottle?                            _throttle;
    private          bool                                       _loading, _again;

    public SyncPage(OpenSilo silo, string title, string subtitle, Func<SyncSnapshot, SyncPage, UIElement> build)
    {
        _silo  = silo;
        _build = build;

        var root = new DockPanel { Margin = new Thickness(24, 20, 8, 8) };

        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        head.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold });
        if (subtitle.Length > 0)
        {
            var sub = SyncUi.Muted(subtitle);
            sub.Margin = new Thickness(0, 2, 0, 0);
            head.Children.Add(sub);
        }
        _tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        head.Children.Add(_tools);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        _scroll.Content = SyncUi.Muted("Reading the Silo…");
        root.Children.Add(_scroll);
        Content = root;

        Loaded += (_, _) =>
                  {
                      _throttle ??= new ChangeThrottle(_silo.Data, TimeSpan.FromMilliseconds(750), Refresh);
                      SyncJobRunner.Changed -= OnJobsChanged;
                      SyncJobRunner.Changed += OnJobsChanged;
                      Refresh();
                  };
        Unloaded += (_, _) =>
                    {
                        _throttle?.Dispose();
                        _throttle = null;
                        SyncJobRunner.Changed -= OnJobsChanged;
                    };
    }

    private void OnJobsChanged()
    {
        Dispatcher.BeginInvoke(new Action(Refresh));
    }

    public OpenSilo Silo => _silo;

    /// <summary>The key of the row picked on the page (a sync job), kept as the page is rebuilt.</summary>
    public string? Selected { get; set; }

    /// <summary>Puts buttons above the content (each build replaces them).</summary>
    public void SetTools(params Button[] buttons)
    {
        _tools.Children.Clear();
        foreach (var b in buttons) _tools.Children.Add(b);
        _tools.Visibility = buttons.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Reads the Silo again and rebuilds the page.</summary>
    public async void Refresh()
    {
        if (_loading)
        {
            _again = true;
            return;
        }

        if (_silo.Data is not IEntityStore store)
        {
            _scroll.Content = SyncUi.Muted("This Silo cannot list what it holds.");
            return;
        }

        _loading = true;
        try
        {
            do
            {
                _again = false;
                var snapshot = await Task.Run(() => SyncSnapshot.Load(store));
                double v = _scroll.VerticalOffset, h = _scroll.HorizontalOffset;
                _scroll.Content = _build(snapshot, this);
                _scroll.UpdateLayout();
                _scroll.ScrollToVerticalOffset(v);
                _scroll.ScrollToHorizontalOffset(h);
            } while (_again);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not read the Metaverse");
            _scroll.Content = SyncUi.Muted("Could not read the Silo: " + ex.Message);
        }
        finally
        {
            _loading = false;
        }
    }
}
