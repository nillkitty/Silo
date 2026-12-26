using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Silo.Storage;
using Silo.Ui.Windows;
using Silo.Unicode;

namespace Silo.Tools.UnicodeExplorer;

/// <summary>
///     The Unicode Lab's browser: search, filter and scroll through every character. The rest of the Lab is views this makes for the Lab window's
///     panes: the details of a character (name, category, block, script, tags, every encoding and Alt code), the collection, and the generators. What
///     the person saves in the Silo (constants, hotkeys) is listed in the Lab's Library.
/// </summary>
/// <remarks>
///     Built in code, like the rest of the app's UI. The class is split by area: this file is the frame and the always-on-top handling,
///     <c>.Search</c> the search, filters and selection (the list itself is the virtualizing <c>ResultsView</c>), <c>.Inspector</c> the character details,
///     <c>.Tray</c> the collection and files, <c>.Silo</c> the constants and hotkeys, <c>.Colors</c> the color marks and view choices, <c>.Craft</c> the Crafting pane, <c>.Generate</c> the
///     text styles, <c>.Menus</c> the menus the Lab window shows.
/// </remarks>
public sealed partial class UnicodeExplorerView : UserControl
{
    private const string AlwaysOnTopKey = "unicodeexplorer:alwaysontop";

    private UIElement _browser = null!;

    private bool _topmostWanted;

    public UnicodeExplorerView()
    {
        Content = BuildLayout();

        PreviewKeyDown += OnViewKeyDown;
        Loaded   += OnLoaded;
        Unloaded += (_, _) => UnhookSiloWhenHidden();

        PresentationSource.AddSourceChangedHandler(this, (_, _) => ApplyAlwaysOnTop());
        IsVisibleChanged += (_, _) => ApplyAlwaysOnTop();
    }

    /// <summary>The details of the character shown: a pane of the Lab.</summary>
    internal UIElement DetailsView { get; private set; } = null!;

    /// <summary>The collection: a pane of the Lab.</summary>
    internal UIElement CollectionView { get; private set; } = null!;

    /// <summary>The generators (styled text): a pane of the Lab.</summary>
    internal UIElement GenerateView { get; private set; } = null!;

    /// <summary>A short message for the window's status line.</summary>
    internal event Action<string>? Said;

    /// <summary>Asks the window to show one of its panes (<see cref="CollectionPaneKey" />, <see cref="LibraryPaneKey" />...); set by the Lab.</summary>
    internal Action<string>? ShowPane { get; set; }

    // ---- frame ---------------------------------------------------------------------------------------------------

    /// <summary>The browser (the search bar over the results) is the view itself; the details, collection and generators are views of their own.</summary>
    private UIElement BuildLayout()
    {
        var root = new Grid { Margin = new Thickness(6) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // search
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 }); // results

        var top = BuildSearchBar();
        Grid.SetRow(top, 0);
        root.Children.Add(top);

        _browser = BuildBrowser();
        Grid.SetRow(_browser, 1);
        root.Children.Add(_browser);

        DetailsView    = Padded(BuildInspector());
        CollectionView = Padded(BuildTray());
        GenerateView   = Padded(BuildGenerate());
        CraftView      = Padded(BuildCraft());
        return root;

        static UIElement Padded(UIElement content) => new Border { Padding = new Thickness(6), Child = content };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        HookSilo(); // every time it is shown: it lets go again when it is not (see Unloaded)
        if (_loadedOnce)
        {
            ApplyAlwaysOnTop();
            return;
        }

        _loadedOnce = true;
        LoadAlwaysOnTopChoice();
        ApplyAlwaysOnTop();

        _ = StartAsync();
    }

    private bool _loadedOnce;

    /// <summary>Lets go of the Silo once the browser is not showing. Checked after the layout settles (docking it again unloads and loads it).</summary>
    private void UnhookSiloWhenHidden()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                                                          {
                                                              if (!IsLoaded) UnhookSilo();
                                                          });
    }

    /// <summary>Shows a message in the window's status line.</summary>
    private void Say(string message) => Said?.Invoke(message);

    private void Copy(string text, string what)
    {
        Say(UiKit.TryCopy(text) ? $"Copied {what}: {Shorten(text)}" : "The clipboard is busy; nothing was copied.");
    }

    private static string Shorten(string text, int max = 60)
    {
        string one = text.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
        return one.Length <= max ? one : one[..(max - 1)] + "\u2026";
    }

    // ---- the window and always on top -----------------------------------------------------------------------------

    /// <summary>The window the browser is in (the Lab window, or the one it floats in); null while it is not in one.</summary>
    private Window? OwnWindow
    {
        get
        {
            var w = Window.GetWindow(this);
            return w is not null && !ReferenceEquals(w, Application.Current?.MainWindow) ? w : null;
        }
    }

    /// <summary>View &gt; Reset Position &amp; State: the window at its starting size, in the middle of the main window, normal and not on top.</summary>
    private void ResetPositionAndState()
    {
        const double width = 1320, height = 820;
        var main = Application.Current?.MainWindow;
        double left = main is null ? 100 : main.Left + Math.Max(0, (main.ActualWidth - width) / 2);
        double top  = main is null ? 100 : main.Top + Math.Max(0, (main.ActualHeight - height) / 2);

        if (OwnWindow is { } w)
        {
            w.WindowState = WindowState.Normal;
            w.Width       = width;
            w.Height      = height;
            w.Left        = left;
            w.Top         = top;
        }

        SetAlwaysOnTop(false);
        Say("The window is back at its starting size and place.");
    }

    private void LoadAlwaysOnTopChoice()
    {
        try
        {
            _topmostWanted = Stored.At<bool>(AlwaysOnTopKey).Get();
        }
        catch (Exception)
        {
            // no Silo open or the value is unreadable: off
        }
    }

    /// <summary>The person's choice to keep the window above other windows; the choice is kept.</summary>
    private void SetAlwaysOnTop(bool on)
    {
        _topmostWanted = on;
        ApplyAlwaysOnTop();

        try
        {
            var stored = Stored.At<bool>(AlwaysOnTopKey);
            if (stored.IsAvailable) stored.Set(on);
        }
        catch (Exception)
        {
            // the choice still holds for this session
        }
    }

    /// <summary>Makes the window stay above others (or not).</summary>
    private void ApplyAlwaysOnTop()
    {
        var window = OwnWindow;
        if (window is not null && window.Topmost != _topmostWanted) window.Topmost = _topmostWanted;
    }
}
