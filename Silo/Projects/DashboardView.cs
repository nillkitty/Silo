using System.Globalization;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Silo.Model;
using Silo.Notebooks;
using Silo.Providers.Data;
using Silo.Storage;
using Silo.TextEditing;
using Silo.Ui.Documents;

namespace Silo.Projects;

/// <summary>
///     A Silo's home page (<see cref="CommonPanel.Dashboard" />): its project mode, to choose another, and its notebooks and
///     playgrounds, to open one or start one. It follows what is stored as it changes.
/// </summary>
public sealed class DashboardView : ScrollViewer
{
    private readonly OpenSilo        _silo;
    private readonly StackPanel      _body = new() { Margin = new Thickness(24, 18, 24, 24), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly DispatcherTimer _refresh;

    private DashboardView(OpenSilo silo)
    {
        _silo                         = silo;
        Content                       = _body;
        VerticalScrollBarVisibility   = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        this.SetResourceReference(BackgroundProperty, "Theme.Background");
        this.SetResourceReference(ForegroundProperty, "Theme.Text");

        _refresh = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Rebuild(), Dispatcher);
        _refresh.Stop();
        Loaded   += (_, _) => Watch(true);
        Unloaded += (_, _) => Watch(false);
        Rebuild();
    }

    // ---- opening -----------------------------------------------------------------------------------------------------

    private static DocumentTabs? Tabs => (Application.Current?.MainWindow as MainWindow)?.Documents;

    private static string KeyOf(OpenSilo silo) => "dashboard:" + TextEditors.SiloKey(silo);

    /// <summary>Opens the active Silo's dashboard (or brings it forward).</summary>
    public static void Open()
    {
        if (App.Instance?.ActiveSilo is not { } silo)
        {
            App.Status("Open a Silo to see its dashboard");
            return;
        }

        Tabs?.Open(KeyOf(silo), silo.Name + " Dashboard", () => new DashboardView(silo), null, true);
    }

    /// <summary>Closes the active Silo's dashboard, if it is open.</summary>
    public static void Close()
    {
        if (App.Instance?.ActiveSilo is { } silo) CloseFor(silo);
    }

    public static void CloseFor(OpenSilo silo)
    {
        if (Tabs is { } tabs && tabs.Has(KeyOf(silo))) tabs.Close(KeyOf(silo));
    }

    private void Watch(bool on)
    {
        if (on)
        {
            Stored.Changed        += OnStored;
            ProjectModes.Changed += Queue;
            Queue();
        }
        else
        {
            Stored.Changed        -= OnStored;
            ProjectModes.Changed -= Queue;
        }
    }

    private void OnStored(object? sender, StoredChangedEventArgs e)
    {
        if (e.Key.StartsWith(SiloDocumentKind.Notebooks.Prefix, StringComparison.OrdinalIgnoreCase) ||
            e.Key.StartsWith(SiloDocumentKind.Playgrounds.Prefix, StringComparison.OrdinalIgnoreCase))
            Dispatcher.BeginInvoke(Queue);
    }

    private void Queue()
    {
        _refresh.Stop();
        _refresh.Start();
    }

    // ---- the page ----------------------------------------------------------------------------------------------------

    private void Rebuild()
    {
        _refresh.Stop();
        _body.Children.Clear();

        var mode = ReferenceEquals(App.Instance?.ActiveSilo, _silo) ? ProjectModes.Active : SiloProjectMode.Default;
        _body.Children.Add(Text(_silo.Name ?? "This Silo", 24, FontWeights.SemiBold));
        _body.Children.Add(Muted($"{mode.Name} mode · {mode.Description}"));

        _body.Children.Add(Heading("Project mode"));
        var modes = new WrapPanel();
        foreach (var m in SiloProjectMode.All) modes.Children.Add(ModeCard(m, m.Key == mode.Key));
        _body.Children.Add(modes);

        var notebooks = SiloDocuments.List(_silo, SiloDocumentKind.Notebooks);
        _body.Children.Add(Heading($"Notebooks ({notebooks.Count})"));
        _body.Children.Add(Buttons(("New Notebook", "A notebook of text and code cells, kept in this Silo", () => NotebookDocuments.New()),
                                   ("Open .ipynb File...", "Open a Jupyter notebook from disk", NotebookDocuments.OpenFileDialog)));
        if (notebooks.Count == 0) _body.Children.Add(Muted("None yet. A notebook runs C#, F#, PowerShell and SQL cells, each building on the one before."));
        foreach (var entry in notebooks.Take(25))
            _body.Children.Add(Entry(entry, () => NotebookDocuments.OpenStored(_silo, entry.Name)));

        var playgrounds = SiloDocuments.List(_silo, SiloDocumentKind.Playgrounds);
        _body.Children.Add(Heading($"Playgrounds ({playgrounds.Count})"));
        _body.Children.Add(Buttons(NotebookLanguages.Runnable.Select(l => ($"New {l.DisplayName}", $"A {l.DisplayName} playground: it runs as you type",
                                                                          (Action)(() => PlaygroundDocuments.New(l.Id)))).ToArray()));
        if (playgrounds.Count == 0) _body.Children.Add(Muted("None yet. A playground runs its whole text afresh a moment after you stop typing."));
        foreach (var entry in playgrounds.Take(25))
            _body.Children.Add(Entry(entry, () => PlaygroundDocuments.OpenStored(_silo, entry.Name)));
    }

    private FrameworkElement ModeCard(SiloProjectMode mode, bool active)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text((active ? "● " : "") + mode.Name, 14, FontWeights.SemiBold));
        var description = Muted(mode.Description);
        description.Margin = new Thickness(0, 2, 0, 0);
        panel.Children.Add(description);

        var card = new Border
                   {
                       Child           = panel,
                       Width           = 205,
                       MinHeight       = 92,
                       Padding         = new Thickness(10, 8, 10, 8),
                       Margin          = new Thickness(0, 0, 10, 10),
                       BorderThickness = new Thickness(active ? 2 : 1),
                       CornerRadius    = new CornerRadius(4),
                       Cursor          = Cursors.Hand,
                       ToolTip         = active ? "The Silo's mode now: choose it again to put its panels back" : $"Switch to the {mode.Name} mode"
                   };
        card.SetResourceReference(Border.BorderBrushProperty, active ? "Theme.Accent" : "Theme.Border");
        card.SetResourceReference(Border.BackgroundProperty, "Theme.Surface");
        card.MouseLeftButtonUp += (_, _) => ProjectModes.Choose(mode);
        return card;
    }

    private static FrameworkElement Entry(SiloDocumentEntry entry, Action open)
    {
        var link = new Button
                   {
                       Content                    = entry.Name,
                       Padding                    = new Thickness(6, 2, 6, 2),
                       Margin                     = new Thickness(0, 1, 8, 1),
                       HorizontalContentAlignment = HorizontalAlignment.Left,
                       MinWidth                   = 260,
                       ToolTip                    = $"Open the {entry.Kind.Noun}"
                   };
        link.Click += (_, _) => open();

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(link);
        var when = Muted(Ago(entry.Modified));
        when.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(when);
        return row;
    }

    private static string Ago(DateTime modified)
    {
        var age = DateTime.UtcNow - (modified.Kind == DateTimeKind.Local ? modified.ToUniversalTime() : modified);
        if (age < TimeSpan.FromMinutes(1)) return "saved just now";
        if (age < TimeSpan.FromHours(1)) return $"saved {(int)age.TotalMinutes} min ago";
        if (age < TimeSpan.FromDays(1)) return $"saved {(int)age.TotalHours} h ago";
        return "saved " + modified.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
    }

    private static FrameworkElement Buttons(params (string Text, string Tip, Action Click)[] buttons)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var (text, tip, click) in buttons) row.Children.Add(NotebookView.Button(text, tip, click));
        return row;
    }

    private static TextBlock Heading(string text)
    {
        var heading = Text(text, 16, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 18, 0, 6);
        return heading;
    }

    private static TextBlock Text(string text, double size, FontWeight weight) => new() { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Muted(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");
        return block;
    }
}
