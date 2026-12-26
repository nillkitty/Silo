using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Silo.Labs.Vibe;

/// <summary>An inspector of the Vibe Lab that is built again (once the hand using it is done) when the session says so.</summary>
internal abstract class VibePane : LabInspector
{
    private bool _pending;
    private bool _ready;

    protected VibePane(VibeLabSession session) => Session = session;

    protected VibeLabSession Session { get; }

    protected StackPanel Content { get; } = new();

    protected override UIElement BuildView()
    {
        _ready = true;
        Fill();
        return new ScrollViewer { Content = Content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    public override void OnShown() => Fill();

    protected void Rebuild()
    {
        if (!_ready || _pending || !IsShown) return;

        _pending = true;
        Application.Current?.Dispatcher.InvokeAsync(() =>
                                                    {
                                                        _pending = false;
                                                        Fill();
                                                    }, DispatcherPriority.Background);
    }

    private void Fill()
    {
        Content.Children.Clear();
        Build();
    }

    protected abstract void Build();

    protected void Add(UIElement element) => Content.Children.Add(element);

    /// <summary>A heading with an icon.</summary>
    protected static UIElement Heading(string icon, string text)
    {
        var row = VibeUi.IconText(icon, text, 18, true);
        row.Margin = new Thickness(6, 8, 6, 4);
        return row;
    }

    /// <summary>A form whose titles each have an icon.</summary>
    protected static Grid Form(IEnumerable<(string Icon, string Title, UIElement Control)> rows, double titleWidth = 104)
    {
        var grid = new Grid { Margin = new Thickness(6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(titleWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int row = 0;
        foreach (var (icon, title, control) in rows)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = VibeUi.IconText(icon, title, 16, muted: true);
            label.Margin            = new Thickness(0, 3, 6, 3);
            label.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(label, row);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            if (control is FrameworkElement fe) fe.Margin = new Thickness(0, 2, 0, 2);
            grid.Children.Add(label);
            grid.Children.Add(control);
            row++;
        }

        return grid;
    }

    protected static TextBox Memo(string text, Action<string> changed, double height = 64)
    {
        var box = LabUi.Memo(text, changed, wrap: true);
        box.Height     = height;
        box.FontFamily = new FontFamily("Segoe UI");
        box.Margin     = new Thickness(0, 2, 0, 2);
        return box;
    }

    protected static string Join(IEnumerable<string> items) => string.Join(", ", items);

    protected static List<string> Split(string text) => text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    protected static TextBlock Note(string text)
    {
        var note = LabUi.Label(text, muted: true, wrap: true);
        note.Margin   = new Thickness(6, 2, 6, 4);
        note.FontSize = 11;
        return note;
    }

    /// <summary>A list of files (or other items) with a remove button on each, and an add button.</summary>
    protected UIElement Items(List<string> items, Action add, Action<string> remove)
    {
        var stack = new StackPanel();
        foreach (string item in items.ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            var x   = LabUi.IconButton("TbDelete", () => remove(item), "Remove");
            DockPanel.SetDock(x, System.Windows.Controls.Dock.Right);
            row.Children.Add(x);
            row.Children.Add(LabUi.Label(Path.GetFileName(item) is { Length: > 0 } name ? name : item).Also(l =>
                                                                                                         {
                                                                                                             l.ToolTip      = item;
                                                                                                             l.TextTrimming = TextTrimming.CharacterEllipsis;
                                                                                                         }));
            stack.Children.Add(row);
        }

        stack.Children.Add(LabUi.Bar(LabUi.Button(items.Count == 0 ? "Add…" : "Add more…", add, icon: "Plus")).Also(b => b.Margin = new Thickness(0)));
        return stack;
    }

    /// <summary>Typed cues, each with its icon: a kind and words, with a row to add one.</summary>
    protected UIElement Cues(List<VibeCue> cues)
    {
        var stack = new StackPanel();
        foreach (var cue in cues.ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            var x   = LabUi.IconButton("TbDelete", () => Session.EditStructure(_ => cues.Remove(cue)), "Remove the cue");
            DockPanel.SetDock(x, System.Windows.Controls.Dock.Right);
            row.Children.Add(x);
            var kind = VibeUi.IconText(VibeCatalog.CueIcon(cue.Kind), VibeCatalog.CueTitle(cue.Kind), 16, true);
            kind.Width = 132;
            DockPanel.SetDock(kind, System.Windows.Controls.Dock.Left);
            row.Children.Add(kind);
            row.Children.Add(LabUi.Field(cue.Text, v => Session.Edit(_ => cue.Text = v), 80));
            stack.Children.Add(row);
        }

        var combo = new ComboBox { Width = 150 };
        foreach (var k in Enum.GetValues<VibeCueKind>())
            combo.Items.Add(new ComboBoxItem { Content = VibeUi.IconText(VibeCatalog.CueIcon(k), VibeCatalog.CueTitle(k), 16), Tag = k });
        combo.SelectedIndex = 0;
        var text = LabUi.Line(string.Empty, _ => { }, 80, "The cue's words; Enter adds it");
        void AddCue()
        {
            if (text.Text.Trim().Length == 0 || combo.SelectedItem is not ComboBoxItem { Tag: VibeCueKind k }) return;

            Session.EditStructure(_ => cues.Add(new VibeCue { Kind = k, Text = text.Text.Trim() }));
            Session.Cheer($"Cue: {VibeCatalog.CueTitle(k)}", 5);
        }

        text.KeyDown += (_, e) =>
                        {
                            if (e.Key == Key.Enter) AddCue();
                        };
        var add = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        DockPanel.SetDock(combo, System.Windows.Controls.Dock.Left);
        add.Children.Add(combo);
        var plus = LabUi.IconButton("Plus", AddCue, "Add the cue");
        DockPanel.SetDock(plus, System.Windows.Controls.Dock.Right);
        add.Children.Add(plus);
        add.Children.Add(text);
        stack.Children.Add(add);
        return stack;
    }

    protected static IEnumerable<string> PickFiles(string title)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = title, Multiselect = true };
        return dialog.ShowDialog() == true ? dialog.FileNames : [];
    }
}

/// <summary>
///     The toolbox: the LLM switches, the design modes and their kinds, the Vibe Tools, the abstraction layers and the project's items, as big
///     tiles with their names in full. A pane of its own, so it floats, docks and resizes like the others.
/// </summary>
internal sealed class VibeToolboxInspector : VibePane
{
    private const double TileWidth  = 78;
    private const double TileHeight = 66;

    public VibeToolboxInspector(VibeLabSession session) : base(session)
    {
        session.ToolChanged += (_, _) => Rebuild();
        session.Loaded      += (_, _) => Rebuild();
    }

    public override string Id => "toolbox";

    public override string Title => "Toolbox";

    public override string IconKey => VibeCatalog.IconToolbox;

    public override LabDock Dock => LabDock.Left;

    public override int Lane => 0;

    protected override void Build()
    {
        var llm = Session.Project.Llm;
        Section("Icon004AiAssistant", "LLM", VibeCatalog.LlmItems.Select(i => Tile(i.IconKey, i.Name, i.Description, i.Id switch
        {
            VibeCatalog.LlmRun    => llm.RunModel,
            VibeCatalog.LlmCowork => llm.Cowork,
            VibeCatalog.LlmBreak  => llm.BreakMode,
            _                     => false
        }, () => Session.UseLlmItem(i.Id))));

        Section(VibeCatalog.Of(Session.Mode).IconKey, "Design Mode",
                VibeCatalog.Modes.Select(m => Tile(m.IconKey, m.Short, $"{m.Title}: {m.Description}", m.Mode == Session.Mode, () => Session.SetMode(m.Mode))));

        var mode = VibeCatalog.Of(Session.Mode);
        bool adding = Session.HeldTool == VibeCatalog.ToolNew;
        Section(mode.IconKey, mode.Title, mode.Kinds.Select(k => Tile(k.IconKey, k.Name, $"New {k.Name}: pick it, then click the canvas", adding && k.Name == Session.Kind,
                                                                     () => Session.SetKind(k.Name))));

        Section(VibeCatalog.IconToolbox, "Vibe Tools", VibeCatalog.Tools.Select(t => Tile(t.IconKey, t.Name, t.Description,
                                                                                          Session.HeldTool == t.Id || (t.Id == VibeCatalog.ToolReveal && Session.Reveal) ||
                                                                                          (t.Id == VibeCatalog.ToolInteractive && Session.InteractiveOn),
                                                                                          () => Session.UseTool(t.Id))));

        Section(VibeCatalog.Layers[Session.Layer - 1].IconKey, "Abstraction Layers",
                VibeCatalog.Layers.Select(l => Tile(l.IconKey, l.Title, l.Description, l.Number == Session.Layer, () => Session.SetLayer(l.Number))));

        Section("Icon025Library", "Project", VibeCatalog.ProjectItems.Select(i => Tile(i.IconKey, i.Name, i.Description, false, () => Session.UseProjectItem(i.Id))));
    }

    private void Section(string icon, string title, IEnumerable<UIElement> tiles)
    {
        Add(Heading(icon, title));
        var wrap = new WrapPanel { Margin = new Thickness(4, 0, 4, 4) };
        foreach (var tile in tiles) wrap.Children.Add(tile);
        Add(wrap);
    }

    /// <summary>A tile: a big icon over its name, which wraps rather than being cut off; lit when it is on.</summary>
    private static Border Tile(string icon, string name, string tip, bool on, Action click)
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        var glyph = VibeUi.Icon(icon, 26);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.Margin              = new Thickness(0, 2, 0, 3);
        stack.Children.Add(glyph);
        stack.Children.Add(new TextBlock { Text = name, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, LineHeight = 12 });

        var tile = new Border
                   {
                       Width = TileWidth, MinHeight = TileHeight, Margin = new Thickness(2), Padding = new Thickness(3), CornerRadius = new CornerRadius(6),
                       BorderThickness = new Thickness(on ? 2 : 1), Child = stack, Cursor = Cursors.Hand, ToolTip = $"{name}\n{tip}"
                   };
        if (on)
        {
            tile.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");
            tile.SetResourceReference(Border.BorderBrushProperty, "Theme.Accent");
            tile.SetValue(TextElement.ForegroundProperty, Brushes.White);
        }
        else
        {
            tile.SetResourceReference(Border.BackgroundProperty, "Theme.Surface");
            tile.SetResourceReference(Border.BorderBrushProperty, "Theme.Border");
            tile.SetResourceReference(TextElement.ForegroundProperty, "Theme.Text");
        }

        tile.MouseEnter        += (_, _) => tile.Opacity = 0.85;
        tile.MouseLeave        += (_, _) => tile.Opacity = 1;
        tile.MouseLeftButtonUp += (_, e) =>
                                  {
                                      e.Handled = true;
                                      click();
                                  };
        return tile;
    }
}

/// <summary>The things: proposed ones, the project's tree, the to-dos, tracked favorites and resolved ones.</summary>
internal sealed class VibeThingsInspector : LabInspector
{
    private readonly VibeLabSession _session;
    private readonly TreeView       _tree = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private          bool           _filling;
    private          bool           _pending;
    private          bool           _ready;

    public VibeThingsInspector(VibeLabSession session)
    {
        _session                 =  session;
        session.Loaded           += (_, _) => Rebuild();
        session.SelectionChanged += (_, _) => Rebuild();
    }

    public override string Id => "things";

    public override string Title => "Things";

    public override string IconKey => VibeCatalog.IconThings;

    public override LabDock Dock => LabDock.Left;

    public override int Lane => 1;

    public override LabPaneKind Kind => LabPaneKind.Entity;

    protected override UIElement BuildView()
    {
        _ready = true;
        Fill();
        return _tree;
    }

    public override void OnShown() => Fill();

    private void Rebuild()
    {
        if (!_ready || _pending || !IsShown) return;

        _pending = true;
        Application.Current?.Dispatcher.InvokeAsync(() =>
                                                    {
                                                        _pending = false;
                                                        Fill();
                                                    }, DispatcherPriority.Background);
    }

    private void Fill()
    {
        var project = _session.Project;
        _filling = true;
        _tree.Items.Clear();

        TreeViewItem Group(string icon, string title, int count, bool open = true)
        {
            var group = new TreeViewItem { Header = VibeUi.IconText(icon, $"{title}  ({count})", 16, true), IsExpanded = open };
            _tree.Items.Add(group);
            return group;
        }

        TreeViewItem ItemOf(VibeThing t)
        {
            var row = VibeUi.IconText(VibeCatalog.IconOf(t), t.Title, 16);
            if (t.Abstract && row.Children[^1] is TextBlock label) label.FontStyle = FontStyles.Italic;
            if (t.Status == VibeStatus.Resolved) row.Children.Add(VibeUi.Icon(VibeCatalog.IconResolve, 13).Also(i => i.Margin = new Thickness(4, 0, 0, 0)));
            if (t.Tracked) row.Children.Add(VibeUi.Icon(VibeCatalog.Tool(VibeCatalog.ToolTrack).IconKey, t, 13).Also(i => i.Margin = new Thickness(4, 0, 0, 0)));
            if (t.Priority > 0) row.Children.Add(LabUi.Label(" " + VibeCatalog.Dice[t.Priority], muted: true));
            var item = new TreeViewItem { Header = row, Tag = t.Id, IsSelected = _session.Selected == t, ToolTip = $"{t.Name} · {t.Kind} · layer {t.Layer} · {t.Status}" };
            item.Selected += (_, e) =>
                             {
                                 if (e.OriginalSource != item || _filling) return;

                                 _session.Select(t.Id);
                             };
            item.MouseDoubleClick += (_, e) =>
                                     {
                                         if (!item.IsSelected) return;

                                         e.Handled = true;
                                         _session.ShowThing();
                                     };
            return item;
        }

        var todo = Group(VibeCatalog.Tool(VibeCatalog.ToolTodo).IconKey, "To-do", project.Ideas.Count);
        foreach (string idea in project.Ideas.ToList())
        {
            var item = new TreeViewItem { Header = LabUi.Label(idea), ToolTip = $"Double-click to make it a {_session.Kind} of {VibeCatalog.Of(_session.Mode).Title}" };
            item.MouseDoubleClick += (_, e) =>
                                     {
                                         e.Handled = true;
                                         _session.Promote(idea);
                                     };
            todo.Items.Add(item);
        }

        if (project.Ideas.Count == 0) todo.Items.Add(new TreeViewItem { Header = LabUi.Label("Type in the To-do box above the canvas", muted: true), Focusable = false });

        var proposed = project.Things.Where(t => t.Status != VibeStatus.Resolved).OrderByDescending(t => t.Priority).ThenBy(t => t.Layer).ToList();
        var open     = Group(VibeCatalog.Tool(VibeCatalog.ToolPriority).IconKey, "Proposed", proposed.Count);
        foreach (var t in proposed) open.Items.Add(ItemOf(t));

        var all = Group(VibeCatalog.ProjectItems.First(i => i.Id == "ast").IconKey, "Project", project.Things.Count);
        void Children(ItemsControl parent, string? id, int depth)
        {
            foreach (var t in project.ChildrenOf(id).OrderBy(t => t.Mode).ThenBy(t => t.Y).ThenBy(t => t.X))
            {
                var item = ItemOf(t);
                item.IsExpanded = depth < 3;
                parent.Items.Add(item);
                if (depth < 12) Children(item, t.Id, depth + 1);
            }
        }

        Children(all, null, 0);

        var tracked = project.Things.Where(t => t.Tracked).ToList();
        if (tracked.Count > 0)
        {
            var group = Group(VibeCatalog.Tool(VibeCatalog.ToolTrack).IconKey, "Tracked", tracked.Count);
            foreach (var t in tracked) group.Items.Add(ItemOf(t));
        }

        var resolved = project.Things.Where(t => t.Status == VibeStatus.Resolved).ToList();
        var done     = Group(VibeCatalog.IconResolve, "Resolved", resolved.Count, false);
        foreach (var t in resolved) done.Items.Add(ItemOf(t));

        _filling = false;
    }
}

/// <summary>The selected thing, in four tabs: General, Context (do, don't, priority...), Build (how the model builds it) and Feedback.</summary>
internal sealed class VibeThingInspector : VibePane
{
    private static int _tab;

    public VibeThingInspector(VibeLabSession session) : base(session)
    {
        session.Loaded           += (_, _) => Rebuild();
        session.SelectionChanged += (_, _) => Rebuild();
        session.LogChanged       += (_, _) => Rebuild();
    }

    public override string Id => "thing";

    public override string Title => "Thing";

    public override string IconKey => VibeCatalog.IconThing;

    public override LabPaneKind Kind => LabPaneKind.Entity;

    private static string ToolIcon(string id) => VibeCatalog.Tool(id).IconKey;

    protected override void Build()
    {
        if (Session.Selected is not { } t)
        {
            Add(Heading(VibeCatalog.IconThing, "No thing selected"));
            Add(Note("Click a thing on the canvas, or pick a kind in the Toolbox and click the canvas to make one."));
            return;
        }

        var head = new DockPanel { Margin = new Thickness(6, 6, 6, 4) };
        var run  = LabUi.Button(Session.IsRunning ? "Stop" : "Run", () =>
                                                                  {
                                                                      if (Session.IsRunning) Session.StopRun();
                                                                      else _ = Session.RunAsync(t);
                                                                  }, "Ask the model to advance this thing", icon: VibeCatalog.IconRun);
        DockPanel.SetDock(run, System.Windows.Controls.Dock.Right);
        head.Children.Add(run);
        var icon = VibeUi.Icon(VibeCatalog.IconOf(t), 22);
        icon.Margin = new Thickness(0, 0, 6, 0);
        head.Children.Add(icon);
        head.Children.Add(LabUi.Field(t.Name, v =>
                                              {
                                                  if (Session.Rename(t, v) is { } error) Session.Say(error);
                                                  else Session.Cheer($"Named {t.Name}", 3, t);
                                              }, 100, "The unique name: what code calls it").Also(b => b.FontWeight = FontWeights.SemiBold));
        Add(head);

        var tabs = new TabControl { Margin = new Thickness(4, 0, 4, 4) };
        tabs.Items.Add(new TabItem { Header = "General", Content = General(t) });
        tabs.Items.Add(new TabItem { Header = "Context", Content = Context(t) });
        tabs.Items.Add(new TabItem { Header = "Build", Content = BuildTab(t) });
        tabs.Items.Add(new TabItem { Header = "Feedback", Content = Feedback(t) });
        tabs.SelectedIndex     =  _tab;
        tabs.SelectionChanged += (_, e) =>
                                 {
                                     if (e.OriginalSource == tabs) _tab = tabs.SelectedIndex;
                                 };
        Add(tabs);
    }

    /// <summary>A drop-down whose items each have an icon.</summary>
    private static ComboBox IconCombo<T>(IEnumerable<(T Value, string Icon, string Text)> items, T selected, Action<T> changed)
    {
        var combo = new ComboBox { MinWidth = 140 };
        foreach (var (value, icon, text) in items)
        {
            var item = new ComboBoxItem { Content = VibeUi.IconText(icon, text, 16), Tag = value };
            combo.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(value, selected)) combo.SelectedItem = item;
        }

        combo.SelectionChanged += (_, _) =>
                                  {
                                      if (combo.SelectedItem is ComboBoxItem { Tag: T value }) changed(value);
                                  };
        return combo;
    }

    private UIElement General(VibeThing t)
    {
        var others = Session.Project.Things.Where(o => o != t && !IsUnder(o, t)).OrderBy(o => o.Name).Select(o => ((string?)o.Id, VibeCatalog.IconOf(o), o.Name))
                            .Prepend(((string?)null, "Icon016Heirarchy", "(none)"));
        return Form([
                        ("Icon045Signboard", "Display name", LabUi.Field(t.DisplayName, v => Session.EditStructure(_ => t.DisplayName = v.Trim()), 140, "What a person calls it")),
                        (VibeCatalog.Of(t.Mode).IconKey, "Mode", IconCombo(VibeCatalog.Modes.Select(m => (m.Mode, m.IconKey, m.Title)), t.Mode, v => Session.EditStructure(_ =>
                                                                                                                                         {
                                                                                                                                             t.Mode = v;
                                                                                                                                             if (VibeCatalog.Of(v).Kinds.All(k => k.Name != t.Kind)) t.Kind = VibeCatalog.Of(v).Kinds[0].Name;
                                                                                                                                         }))),
                        (VibeCatalog.IconOf(t), "Role", IconCombo(VibeCatalog.Of(t.Mode).Kinds.Select(k => (k.Name, k.IconKey, k.Name)), t.Kind, v => Session.EditStructure(_ => t.Kind = v))),
                        ("Icon016Heirarchy", "Part of", IconCombo(others, t.Parent, v => Session.EditStructure(_ => t.Parent = v))),
                        (VibeCatalog.IconAbstract, "Abstract", LabUi.Check("A concept or base, not built directly", t.Abstract, on => Session.SetAbstract(t, on),
                                                                           "Abstract things add no \"exists\" goal, and the model is told not to build them as something used directly")),
                        (VibeCatalog.Layers[t.Layer - 1].IconKey, "Layer", IconCombo(VibeCatalog.Layers.Select(l => (l.Number, l.IconKey, l.Title)), t.Layer, v => Session.EditStructure(_ => t.Layer = v))),
                        (t.Status == VibeStatus.Resolved ? VibeCatalog.IconResolve : "Icon018Task", "Status",
                         IconCombo(Enum.GetValues<VibeStatus>().Select(s => (s, s switch
                         {
                             VibeStatus.Resolved => VibeCatalog.IconResolve,
                             VibeStatus.Building => "Icon034Repair",
                             _                   => "Icon015Idea"
                         }, s.ToString())), t.Status, v => Session.SetStatus(t, v))),
                        (ToolIcon(VibeCatalog.ToolTodo), "To-do", LabUi.Button("Add a to-do", () => Session.ApplyToolOnce(VibeCatalog.ToolTodo, t), "A to-do on this thing, for later",
                                                                               icon: ToolIcon(VibeCatalog.ToolTodo)))
                    ]);
    }

    private bool IsUnder(VibeThing candidate, VibeThing ancestor)
    {
        for (var p = Session.Project.Find(candidate.Parent); p is not null; p = Session.Project.Find(p.Parent))
            if (p == ancestor)
                return true;

        return false;
    }

    private UIElement Context(VibeThing t)
    {
        var dice = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i <= 6; i++)
        {
            int face = i;
            dice.Children.Add(Die(VibeCatalog.Dice[i], t.Priority == i, () =>
                                                                        {
                                                                            Session.Edit(_ => t.Priority = face);
                                                                            Session.Cheer($"Priority {face}", 3, t);
                                                                            Rebuild();
                                                                        }, face == 0 ? "No priority" : $"Priority {face} of 6"));
        }

        return Form([
                        (ToolIcon(VibeCatalog.ToolDo), "Do", Memo(t.Do, v => Session.Edit(_ => t.Do = v))),
                        (ToolIcon(VibeCatalog.ToolDont), "Don't", Memo(t.Dont, v => Session.Edit(_ => t.Dont = v))),
                        (ToolIcon(VibeCatalog.ToolPriority), "Priority", dice),
                        (ToolIcon(VibeCatalog.ToolTodo), "To-do", Memo(t.Todo, v => Session.Edit(_ => t.Todo = v), 44)),
                        ("Folder17", "FS Path", PathRow(t)),
                        (ToolIcon(VibeCatalog.ToolTrack), "Track", LabUi.Check("On my favorites list", t.Tracked, on =>
                                                                                                                  {
                                                                                                                      Session.EditStructure(_ => t.Tracked = on);
                                                                                                                      Session.Cheer(on ? "Tracked" : "Untracked", 2, t);
                                                                                                                  })),
                        (ToolIcon(VibeCatalog.ToolTag), "Tags", LabUi.Field(Join(t.Tags), v => Session.Edit(_ => t.Tags = Split(v)), 140, "Comma separated"))
                    ]);
    }

    private UIElement PathRow(VibeThing t)
    {
        var row  = new DockPanel();
        var pick = LabUi.IconButton("TbOpen", () =>
                                              {
                                                  if (PickFiles($"The file of {t.Title}").FirstOrDefault() is { } file) Session.Edit(_ => t.FsPath = file);
                                                  Rebuild();
                                              }, "Pick the file");
        DockPanel.SetDock(pick, System.Windows.Controls.Dock.Right);
        row.Children.Add(pick);
        row.Children.Add(LabUi.Field(t.FsPath, v => Session.Edit(_ => t.FsPath = v.Trim().Length == 0 ? null : v.Trim()), 100, "Where it lives in the code"));
        return row;
    }

    private UIElement BuildTab(VibeThing t)
    {
        var llm   = Session.Project.Llm;
        var modes = new StackPanel();
        modes.Children.Add(LabUi.Check("Enable iteration", t.Iterate, on => Session.Edit(_ => t.Iterate = on), "Each run continues the model's last session for this thing"));
        modes.Children.Add(LabUi.Check("Two-way updates", t.TwoWay, on => Session.Edit(_ => t.TwoWay = on), "The model reports what exists in the code so the design can follow it"));
        var ast = Memo(t.Ast ?? "Nothing generated yet", _ => { }, 90);
        ast.IsReadOnly = true;
        return Form([
                        ("Icon034Repair", "Build mode", modes),
                        ("Icon025Library", "Libraries", LabUi.Field(Join(t.Libraries), v => Session.Edit(_ => t.Libraries = Split(v)), 140, "Packages to use, comma separated")),
                        ("Icon085Attachment", "Attach", Items(t.Attachments, () =>
                                                                             {
                                                                                 var files = PickFiles($"Attach to {t.Title}").ToList();
                                                                                 if (files.Count == 0) return;

                                                                                 Session.EditStructure(_ => t.Attachments.AddRange(files));
                                                                                 Session.Cheer($"Attached {files.Count}", 5 * files.Count, t);
                                                                             }, f => Session.EditStructure(_ => t.Attachments.Remove(f)))),
                        ("Icon010StickyNote", "Cues", Cues(t.Cues)),
                        ("Icon016Heirarchy", "AST", ast),
                        ("Icon009Customize", "Tools", LabUi.Label(llm.Tools.Count == 0 ? "Default MCP servers" : Join(llm.Tools), muted: true, wrap: true)),
                        ("Icon037Skill", "Skills", LabUi.Label(llm.Skills.Count == 0 ? "None specified" : Join(llm.Skills), muted: true, wrap: true)),
                        (ToolIcon(VibeCatalog.ToolReveal), "Spend", LabUi.Label(t.Runs == 0 ? "No runs yet" : $"{t.Runs} run(s) · {t.Tokens:N0} tokens · {t.Seconds:0.#} s · ${t.CostUsd:0.000}", muted: true))
                    ]);
    }

    private UIElement Feedback(VibeThing t)
    {
        var fix = new StackPanel();
        fix.Children.Add(Memo(t.Fix, v => Session.Edit(_ => t.Fix = v), 110));
        fix.Children.Add(LabUi.Bar(LabUi.Button("Paste screenshot or exception", () =>
                                                                                 {
                                                                                     Session.PasteFix(t);
                                                                                     Rebuild();
                                                                                 }, "From the clipboard", icon: "TbPaste"),
                                   LabUi.Button("Fixed", () =>
                                                         {
                                                             Session.Edit(_ => t.Fix = string.Empty);
                                                             Session.Cheer("Fixed!", 20, t, true);
                                                             Rebuild();
                                                         }, "The issue is gone", t.Fix.Length > 0, VibeCatalog.IconResolve)).Also(b => b.Margin = new Thickness(0)));
        var stars = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 1; i <= 5; i++)
        {
            int n = i;
            var star = new TextBlock { Text = i <= t.Rating ? "★" : "☆", FontSize = 22, Cursor = Cursors.Hand, Foreground = LabUi.Amber, Margin = new Thickness(0, 0, 2, 0), ToolTip = $"Rate the generated code {n} of 5" };
            star.MouseLeftButtonUp += (_, _) =>
                                      {
                                          Session.Edit(_ => t.Rating = t.Rating == n ? 0 : n);
                                          Session.Cheer(n >= 4 ? "Nice code!" : "Rated", 4, t, n == 5);
                                          Rebuild();
                                      };
            stars.Children.Add(star);
        }

        return Form([(ToolIcon(VibeCatalog.ToolFix), "Fix", fix), (VibeCatalog.IconMomentum, "Rate", stars)], 80);
    }

    /// <summary>A face of the priority die, lit when it is the thing's.</summary>
    private static Border Die(string face, bool on, Action click, string tip)
    {
        var text   = new TextBlock { Text = face, FontSize = 18, FontFamily = new FontFamily("Segoe UI Symbol"), HorizontalAlignment = HorizontalAlignment.Center };
        var border = new Border { Child = text, Width = 30, Height = 30, Margin = new Thickness(1), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(on ? 2 : 1), Cursor = Cursors.Hand, ToolTip = tip };
        if (on)
        {
            border.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");
            text.Foreground = Brushes.White;
        }
        else text.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Text");

        border.SetResourceReference(Border.BorderBrushProperty, on ? "Theme.Accent" : "Theme.Border");
        border.MouseLeftButtonUp += (_, _) => click();
        return border;
    }
}

/// <summary>The goals, how far along they are, and the project's cues (the goal cues among them count).</summary>
internal sealed class VibeGoalsInspector : VibePane
{
    private readonly Debouncer _later;

    public VibeGoalsInspector(VibeLabSession session) : base(session)
    {
        _later          =  new Debouncer(TimeSpan.FromMilliseconds(400), Rebuild);
        session.Loaded  += (_, _) => Rebuild();
        session.Changed += (_, _) => _later.Poke();
    }

    public override string Id => "goals";

    public override string Title => "Goals";

    public override string IconKey => VibeCatalog.IconGoals;

    public override LabPaneKind Kind => LabPaneKind.Entity;

    protected override void Build()
    {
        var goals = VibeGoals.Of(Session.Project);
        int met   = goals.Count(g => g.Met);

        var head = new DockPanel { Margin = new Thickness(6, 8, 6, 2) };
        var big  = VibeUi.Icon(VibeCatalog.IconGoals, 28);
        big.Margin = new Thickness(0, 0, 8, 0);
        head.Children.Add(big);
        var stack = new StackPanel();
        stack.Children.Add(LabUi.Label(goals.Count == 0 ? "No goals yet" : $"{met * 100 / goals.Count}% done · {met} of {goals.Count} goals met", bold: true).Also(l => l.FontSize = 14));
        stack.Children.Add(new ProgressBar { Height = 12, Minimum = 0, Maximum = Math.Max(1, goals.Count), Value = met, Margin = new Thickness(0, 4, 0, 0) });
        head.Children.Add(stack);
        Add(head);
        Add(Note("Goals are the bullet lines of the description (\"- ...\"), the goal cues (Let Do, Use Case, Phase, Requirement, limits, Important), each thing's Do lines, " +
                 "and one goal that every concrete (non-abstract) thing exists. A resolved thing meets its goals; tick the others, or let the model check the code."));

        Add(LabUi.Bar(LabUi.Button("Assess With Model", () => _ = Session.AssessGoalsAsync(), "Ask the model which goals the code meets now (it reads, it doesn't change files)",
                                   !Session.IsRunning, VibeCatalog.IconPrompt),
                      LabUi.Button("Add Goal…", () =>
                                                {
                                                    if (LabUi.Ask("Add Goal", "A goal (a requirement) of the app:") is { } text) Session.AddGoal(text);
                                                }, "A requirement cue of the project", icon: "Plus")));

        foreach (var group in goals.GroupBy(g => g.Source))
        {
            var thing = group.First().ThingId is { } id ? Session.Project.Find(id) : null;
            int done  = group.Count(g => g.Met);
            Add(Heading(thing is not null ? VibeCatalog.IconOf(thing) : group.First().IconKey, $"{(thing?.Title ?? group.Key)}  {done}/{group.Count()}"));
            foreach (var goal in group)
            {
                var row   = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 1, 6, 1) };
                var check = new CheckBox { IsChecked = goal.Met, IsEnabled = !goal.Auto, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
                check.Click += (_, _) => Session.SetGoalMet(goal, check.IsChecked == true);
                row.Children.Add(check);
                row.Children.Add(VibeUi.Icon(goal.IconKey, 14, thing is not null ? VibeColors.Of(thing) : null).Also(i => i.Margin = new Thickness(0, 0, 5, 0)));
                var text = LabUi.Label(goal.Text, muted: goal.Met, wrap: true);
                text.TextWrapping = TextWrapping.Wrap;
                if (goal.Met) text.TextDecorations = TextDecorations.Strikethrough;
                row.Children.Add(text);
                row.ToolTip = goal.Key == VibeGoals.ConcreteKey ? "Met when every thing that is not abstract is resolved (mark concepts and bases Abstract in the Thing pane)"
                              : goal.Auto ? "Met: the thing is resolved" : goal.ThingId is not null ? "Tick when the code does it" : "Tick when the app meets it";
                if (thing is not null) row.MouseLeftButtonUp += (_, _) => Session.Select(thing.Id);
                Add(row);
            }
        }

        Add(Heading("Icon010StickyNote", "Project Cues"));
        Add(Note("Typed cues the model reads with every run; goal cues count toward the progress above."));
        Add(Cues(Session.Project.Cues).Also(c => ((FrameworkElement)c).Margin = new Thickness(6, 0, 6, 6)));
    }
}

/// <summary>Measure and Reveal: the scope of the project in numbers, and where the time and tokens went.</summary>
internal sealed class VibeScopeInspector : VibePane
{
    private readonly Debouncer _later;

    public VibeScopeInspector(VibeLabSession session) : base(session)
    {
        _later          =  new Debouncer(TimeSpan.FromMilliseconds(400), Rebuild);
        session.Changed += (_, _) => _later.Poke();
    }

    public override string Id => "scope";

    public override string Title => "Measure";

    public override string IconKey => VibeCatalog.Tool(VibeCatalog.ToolMeasure).IconKey;

    public override int Lane => 1;

    public override bool VisibleByDefault => false;

    protected override void Build()
    {
        Add(Heading(VibeCatalog.Tool(VibeCatalog.ToolMeasure).IconKey, "Measure"));
        var measure = LabUi.Label(Session.Measure(), wrap: true);
        measure.Margin = new Thickness(8, 2, 8, 6);
        Add(measure);

        Add(Heading(VibeCatalog.Tool(VibeCatalog.ToolReveal).IconKey, "Reveal"));
        var    things = Session.Project.Things;
        double max    = Math.Max(1, things.Count == 0 ? 1 : things.Max(t => t.Tokens / 1000.0 + t.Seconds));
        var    none   = things.Where(t => t.Runs == 0).ToList();
        foreach (var t in things.Where(t => t.Runs > 0).OrderByDescending(t => t.Tokens / 1000.0 + t.Seconds))
        {
            double share = (t.Tokens / 1000.0 + t.Seconds) / max;
            var    row   = new Grid { Margin = new Thickness(8, 1, 8, 1), ToolTip = $"{t.Runs} run(s), {t.Tokens:N0} tokens, {t.Seconds:0.#} s, ${t.CostUsd:0.000}" };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(VibeUi.IconText(VibeCatalog.IconOf(t), t.Title, 14));
            var bar = new Border { Height = 12, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(3), Background = share > 0.66 ? LabUi.Red : share > 0.33 ? LabUi.Amber : LabUi.Blue };
            bar.Loaded += (_, _) => bar.Width = Math.Max(4, ((FrameworkElement)bar.Parent).ActualWidth * share);
            Grid.SetColumn(bar, 1);
            row.Children.Add(bar);
            Add(row);
        }

        if (none.Count > 0) Add(Note($"No spend yet on {none.Count} thing(s): {string.Join(", ", none.Take(12).Select(t => t.Name))}{(none.Count > 12 ? "…" : string.Empty)}"));
        Add(LabUi.Bar(LabUi.Button(Session.Reveal ? "Hide on Canvas" : "Reveal on Canvas", () => Session.UseTool(VibeCatalog.ToolReveal), "Color the things by their spend",
                                   icon: VibeCatalog.Tool(VibeCatalog.ToolReveal).IconKey)));
    }
}

/// <summary>The model's runs: what it is doing step by step (thinking, text, tools), the time, tokens and cost so far, and the full log.</summary>
internal sealed class VibeRunInspector : LabInspector
{
    private readonly VibeLabSession _session;
    private          TextBox?       _output;
    private          ListBox?       _steps;
    private          TextBlock?     _stats;
    private          Button?        _run;
    private          int            _shown;

    public VibeRunInspector(VibeLabSession session)
    {
        _session                =  session;
        session.LogChanged      += (_, _) => Update();
        session.ActivityChanged += (_, _) => UpdateActivity();
    }

    public override string Id => "run";

    public override string Title => "Run";

    public override string IconKey => VibeCatalog.IconRun;

    public override LabDock Dock => LabDock.Bottom;

    public override bool VisibleByDefault => false;

    protected override UIElement BuildView()
    {
        _output = LabUi.Output(true);
        _run = LabUi.Button("Run", () =>
                                   {
                                       if (_session.IsRunning) _session.StopRun();
                                       else _ = _session.RunAsync(_session.Selected);
                                   }, "Ask the model to advance the selected thing (or the project)", icon: VibeCatalog.IconRun);
        var bar = LabUi.Bar(_run,
                            LabUi.Button("Show Prompt", () => _session.Write("--- prompt ---\n" + _session.PromptFor(_session.Selected)), "What the model would be asked",
                                         icon: VibeCatalog.IconPrompt),
                            LabUi.Button("Copy Prompt", () => LabUi.Copy(_session.PromptFor(_session.Selected)), icon: "TbCopy"),
                            LabUi.Button("Clear", _session.ClearLog, icon: "Clear"));
        _stats = new TextBlock { Margin = new Thickness(8, 2, 8, 2), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        _stats.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Text");
        var stats = new DockPanel();
        stats.Children.Add(VibeUi.Icon(VibeActivity.IconTime, 16).Also(i =>
                                                                       {
                                                                           i.Margin = new Thickness(8, 0, 0, 0);
                                                                           DockPanel.SetDock(i, System.Windows.Controls.Dock.Left);
                                                                       }));
        stats.Children.Add(_stats);
        var top = new StackPanel();
        top.Children.Add(bar);
        top.Children.Add(stats);

        _steps = LabUi.List();
        VirtualizingPanel.SetIsVirtualizing(_steps, true);
        var tabs = new TabControl { Margin = new Thickness(4, 0, 4, 4) };
        tabs.Items.Add(new TabItem { Header = "Activity", Content = _steps });
        tabs.Items.Add(new TabItem { Header = "Log", Content = _output });
        Update();
        UpdateActivity();
        return LabUi.Layout(top, tabs);
    }

    private void Update()
    {
        if (_output is null) return;

        _output.Text = _session.Log;
        _output.ScrollToEnd();
        if (_run?.Content is StackPanel { Children.Count: > 0 } content && content.Children[^1] is TextBlock label) label.Text = _session.IsRunning ? "Stop" : "Run";
    }

    private void UpdateActivity()
    {
        if (_steps is null || _stats is null) return;

        _stats.Text = _session.RunStats is null ? "No run yet: Run asks the model to advance the selected thing" : $"{(_session.IsRunning ? "Running" : "Last run")}: {_session.RunWhat} · {_session.RunSummary()}";
        var steps = _session.Activity;
        if (steps.Count < _shown)
        {
            _steps.Items.Clear();
            _shown = 0;
        }

        for (; _shown < steps.Count; _shown++) _steps.Items.Add(Row(steps[_shown]));
        if (_steps.Items.Count > 0) _steps.ScrollIntoView(_steps.Items[^1]);
    }

    private static ListBoxItem Row(VibeActivity step)
    {
        var row = new DockPanel { Margin = new Thickness(2, 1, 2, 1) };
        var time = LabUi.Label(step.At.ToString("HH:mm:ss"), muted: true).Also(l =>
                                                                             {
                                                                                 l.FontSize          = 10;
                                                                                 l.Margin            = new Thickness(0, 0, 6, 0);
                                                                                 l.VerticalAlignment = VerticalAlignment.Top;
                                                                             });
        DockPanel.SetDock(time, System.Windows.Controls.Dock.Left);
        row.Children.Add(time);
        var icon = VibeUi.Icon(step.IconKey, 16);
        icon.Margin            = new Thickness(0, 0, 6, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        row.Children.Add(icon);
        bool thinking = step.Kind == VibeActivity.Thinking;
        string text   = step.Kind == VibeActivity.Said || thinking ? LabUi.Shorten(step.Text, 600) : step.Text;
        var    label  = LabUi.Label(text, muted: thinking, wrap: true);
        label.TextWrapping = TextWrapping.Wrap;
        if (thinking) label.FontStyle = FontStyles.Italic;
        if (step.Kind == VibeActivity.Tool) label.FontFamily = LabUi.Mono;
        if (step.Kind == VibeActivity.Error) label.Foreground = LabUi.Red;
        row.Children.Add(label);
        return new ListBoxItem { Content = row, ToolTip = step.Text.Length > 600 ? LabUi.Shorten(step.Text, 2000) : null };
    }
}
