using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace Silo.Labs.Schemas;

/// <summary>
///     The Schema Lab's left-hand pane: the draft's objects as a tree (by kind; a protocol's constructors under their types, its functions
///     under their namespaces), and its types as a diagram (each type with what is in it, arrows to the types it uses). Both follow the
///     draft as it changes, and selecting in either selects in the Lab.
/// </summary>
internal sealed class SchemaObjectsPane : DockPanel
{
    private const double NodeWidth = 168, NodeGap = 14, LineHeight = 14, MaxNodeLines = 6;
    private const int    MaxNodes  = 400;

    private readonly SchemaLabSession _session;
    private readonly TreeView         _tree    = new() { BorderThickness = new Thickness(0) };
    private readonly TextBox          _filter  = new() { Margin = new Thickness(4, 4, 4, 2), ToolTip = "Show only what has this in its name" };
    private readonly Canvas           _diagram = new();
    private readonly ScrollViewer     _diagramScroll;
    private readonly DispatcherTimer  _rebuild;
    private          bool             _selecting;

    public SchemaObjectsPane(SchemaLabSession session)
    {
        _session = session;
        this.SetResourceReference(BackgroundProperty, "Theme.Background");

        VirtualizingPanel.SetIsVirtualizing(_tree, true);
        VirtualizingPanel.SetVirtualizationMode(_tree, VirtualizationMode.Recycling);
        _tree.SelectedItemChanged += (_, _) =>
                                     {
                                         if (!_selecting && _tree.SelectedItem is TreeViewItem { Tag: SchemaConstruct c }) _session.Select(c);
                                     };
        _filter.TextChanged += (_, _) => Queue();

        var objects = new DockPanel();
        SetDock(_filter, Dock.Top);
        objects.Children.Add(_filter);
        objects.Children.Add(_tree);

        _diagramScroll = new ScrollViewer { Content = _diagram, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _diagramScroll.SizeChanged += (_, e) =>
                                      {
                                          if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 20) Queue();
                                      };

        var tabs = new TabControl { BorderThickness = new Thickness(0) };
        tabs.Items.Add(new TabItem { Header = "Objects", Content = objects });
        tabs.Items.Add(new TabItem { Header = "Types", Content = _diagramScroll });
        Children.Add(tabs);

        _rebuild = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => Rebuild(), Dispatcher);
        _rebuild.Stop();
        session.Changed          += (_, _) => Dispatcher.InvokeAsync(Queue);
        session.Loaded           += (_, _) => Dispatcher.InvokeAsync(Queue);
        session.SelectionChanged += (_, _) => Dispatcher.InvokeAsync(ShowSelection);
        Rebuild();
    }

    private void Queue()
    {
        _rebuild.Stop();
        _rebuild.Start();
    }

    private void Rebuild()
    {
        _rebuild.Stop();
        BuildTree();
        BuildDiagram();
    }

    // ---- the tree of objects ------------------------------------------------------------------------------------

    private bool Shown(SchemaConstruct c) => _filter.Text.Length == 0 || c.Name.Contains(_filter.Text.Trim(), StringComparison.OrdinalIgnoreCase);

    private void BuildTree()
    {
        var draft = _session.Draft;
        var expanded = _tree.Items.OfType<TreeViewItem>().Where(i => i.IsExpanded).Select(i => i.Header is FrameworkElement { Tag: string key } ? key : null).ToHashSet();
        bool firstTime = _tree.Items.Count == 0;
        _tree.Items.Clear();

        TreeViewItem Group(string key, string title, string icon, int count)
        {
            var item = new TreeViewItem { Header = Header(title, icon, count.ToString(), key), IsExpanded = expanded.Contains(key) || firstTime && count <= 30 };
            _tree.Items.Add(item);
            return item;
        }

        foreach (var kind in ConstructKinds.All.Where(k => k is not (ConstructKind.Constructor or ConstructKind.Function)))
        {
            var items = draft.Of(kind).Where(Shown).ToList();
            if (items.Count == 0) continue;

            var group = Group(kind.ToString(), kind.Plural(), kind.IconKey(), items.Count);
            foreach (var c in items.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)) group.Items.Add(Leaf(c, Detail(c)));
        }

        // a protocol's constructors, under the types they build
        var rules = ProtocolRules.Of(draft);
        var types = ProtocolHash.Types(draft).Where(t => t.Value.Any(Shown) || Matches(t.Key)).ToList();
        if (types.Count > 0)
        {
            var group = Group("types", "Types", "Layers", types.Count);
            foreach (var (type, ctors) in types.OrderBy(t => t.Key, StringComparer.Ordinal))
            {
                var node = new TreeViewItem { Header = Header(type, ConstructKind.Constructor.IconKey(), ctors.Count.ToString(), null), Tag = ctors[0] };
                foreach (var c in ctors.Where(c => Shown(c) || Matches(type))) node.Items.Add(Leaf(c, ProtocolHash.IdOf(c, rules) is { } id ? "#" + id.ToString("x8") : string.Empty));
                group.Items.Add(node);
            }
        }

        // and its functions, under their namespaces
        var functions = draft.Of(ConstructKind.Function).Where(Shown).ToList();
        if (functions.Count > 0)
        {
            var group = Group("functions", "Functions", ConstructKind.Function.IconKey(), functions.Count);
            foreach (var ns in functions.GroupBy(f => f.Name.Contains('.') ? f.Name[..f.Name.IndexOf('.')] : string.Empty).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var parent = group;
                if (ns.Key.Length > 0)
                {
                    parent = new TreeViewItem { Header = Header(ns.Key, "Folder17", ns.Count().ToString(), null) };
                    group.Items.Add(parent);
                }

                foreach (var f in ns.OrderBy(f => f.Name, StringComparer.Ordinal)) parent.Items.Add(Leaf(f, "→ " + f.Get("result", "?")));
            }
        }

        if (_tree.Items.Count == 0)
            _tree.Items.Add(new TreeViewItem { Header = LabUi.Label(draft.IsEmpty ? "The draft is empty: add something (+ Add)." : "Nothing has that in its name.", muted: true) });

        ShowSelection();
    }

    private bool Matches(string text) => _filter.Text.Length > 0 && text.Contains(_filter.Text.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string Detail(SchemaConstruct c) => c.Kind switch
                                                       {
                                                           ConstructKind.Class     => c.Members.Count + " attribute(s)",
                                                           ConstructKind.Attribute => c.Get("type", "String"),
                                                           ConstructKind.Enum      => c.Values.Count + " value(s)",
                                                           ConstructKind.Protocol  => c.Get("style", ProtocolRules.TlStyle),
                                                           _                       => string.Empty
                                                       };

    private static TreeViewItem Leaf(SchemaConstruct c, string detail) =>
        new() { Header = Header(c.Name, c.Kind.IconKey(), detail, null, SchemaColors.Of(c.Kind)), Tag = c };

    private static FrameworkElement Header(string text, string icon, string detail, string? key, Brush? mark = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Tag = key };
        if (LabUi.Icon(icon, 14) is { } glyph)
        {
            glyph.Margin = new Thickness(0, 0, 5, 0);
            row.Children.Add(glyph);
        }

        if (mark is not null) row.Children.Add(new Border { Width = 3, Height = 12, Background = mark, Margin = new Thickness(0, 0, 5, 0) });
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        if (detail.Length > 0)
        {
            var d = LabUi.Label("  " + detail, muted: true);
            d.FontSize = 11;
            row.Children.Add(d);
        }

        return row;
    }

    /// <summary>Selects (and shows) the selected construct in the tree, and marks its node in the diagram.</summary>
    private void ShowSelection()
    {
        if (_session.Selected is not { } selected) return;

        _selecting = true;
        try
        {
            foreach (var group in _tree.Items.OfType<TreeViewItem>())
                if (Find(group, selected) is { } item)
                {
                    group.IsExpanded = true;
                    if (item.Parent is TreeViewItem parent) parent.IsExpanded = true;
                    item.IsSelected = true;
                    item.BringIntoView();
                    break;
                }
        }
        finally
        {
            _selecting = false;
        }

        MarkDiagram();
    }

    private static TreeViewItem? Find(TreeViewItem item, SchemaConstruct c)
    {
        if (ReferenceEquals(item.Tag, c) && item.Items.Count == 0) return item;
        foreach (var child in item.Items.OfType<TreeViewItem>())
            if (Find(child, c) is { } found)
                return found;
        return null;
    }

    // ---- the type diagram ---------------------------------------------------------------------------------------

    private readonly Dictionary<string, Border> _boxes = new(StringComparer.OrdinalIgnoreCase);

    private void BuildDiagram()
    {
        _diagram.Children.Clear();
        _boxes.Clear();

        var graph = TypeGraph.Of(_session.Draft);
        if (graph.Nodes.Count == 0)
        {
            var empty = LabUi.Label("No types yet: a protocol's constructors, and a schema's classes and enums, are drawn here.", muted: true, wrap: true);
            empty.Width = 220;
            Canvas.SetLeft(empty, 10);
            Canvas.SetTop(empty, 10);
            _diagram.Children.Add(empty);
            _diagram.Width = 240;
            _diagram.Height = 80;
            return;
        }

        double width   = Math.Max(NodeWidth + NodeGap * 2, _diagramScroll.ActualWidth - 20);
        int    perRow  = Math.Max(1, (int)((width - NodeGap) / (NodeWidth + NodeGap)));
        double y       = NodeGap;
        var    centers = new Dictionary<string, (Point Top, Point Bottom)>(StringComparer.OrdinalIgnoreCase);
        int    drawn   = 0;

        foreach (var layer in graph.Layers())
        {
            for (int start = 0; start < layer.Count && drawn < MaxNodes; start += perRow)
            {
                double rowHeight = 0, x = NodeGap;
                foreach (var node in layer.Skip(start).Take(perRow))
                {
                    var box = Box(node);
                    box.Measure(new Size(NodeWidth, double.PositiveInfinity));
                    double h = box.DesiredSize.Height;
                    Canvas.SetLeft(box, x);
                    Canvas.SetTop(box, y);
                    _diagram.Children.Add(box);
                    _boxes[node.Key] = box;
                    centers[node.Key] = (new Point(x + NodeWidth / 2, y), new Point(x + NodeWidth / 2, y + h));
                    rowHeight = Math.Max(rowHeight, h);
                    x += NodeWidth + NodeGap;
                    drawn++;
                }

                y += rowHeight + NodeGap * 2.2;
            }
        }

        // the arrows, under the boxes
        foreach (var (from, to, kind) in graph.Edges)
        {
            if (!centers.TryGetValue(from, out var a) || !centers.TryGetValue(to, out var b)) continue;

            bool down = b.Top.Y > a.Bottom.Y;
            var start = down ? a.Bottom : a.Top;
            var end   = down ? b.Top : b.Bottom;
            var brush = kind switch { "inherits" or "includes" => LabUi.Blue, "returns" => SchemaColors.Of(ConstructKind.Function), _ => LabUi.Gray };
            var path  = new Path
                        {
                            Stroke           = brush,
                            StrokeThickness  = kind == "inherits" ? 1.5 : 1,
                            Opacity          = 0.75,
                            IsHitTestVisible = false,
                            Data             = Geometry.Parse(FormattableString.Invariant($"M {start.X},{start.Y} C {start.X},{(start.Y + end.Y) / 2} {end.X},{(start.Y + end.Y) / 2} {end.X},{end.Y}"))
                        };
            if (kind is "includes" or "returns") path.StrokeDashArray = [4, 3];
            _diagram.Children.Insert(0, path);

            double dir = down ? -1 : 1;
            _diagram.Children.Insert(0, new Polyline { Points = [new Point(end.X - 4, end.Y + 6 * dir), end, new Point(end.X + 4, end.Y + 6 * dir)], Stroke = brush, StrokeThickness = 1.2, IsHitTestVisible = false });
        }

        if (graph.Nodes.Count > drawn)
        {
            var more = LabUi.Label($"... and {graph.Nodes.Count - drawn} more types (filter the Objects tab to find them).", muted: true, wrap: true);
            more.Width = width - NodeGap * 2;
            Canvas.SetLeft(more, NodeGap);
            Canvas.SetTop(more, y);
            _diagram.Children.Add(more);
            y += 40;
        }

        _diagram.Width  = Math.Max(width, NodeGap * 2 + Math.Min(perRow, graph.Nodes.Count) * (NodeWidth + NodeGap));
        _diagram.Height = y + NodeGap;
        MarkDiagram();
    }

    private Border Box(TypeGraph.Node node)
    {
        var kind = node.Kind switch { "class" => ConstructKind.Class, "enum" => ConstructKind.Enum, "functions" => ConstructKind.Function, _ => ConstructKind.Constructor };
        var stack = new StackPanel();
        var title = LabUi.Label(node.Kind == "enum" ? node.Key[5..] : node.Kind == "functions" ? node.Key[3..] + (node.Key == "fn:(functions)" ? "" : ".*") : node.Key, bold: true);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        stack.Children.Add(title);
        foreach (string line in node.Lines.Take((int)MaxNodeLines))
        {
            var l = LabUi.Label(line, mono: true);
            l.FontSize = 10.5;
            l.Height = LineHeight;
            l.TextTrimming = TextTrimming.CharacterEllipsis;
            stack.Children.Add(l);
        }

        if (node.Lines.Count > MaxNodeLines)
        {
            var more = LabUi.Label($"+{node.Lines.Count - (int)MaxNodeLines} more", muted: true);
            more.FontSize = 10;
            stack.Children.Add(more);
        }

        var box = new Border
                  {
                      Width           = NodeWidth,
                      Padding         = new Thickness(6, 3, 6, 4),
                      CornerRadius    = new CornerRadius(4),
                      BorderThickness = new Thickness(1.5),
                      BorderBrush     = SchemaColors.Of(kind),
                      Child           = stack,
                      Cursor          = Cursors.Hand,
                      ToolTip         = $"{node.Kind} {node.Key}" + (node.Lines.Count > 0 ? "\n" + string.Join("\n", node.Lines.Take(30)) : string.Empty)
                  };
        box.SetResourceReference(Border.BackgroundProperty, "Theme.Surface");
        box.MouseLeftButtonDown += (_, e) =>
                                   {
                                       if (_session.Draft.FindRef(node.Select) is { } c) _session.Select(c);
                                       e.Handled = true;
                                   };
        return box;
    }

    /// <summary>Marks the type of what is selected (a constructor's type, a class, an enum) in the diagram.</summary>
    private void MarkDiagram()
    {
        var selected = _session.Selected;
        string? key = selected switch
                      {
                          { Kind: ConstructKind.Constructor } c => c.Get("result"),
                          { Kind: ConstructKind.Function } f   => "fn:" + (f.Name.Contains('.') ? f.Name[..f.Name.IndexOf('.')] : "(functions)"),
                          { Kind: ConstructKind.Class } k      => k.Name,
                          { Kind: ConstructKind.Enum } e       => "enum:" + e.Name,
                          _                                    => null
                      };
        foreach (var (k, box) in _boxes) box.BorderThickness = new Thickness(string.Equals(k, key, StringComparison.OrdinalIgnoreCase) ? 3 : 1.5);
        if (key is not null && _boxes.TryGetValue(key, out var marked)) marked.BringIntoView();
    }
}
