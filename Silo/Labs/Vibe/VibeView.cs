using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Shapes = System.Windows.Shapes;

namespace Silo.Labs.Vibe;

/// <summary>
///     The accent colours of the Vibe Lab's two-tone icons, in place of the icon set's own rainbow: every icon that stands for a kind of thing
///     (a mode, a kind, a tool, a layer, a cue...) has a colour of its own, and an icon about a thing (its goals, its badges) takes the thing's.
/// </summary>
public static class VibeColors
{
    private static readonly Dictionary<string, Brush> ByKey = Make();

    private static Dictionary<string, Brush> Make()
    {
        var map = new Dictionary<string, Brush>(StringComparer.Ordinal);
        int i   = 0;
        foreach (string key in VibeCatalog.AllIconKeys().Distinct()) map[key] = Spread(i++);
        return map;
    }

    /// <summary>The n-th colour of a sequence whose colours stay apart: hues a golden angle apart, in three bands of saturation and lightness.</summary>
    public static Brush Spread(int n)
    {
        double hue   = n * 137.508 % 360;
        double sat   = n % 3 == 0 ? 0.78 : n % 3 == 1 ? 0.62 : 0.88;
        double light = n / 3 % 3 == 0 ? 0.52 : n / 3 % 3 == 1 ? 0.44 : 0.60;
        var    brush = new SolidColorBrush(FromHsl(hue, sat, light));
        brush.Freeze();
        return brush;
    }

    private static Color FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        var (r, g, b) = h switch
        {
            < 60  => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _     => (c, 0d, x)
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    /// <summary>The colour of what the icon stands for; null for an icon the Lab does not use.</summary>
    public static Brush? Of(string? iconKey) => iconKey is not null && ByKey.TryGetValue(iconKey, out var brush) ? brush : null;

    /// <summary>The colour of a thing: its kind's.</summary>
    public static Brush Of(VibeThing thing) => Of(VibeCatalog.IconOf(thing)) ?? Spread(0);
}

/// <summary>Small view helpers of the Vibe Lab: icons from the app's set, and boxes with a hint in them.</summary>
internal static class VibeUi
{
    /// <summary>
    ///     An icon of the app's set (a two-tone one where there is), its accent in <paramref name="accent" /> (the colour of the thing it is
    ///     about) or else the colour of what the icon stands for; an empty space of the same size when the key is unknown.
    /// </summary>
    public static FrameworkElement Icon(string key, double size = 16, Brush? accent = null)
    {
        if (LabUi.Icon(key, size) is not { } icon) return new Border { Width = size, Height = size };

        if ((accent ?? VibeColors.Of(key)) is { } brush) Silo.Design.IconAccents.SetBrush(icon, brush);
        return icon;
    }

    /// <summary>An icon about a thing: its accent is the thing's colour.</summary>
    public static FrameworkElement Icon(string key, VibeThing thing, double size = 16) => Icon(key, size, VibeColors.Of(thing));

    /// <summary>An icon followed by text.</summary>
    public static StackPanel IconText(string key, string text, double size = 16, bool bold = false, bool muted = false, Brush? accent = null)
    {
        var row  = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = Icon(key, size, accent);
        icon.Margin = new Thickness(0, 0, 6, 0);
        row.Children.Add(icon);
        row.Children.Add(LabUi.Label(text, muted, bold));
        return row;
    }

    /// <summary>A one-line box with a grey hint shown while it is empty.</summary>
    public static Grid HintBox(TextBox box, string hint)
    {
        var grid  = new Grid();
        var label = new TextBlock { Text = hint, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, FontStyle = FontStyles.Italic };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");
        box.TextChanged += (_, _) => label.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        grid.Children.Add(box);
        grid.Children.Add(label);
        return grid;
    }
}

/// <summary>
///     The main view of the Vibe Lab: the bar of progress (goals met), momentum, the To-do box and the find box; and the canvas of things and the
///     relations between them, where the Vibe Tool in hand (see the Toolbox pane) is used with a click. Every action earns momentum points that
///     float up from where it happened.
/// </summary>
internal sealed class VibeView : Grid
{
    private const double CardWidth = 200;

    private static readonly Brush Edge = LabUi.Frozen(0x8A, 0x8F, 0x98);
    private static readonly Brush[] Confetti =
    [
        LabUi.Frozen(0xFF, 0x5C, 0x8A), LabUi.Frozen(0xFF, 0xB8, 0x30), LabUi.Frozen(0x4A, 0xD6, 0x6D), LabUi.Frozen(0x3B, 0x9B, 0xFF), LabUi.Frozen(0xB0, 0x6A, 0xFF),
        LabUi.Frozen(0x2D, 0xD4, 0xD4)
    ];

    private readonly VibeLabSession             _session;
    private readonly Canvas                     _surface  = new() { Background = Brushes.Transparent };
    private readonly Canvas                     _edges    = new();
    private readonly Canvas                     _cards    = new();
    private readonly Canvas                     _fx       = new() { IsHitTestVisible = false };
    private readonly Dictionary<string, Border> _boxes    = new();
    private readonly ProgressBar                _goalBar  = new() { Width = 160, Height = 12, Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock                  _goals    = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 14, 0), FontWeight = FontWeights.SemiBold };
    private readonly TextBlock                  _momentum = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0) };
    private readonly TextBlock                  _combo    = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold, Foreground = LabUi.Amber };
    private readonly TextBlock                  _hint     = new() { Margin = new Thickness(8, 3, 8, 3), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock                  _empty    = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 460, FontSize = 14, TextAlignment = TextAlignment.Center, IsHitTestVisible = false };
    private readonly TextBox                    _findBox;
    private readonly ScrollViewer               _scroll;
    private readonly Random                     _random = new();
    private readonly ScaleTransform             _zoom   = new(1, 1);
    private readonly TextBlock                  _zoomText = new() { VerticalAlignment = VerticalAlignment.Center, Width = 40, TextAlignment = TextAlignment.Center, Cursor = Cursors.Hand, ToolTip = "Click for 100%" };
    private readonly Border                     _runStrip = new() { Padding = new Thickness(8, 4, 8, 4), Visibility = Visibility.Collapsed, Cursor = Cursors.Hand };
    private readonly TextBlock                  _runText  = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock                  _runLast  = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontStyle = FontStyles.Italic };
    private readonly ContentControl             _runIcon  = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
    private          Button?                    _runStop;
    private          string?                    _dragging;
    private          Point                      _dragOffset;
    private          bool                       _dragMoved;

    public VibeView(VibeLabSession session)
    {
        _session  = session;
        Focusable = true;
        this.SetResourceReference(BackgroundProperty, "Theme.BackgroundAlt");
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // the bar: goals, momentum, to-do, find
        var todoBox = LabUi.Line(string.Empty, _ => { }, 220, "A to-do for later: Enter pins it to Things ▸ To-do, where a double-click makes it a thing");
        todoBox.KeyDown += (_, e) =>
                           {
                               if (e.Key != Key.Enter || todoBox.Text.Trim().Length == 0) return;

                               _session.AddIdea(todoBox.Text);
                               todoBox.Clear();
                               e.Handled = true;
                           };
        _findBox = LabUi.Line(string.Empty, text => _session.SetFind(text), 160, "Find things by name, kind, tag, do's and don'ts (Ctrl+F)");
        _goals.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Text");
        _momentum.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");

        var bar = new DockPanel { Margin = new Thickness(6, 4, 6, 4), LastChildFill = false };
        var goals = new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand,
                        ToolTip     = "Goals met: the bullet lines of the description, the goal cues (Requirement, Use Case, ...) and each thing's Do lines. Click for the Goals pane."
                    };
        goals.Children.Add(VibeUi.Icon(VibeCatalog.IconGoals, 18).Also(i => i.Margin = new Thickness(0, 0, 6, 0)));
        goals.Children.Add(_goalBar);
        goals.Children.Add(_goals);
        goals.MouseLeftButtonUp += (_, _) => _session.ShowPane("goals");
        bar.Children.Add(goals);
        var momentum = new StackPanel
                       {
                           Orientation = Orientation.Horizontal, Background = Brushes.Transparent,
                           ToolTip     = "Momentum: points for everything you do (a combo multiplies quick actions in a row); it levels up every few hundred points. It is not progress: Goals is."
                       };
        momentum.Children.Add(VibeUi.Icon(VibeCatalog.IconMomentum, 16));
        momentum.Children.Add(_momentum);
        momentum.Children.Add(_combo);
        bar.Children.Add(momentum);

        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(LabUi.IconButton("Minus", () => ZoomBy(1 / 1.2, null), "Zoom out (Ctrl+wheel, Ctrl+-)"));
        _zoomText.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Text");
        _zoomText.MouseLeftButtonUp += (_, _) => ZoomTo(1, null);
        right.Children.Add(_zoomText);
        right.Children.Add(LabUi.IconButton("ZoomIn", () => ZoomBy(1.2, null), "Zoom in (Ctrl+wheel, Ctrl+=)"));
        right.Children.Add(LabUi.Button("Fit", ZoomToFit, "Zoom to fit every thing (Ctrl+0)").Also(b => b.Margin = new Thickness(2, 0, 12, 0)));
        right.Children.Add(VibeUi.Icon(VibeCatalog.Tool(VibeCatalog.ToolTodo).IconKey, 16).Also(i => i.Margin = new Thickness(0, 0, 4, 0)));
        right.Children.Add(VibeUi.HintBox(todoBox, "To-do…"));
        right.Children.Add(VibeUi.Icon(VibeCatalog.Tool(VibeCatalog.ToolFind).IconKey, 16).Also(i => i.Margin = new Thickness(10, 0, 4, 0)));
        right.Children.Add(VibeUi.HintBox(_findBox, "Find…"));
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        Children.Add(bar);

        // while the model runs: what it is doing, how long, how many tokens, what it costs; click for the Run pane
        var run = new DockPanel();
        _runStop = LabUi.Button("Stop", () => _session.StopRun(), "Stop the model", icon: "TbDelete");
        DockPanel.SetDock(_runStop, Dock.Right);
        run.Children.Add(_runStop);
        run.Children.Add(VibeUi.Icon(VibeActivity.IconTime, 16).Also(i => DockPanel.SetDock(i, Dock.Left)));
        _runText.Margin = new Thickness(6, 0, 0, 0);
        _runText.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(_runText, Dock.Left);
        run.Children.Add(_runText);
        DockPanel.SetDock(_runIcon, Dock.Left);
        run.Children.Add(_runIcon);
        run.Children.Add(_runLast);
        _runStrip.Child = run;
        _runStrip.SetResourceReference(Border.BackgroundProperty, "Theme.Surface");
        _runText.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Text");
        _runLast.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");
        _runStrip.MouseLeftButtonUp += (_, _) => _session.ShowPane("run");
        _runStrip.ToolTip = "What the model is doing: click for every step in the Run pane";
        SetRow(_runStrip, 1);
        Children.Add(_runStrip);

        // the canvas
        _surface.Children.Add(_edges);
        _surface.Children.Add(_cards);
        _surface.LayoutTransform = _zoom;
        _scroll = new ScrollViewer { Content = _surface, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _scroll.SetResourceReference(Control.BackgroundProperty, "Theme.BackgroundAlt");
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment   = VerticalAlignment.Center;
        _empty.Text = "A blank slate.\n\nPick a design mode and a kind in the Toolbox, then New Thing and click here.\n" +
                      "Or drag a prefab here from the Library, type a To-do above, use Gen AI Spec, or start from a sample prefab (Subject ▸ New Vibe From).";
        var stage = new Grid();
        stage.Children.Add(_scroll);
        stage.Children.Add(_empty);
        stage.Children.Add(_fx);
        SetRow(stage, 2);
        Children.Add(stage);

        _hint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");
        SetRow(_hint, 3);
        Children.Add(_hint);

        _surface.MouseLeftButtonDown += OnSurfaceDown;
        _surface.AllowDrop           =  true;
        _surface.DragOver            += (_, e) =>
                                        {
                                            e.Effects = e.Data.GetDataPresent(LabLibraryInspector.DragFormat) ? DragDropEffects.Copy : DragDropEffects.None;
                                            e.Handled = true;
                                        };
        _surface.Drop += (_, e) =>
                         {
                             if (e.Data.GetData(LabLibraryInspector.DragFormat) is not LabLibraryEntry entry) return;

                             var at = e.GetPosition(_surface);
                             _session.DropAt(Math.Max(0, at.X - CardWidth / 2), Math.Max(0, at.Y - 20));
                             e.Handled = true;
                             Focus();
                             entry.Open();
                         };
        KeyDown                      += OnKeyDown;
        session.Changed              += (_, _) => Refresh();
        session.ToolChanged          += (_, _) => Refresh();
        session.Cheered              += (_, cheer) => Celebrate(cheer);
        session.ActivityChanged      += (_, _) => UpdateRun();
        session.LogChanged           += (_, _) => UpdateRun();
        _scroll.PreviewMouseWheel    += (_, e) =>
                                        {
                                            if (Keyboard.Modifiers != ModifierKeys.Control) return;

                                            ZoomBy(e.Delta > 0 ? 1.1 : 1 / 1.1, e.GetPosition(_scroll));
                                            e.Handled = true;
                                        };
        Loaded                       += (_, _) => Refresh();
        Refresh();
        UpdateZoomText();
        UpdateRun();
    }

    // ---- zoom ------------------------------------------------------------------------------------

    private void ZoomBy(double factor, Point? at) => ZoomTo(_zoom.ScaleX * factor, at);

    /// <summary>Zooms the canvas, keeping the point under <paramref name="at" /> (in the scroll viewer; null: its centre) where it is.</summary>
    private void ZoomTo(double scale, Point? at)
    {
        scale = Math.Clamp(scale, 0.2, 4);
        var    anchor = at ?? new Point(_scroll.ViewportWidth / 2, _scroll.ViewportHeight / 2);
        double old    = _zoom.ScaleX;
        double x      = (_scroll.HorizontalOffset + anchor.X) / old, y = (_scroll.VerticalOffset + anchor.Y) / old;
        _zoom.ScaleX = _zoom.ScaleY = scale;
        _scroll.UpdateLayout();
        _scroll.ScrollToHorizontalOffset(x * scale - anchor.X);
        _scroll.ScrollToVerticalOffset(y * scale - anchor.Y);
        UpdateZoomText();
    }

    private void ZoomToFit()
    {
        var things = _session.Project.Things.Where(Drawn).ToList();
        if (things.Count == 0 || _scroll.ViewportWidth <= 0)
        {
            ZoomTo(1, null);
            return;
        }

        double width  = things.Max(t => t.X) + CardWidth + 40, height = things.Max(t => t.Y) + 200;
        ZoomTo(Math.Min(_scroll.ViewportWidth / width, _scroll.ViewportHeight / height), null);
        _scroll.ScrollToHome();
    }

    private void UpdateZoomText() => _zoomText.Text = $"{_zoom.ScaleX * 100:0}%";

    // ---- the run ---------------------------------------------------------------------------------

    private void UpdateRun()
    {
        bool running = _session.IsRunning;
        _runStrip.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (!running) return;

        _runText.Text = $"Working on {_session.RunWhat} · {_session.RunSummary()}";
        if (_session.Activity.LastOrDefault() is { } last)
        {
            _runIcon.Content = VibeUi.Icon(last.IconKey, 16);
            _runLast.Text    = last.Kind == VibeActivity.Thinking ? "thinking: " + LabUi.Shorten(last.Text.ReplaceLineEndings(" "), 120) : LabUi.Shorten(last.Text.ReplaceLineEndings(" "), 140);
        }
    }
    // ---- drawing ---------------------------------------------------------------------------------

    /// <summary>Whether the thing gets a card at the current layer (deeper things are listed in their parent's card).</summary>
    private bool Drawn(VibeThing thing) => thing.Layer <= _session.Layer || _session.Project.Find(thing.Parent) is null;

    private void Refresh()
    {
        BuildCards();
        DrawEdges();
        UpdateBar();
        _empty.Visibility = _session.Project.Things.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var tool = _session.HeldTool is { } id ? VibeCatalog.Tool(id) : null;
        _hint.Text = _session.LinkFrom is { } from ? $"Interconnect: click what {from.Title} relates to (Esc stops)."
                     : tool is not null ? $"{tool.Name}: {tool.Description}. Esc puts it down."
                     : $"{VibeCatalog.Of(_session.Mode).Title} · new things are {_session.Kind}s · layer {_session.Layer}. " +
                       "Drag to move; double-click to open; right-click for more; F5 runs the model on the selected thing.";
    }

    private void UpdateBar()
    {
        var goals = VibeGoals.Of(_session.Project);
        int met   = goals.Count(g => g.Met);
        _goalBar.Value = goals.Count == 0 ? 0 : met / (double)goals.Count;
        _goals.Text    = goals.Count == 0 ? "No goals yet" : $"{met * 100 / goals.Count}% · {met} of {goals.Count} goals met";
        _momentum.Text = $"{_session.Project.Xp} pts · level {_session.Level} ({_session.ToNextLevel} to next)";
        _combo.Text    = _session.Combo >= 3 ? $"combo ×{_session.Combo}" : string.Empty;
    }

    private void BuildCards()
    {
        _cards.Children.Clear();
        _boxes.Clear();
        var project  = _session.Project;
        var maxSpend = Math.Max(1, project.Things.Count == 0 ? 1 : project.Things.Max(Spend));

        foreach (var thing in project.Things.Where(Drawn))
        {
            var box = Card(thing, maxSpend);
            Canvas.SetLeft(box, thing.X);
            Canvas.SetTop(box, thing.Y);
            _cards.Children.Add(box);
            _boxes[thing.Id] = box;
        }

        var drawn = project.Things.Where(Drawn).ToList();
        _surface.Width  = Math.Max(drawn.Count == 0 ? 0 : drawn.Max(t => t.X) + CardWidth + 120, 600);
        _surface.Height = Math.Max(drawn.Count == 0 ? 0 : drawn.Max(t => t.Y) + 260, 400);
    }

    private static double Spend(VibeThing t) => t.Tokens / 1000.0 + t.Seconds;

    private Border Card(VibeThing thing, double maxSpend)
    {
        var  project  = _session.Project;
        bool selected = _session.Selected == thing;
        bool linking  = _session.LinkFrom == thing;
        bool match    = _session.FindText.Length > 0 && _session.Matches(thing);

        var stack  = new StackPanel();
        var header = new DockPanel();
        header.Children.Add(VibeUi.Icon(VibeCatalog.IconOf(thing), 20).Also(i => i.Margin = new Thickness(0, 0, 6, 0)));
        if (thing.Abstract) header.Children.Add(VibeUi.Icon(VibeCatalog.IconAbstract, thing, 14).Also(i => i.Margin = new Thickness(0, 0, 4, 0)).Also(i => i.ToolTip = "Abstract: a concept or base, not built directly"));
        if (thing.Status == VibeStatus.Resolved) header.Children.Add(VibeUi.Icon(VibeCatalog.IconResolve, 14).Also(i => i.Margin = new Thickness(0, 0, 4, 0)));
        var title = LabUi.Label(thing.Title, bold: true);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.FontSize     = 13;
        if (thing.Abstract) title.FontStyle = FontStyles.Italic;
        header.Children.Add(title);
        stack.Children.Add(header);

        var kind = LabUi.Label($"{(thing.Abstract ? "abstract " : string.Empty)}{thing.Kind} · {thing.Name}{(thing.Status == VibeStatus.Building ? " · building" : string.Empty)}", muted: true);
        kind.FontSize     = 10;
        kind.TextTrimming = TextTrimming.CharacterEllipsis;
        stack.Children.Add(kind);

        // the parts that are deeper than the layer shown are listed in the card, like the items of a menu
        var hidden = project.ChildrenOf(thing.Id).Where(c => !Drawn(c)).ToList();
        foreach (var child in hidden.Take(6))
        {
            var line = VibeUi.IconText(VibeCatalog.IconOf(child), child.Title, 12);
            line.Margin = new Thickness(4, 1, 0, 0);
            stack.Children.Add(line);
        }

        if (hidden.Count > 6) stack.Children.Add(LabUi.Label($"  … {hidden.Count - 6} more", muted: true).Also(l => l.FontSize = 10));

        var badges = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        void Badge(string tool, string text, string tip)
        {
            var b = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 0), ToolTip = tip, Background = Brushes.Transparent };
            b.Children.Add(VibeUi.Icon(VibeCatalog.Tool(tool).IconKey, thing, 13));
            if (text.Length > 0)
                b.Children.Add(LabUi.Label(text).Also(l =>
                                                      {
                                                          l.FontSize = 11;
                                                          l.Margin   = new Thickness(2, 0, 0, 0);
                                                      }));
            badges.Children.Add(b);
        }

        if (thing.Priority > 0) Badge(VibeCatalog.ToolPriority, thing.Priority.ToString(), $"Priority {thing.Priority} of 6");
        if (thing.Tracked) Badge(VibeCatalog.ToolTrack, string.Empty, "Tracked");
        if (thing.DoLines.Any()) Badge(VibeCatalog.ToolDo, thing.DoLines.Count().ToString(), string.Join("\n", thing.DoLines.Select(l => "Do: " + l)));
        if (thing.DontLines.Any()) Badge(VibeCatalog.ToolDont, thing.DontLines.Count().ToString(), string.Join("\n", thing.DontLines.Select(l => "Don't: " + l)));
        if (thing.Todo.Trim().Length > 0) Badge(VibeCatalog.ToolTodo, VibeThing.Lines(thing.Todo).Count().ToString(), thing.Todo);
        if (thing.Fix.Length > 0) Badge(VibeCatalog.ToolFix, string.Empty, thing.Fix);
        if (thing.Tags.Count > 0) Badge(VibeCatalog.ToolTag, string.Join(", ", thing.Tags.Take(3)), string.Join(", ", thing.Tags));
        if (thing.Runs > 0 && _session.Reveal) Badge(VibeCatalog.ToolReveal, $"{thing.Tokens / 1000.0:0.#}k · {thing.Seconds:0}s", $"{thing.Runs} run(s), {thing.Tokens:N0} tokens, {thing.Seconds:0.#} s, ${thing.CostUsd:0.000}");
        if (badges.Children.Count > 0) stack.Children.Add(badges);

        // the thing's colour (its kind's) down the card's left edge, the colour its goals and badges share
        var body  = new DockPanel();
        var strip = new Border { Width = 4, CornerRadius = new CornerRadius(2), Background = VibeColors.Of(thing), Margin = new Thickness(-4, 0, 6, 0) };
        DockPanel.SetDock(strip, Dock.Left);
        body.Children.Add(strip);
        body.Children.Add(stack);
        var box = new Border
                  {
                      Width           = CardWidth, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 6, 8, 6), Child = body, Cursor = Cursors.Hand, Tag = thing.Id,
                      BorderThickness = new Thickness(selected || linking || match ? 3 : thing.Status == VibeStatus.Resolved ? 2 : 1), ToolTip = ThingTip(thing)
                  };
        box.SetResourceReference(Border.BackgroundProperty, "Theme.Surface");
        if (selected || linking) box.SetResourceReference(Border.BorderBrushProperty, "Theme.Accent");
        else if (match) box.BorderBrush = LabUi.Amber;
        else
            box.BorderBrush = thing.Status switch
            {
                VibeStatus.Resolved => LabUi.Green,
                VibeStatus.Building => LabUi.Amber,
                _                   => Edge
            };

        if (_session.Reveal) box.Background = Heat(Spend(thing) / maxSpend, thing.Runs > 0);
        if (_session.FindText.Length > 0 && !match) box.Opacity = 0.3;
        else if (thing.Layer < _session.Layer) box.Opacity = 0.55;
        if (thing.Abstract && !selected && !linking && !match) box.BorderBrush = new DrawingBrush
        {
            Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute, TileMode = TileMode.Tile,
            Drawing  = new GeometryDrawing(Edge, null, new GeometryGroup { Children = { new RectangleGeometry(new Rect(0, 0, 4, 4)), new RectangleGeometry(new Rect(4, 4, 4, 4)) } })
        }; // dashed: not built directly
        if (thing.Status == VibeStatus.Resolved && !selected) box.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.LimeGreen, BlurRadius = 10, ShadowDepth = 0, Opacity = 0.5 };
        else if (selected) box.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.45 };

        box.MouseLeftButtonDown += OnCardDown;
        box.MouseMove           += OnCardMove;
        box.MouseLeftButtonUp   += OnCardUp;
        box.MouseRightButtonUp  += OnCardRight;
        return box;
    }

    private static string ThingTip(VibeThing t)
    {
        var text = new StringBuilder($"{t.Title} ({t.Name})\n{VibeCatalog.Of(t.Mode).Title} / {t.Kind} · layer {t.Layer} · {t.Status}");
        foreach (string l in t.DoLines) text.Append("\nDo: ").Append(l);
        foreach (string l in t.DontLines) text.Append("\nDon't: ").Append(l);
        return text.ToString();
    }

    /// <summary>A color from cold (little spend) to hot (the most); grey when nothing was spent.</summary>
    private static Brush Heat(double share, bool any)
    {
        if (!any) return LabUi.Frozen(0x80, 0x80, 0x80, 0x30);

        share = Math.Clamp(share, 0, 1);
        byte r = (byte)(0x3B + (0xFF - 0x3B) * share);
        byte g = (byte)(0x82 + (0x5C - 0x82) * share);
        byte b = (byte)(0xD6 + (0x3A - 0xD6) * share);
        return LabUi.Frozen(r, g, b, 0x60);
    }

    private Rect RectOf(string id)
    {
        if (!_boxes.TryGetValue(id, out var box) || _session.Project.Find(id) is not { } thing) return Rect.Empty;

        box.Measure(new Size(CardWidth, double.PositiveInfinity));
        return new Rect(thing.X, thing.Y, CardWidth, Math.Max(40, box.DesiredSize.Height));
    }

    /// <summary>The thing's card, or the card of the nearest ancestor that has one.</summary>
    private string? DrawnId(string id)
    {
        var thing = _session.Project.Find(id);
        while (thing is not null && !_boxes.ContainsKey(thing.Id)) thing = _session.Project.Find(thing.Parent);
        return thing?.Id;
    }

    private void DrawEdges()
    {
        _edges.Children.Clear();
        var seen = new HashSet<(string, string, string)>();
        foreach (var link in _session.Project.Links)
        {
            if (DrawnId(link.From) is not { } fromId || DrawnId(link.To) is not { } toId || fromId == toId || !seen.Add((fromId, toId, link.Label))) continue;

            var from = RectOf(fromId);
            var to   = RectOf(toId);
            if (from.IsEmpty || to.IsEmpty) continue;

            var   a     = EdgePoint(from, Center(to));
            var   b     = EdgePoint(to, Center(from));
            bool  hot   = _session.Selected is { } s && (s.Id == link.From || s.Id == link.To);
            Brush brush = hot ? LabUi.Blue : Edge;
            _edges.Children.Add(new Shapes.Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = brush, StrokeThickness = hot ? 2.4 : 1.6 });
            _edges.Children.Add(Arrow(a, b, brush));

            var label = new TextBlock { Text = link.Label, FontStyle = FontStyles.Italic, FontSize = 11, Padding = new Thickness(3, 0, 3, 0) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Text");
            label.SetResourceReference(TextBlock.BackgroundProperty, "Theme.BackgroundAlt");
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(label, (a.X + b.X) / 2 - label.DesiredSize.Width / 2);
            Canvas.SetTop(label, (a.Y + b.Y) / 2 - label.DesiredSize.Height / 2);
            _edges.Children.Add(label);
        }
    }

    private static Point Center(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    /// <summary>Where the line from the rectangle's center toward <paramref name="toward" /> leaves the rectangle.</summary>
    private static Point EdgePoint(Rect r, Point toward)
    {
        var    c  = Center(r);
        double dx = toward.X - c.X, dy = toward.Y - c.Y;
        if (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01) return c;

        double sx = Math.Abs(dx) < 0.01 ? double.MaxValue : r.Width / 2 / Math.Abs(dx);
        double sy = Math.Abs(dy) < 0.01 ? double.MaxValue : r.Height / 2 / Math.Abs(dy);
        double s  = Math.Min(sx, sy);
        return new Point(c.X + dx * s, c.Y + dy * s);
    }

    private static Shapes.Polygon Arrow(Point from, Point to, Brush brush)
    {
        var dir = to - from;
        if (dir.Length < 0.01) dir = new Vector(1, 0);
        dir.Normalize();
        var normal = new Vector(-dir.Y, dir.X);
        return new Shapes.Polygon { Points = [to, to - dir * 10 + normal * 5, to - dir * 10 - normal * 5], Fill = brush };
    }

    // ---- the mouse -------------------------------------------------------------------------------

    private void OnSurfaceDown(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled) return;

        Focus();
        var at = e.GetPosition(_surface);
        if (e.ClickCount == 2 && _session.HeldTool is null)
        {
            _session.AddThing(at.X - CardWidth / 2, at.Y - 20);
            return;
        }

        _session.ClickEmpty(at.X - CardWidth / 2, at.Y - 20);
    }

    private void OnCardDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: string id } box) return;

        e.Handled = true;
        Focus();
        if (e.ClickCount == 2)
        {
            _session.Select(id);
            _session.ShowThing();
            return;
        }

        _dragging   = id;
        _dragMoved  = false;
        _dragOffset = e.GetPosition(box);
        box.CaptureMouse();
    }

    private void OnCardMove(object sender, MouseEventArgs e)
    {
        if (_dragging is null || sender is not Border box || e.LeftButton != MouseButtonState.Pressed || _session.Project.Find(_dragging) is not { } thing) return;

        var    at = e.GetPosition(_cards);
        double x  = Math.Max(0, at.X - _dragOffset.X), y = Math.Max(0, at.Y - _dragOffset.Y);
        if (!_dragMoved && Math.Abs(x - thing.X) < 4 && Math.Abs(y - thing.Y) < 4) return;

        _dragMoved = true;
        thing.X    = x;
        thing.Y    = y;
        Canvas.SetLeft(box, x);
        Canvas.SetTop(box, y);
        DrawEdges();
    }

    private void OnCardUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border box || _dragging is null) return;

        string id = _dragging;
        _dragging = null;
        box.ReleaseMouseCapture();
        e.Handled = true;
        if (_dragMoved)
        {
            _session.Moved();
            _session.Select(id);
            Refresh();
            return;
        }

        if (_session.Project.Find(id) is { } thing) _session.ClickThing(thing, false);
    }

    private void OnCardRight(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: string id } box || _session.Project.Find(id) is not { } thing) return;

        e.Handled = true;
        if (_session.HeldTool is { } tool && VibeCatalog.Tool(tool).AppliesToThing)
        {
            _session.ClickThing(thing, true);
            return;
        }

        _session.Select(id);
        var menu = new ContextMenu();
        void Item(string header, string icon, Action act, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, Icon = VibeUi.Icon(icon) };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }

        Item("Run Model on It", VibeCatalog.IconRun, () => _ = _session.RunAsync(thing), !_session.IsRunning);
        Item("Resolve", VibeCatalog.IconResolve, () => _session.SetStatus(thing, VibeStatus.Resolved), thing.Status != VibeStatus.Resolved);
        Item("Back to Proposed", "Undo", () => _session.SetStatus(thing, VibeStatus.Proposed), thing.Status != VibeStatus.Proposed);
        Item(thing.Abstract ? "Make Concrete" : "Make Abstract", VibeCatalog.IconAbstract, () => _session.SetAbstract(thing, !thing.Abstract));
        menu.Items.Add(new Separator());
        foreach (var t in VibeCatalog.Tools.Where(t => t.AppliesToThing && t.Id != VibeCatalog.ToolInterconnect))
            Item(t.Name, t.IconKey, () => _session.ApplyToolOnce(t.Id, thing));
        Item("New Part of It", VibeCatalog.Tool(VibeCatalog.ToolNew).IconKey, () => _session.AddThing(thing.X + 30, thing.Y + 130, parent: thing));
        menu.Items.Add(new Separator());
        Item("Open", VibeCatalog.IconThing, () => _session.ShowThing());
        Item("Delete", "TbDelete", () => _session.DeleteThing(thing));
        menu.PlacementTarget = box;
        menu.Placement       = PlacementMode.MousePoint;
        menu.IsOpen          = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;

        switch (e.Key)
        {
            case Key.Escape:
                if (_session.HeldTool is { } tool) _session.UseTool(tool);
                else _session.Select(null);
                e.Handled = true;
                break;
            case Key.Delete when _session.Selected is { } thing:
                _session.DeleteThing(thing);
                e.Handled = true;
                break;
            case Key.OemPlus or Key.Add when Keyboard.Modifiers == ModifierKeys.Control:
                ZoomBy(1.2, null);
                e.Handled = true;
                break;
            case Key.OemMinus or Key.Subtract when Keyboard.Modifiers == ModifierKeys.Control:
                ZoomBy(1 / 1.2, null);
                e.Handled = true;
                break;
            case Key.D0 or Key.NumPad0 when Keyboard.Modifiers == ModifierKeys.Control:
                ZoomToFit();
                e.Handled = true;
                break;
            case Key.F when Keyboard.Modifiers == ModifierKeys.Control:
                _findBox.Focus();
                e.Handled = true;
                break;
            case >= Key.D1 and <= Key.D6 when Keyboard.Modifiers == ModifierKeys.None && _session.Selected is { } thing:
                _session.Edit(_ => thing.Priority = e.Key - Key.D0);
                _session.Cheer($"Priority {thing.Priority}", 3, thing);
                e.Handled = true;
                break;
        }
    }

    // ---- celebrating -----------------------------------------------------------------------------

    private void Celebrate(VibeCheer cheer)
    {
        UpdateBar();
        if (!_session.Celebrations) return;

        Point at;
        if (cheer.ThingId is not null && DrawnId(cheer.ThingId) is { } id && RectOf(id) is { IsEmpty: false } r)
            at = new Point((r.X + r.Width / 2) * _zoom.ScaleX - _scroll.HorizontalOffset, r.Y * _zoom.ScaleY - _scroll.VerticalOffset);
        else at = new Point(Math.Max(80, _fx.ActualWidth / 2), Math.Max(60, _fx.ActualHeight / 3));

        var text = new TextBlock
                   {
                       Text       = $"+{cheer.Points}  {cheer.Text}", FontWeight = FontWeights.Bold, FontSize = cheer.Big ? 20 : 14,
                       Foreground = cheer.Big ? Confetti[_random.Next(Confetti.Length)] : LabUi.Amber,
                       Effect     = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.6 }
                   };
        text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(text, at.X - text.DesiredSize.Width / 2);
        Canvas.SetTop(text, at.Y - 10);
        var move = new TranslateTransform();
        text.RenderTransform = move;
        _fx.Children.Add(text);
        var duration = TimeSpan.FromMilliseconds(cheer.Big ? 1800 : 1100);
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, cheer.Big ? -90 : -50, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        var fade = new DoubleAnimation(1, 0, duration) { BeginTime = TimeSpan.FromMilliseconds(duration.TotalMilliseconds * 0.4) };
        fade.Completed += (_, _) => _fx.Children.Remove(text);
        text.BeginAnimation(OpacityProperty, fade);

        if (cheer.ThingId is not null && _boxes.TryGetValue(DrawnId(cheer.ThingId) ?? string.Empty, out var box))
        {
            var pulse = new ScaleTransform(1, 1, CardWidth / 2, 20);
            box.RenderTransform = pulse;
            var grow = new DoubleAnimation(1, cheer.Big ? 1.12 : 1.05, TimeSpan.FromMilliseconds(120)) { AutoReverse = true };
            pulse.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            pulse.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }

        if (cheer.Big) Burst(at);
    }

    /// <summary>Confetti flying out from a point.</summary>
    private void Burst(Point at)
    {
        for (int i = 0; i < 36; i++)
        {
            var piece = new Shapes.Rectangle { Width = 5 + _random.Next(5), Height = 3 + _random.Next(4), Fill = Confetti[i % Confetti.Length], RadiusX = 1, RadiusY = 1 };
            Canvas.SetLeft(piece, at.X);
            Canvas.SetTop(piece, at.Y);
            var transforms = new TransformGroup();
            var spin       = new RotateTransform();
            var move       = new TranslateTransform();
            transforms.Children.Add(spin);
            transforms.Children.Add(move);
            piece.RenderTransform = transforms;
            _fx.Children.Add(piece);

            double angle    = _random.NextDouble() * Math.PI * 2;
            double distance = 60 + _random.NextDouble() * 110;
            var    time     = TimeSpan.FromMilliseconds(700 + _random.Next(600));
            var    ease     = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, Math.Cos(angle) * distance, time) { EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, Math.Sin(angle) * distance + 60, time) { EasingFunction = ease });
            spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, _random.Next(-540, 540), time));
            var fade = new DoubleAnimation(1, 0, time);
            fade.Completed += (_, _) => _fx.Children.Remove(piece);
            piece.BeginAnimation(OpacityProperty, fade);
        }
    }
}
