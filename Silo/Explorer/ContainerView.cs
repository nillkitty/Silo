using System.ComponentModel;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Serilog;
using Silo.Commanding;
using Silo.Converters;
using Silo.Labs;

namespace Silo.Explorer;

/// <summary>How a <see cref="ContainerView" /> lays out its items: the four views of the result pane of the Microsoft Management Console.</summary>
public enum ContainerViewMode
{
    LargeIcons,
    SmallIcons,
    List,
    Detail
}

/// <summary>
///     The view of an Explorer container that has no view of its own, laid out like the result pane of the Microsoft Management
///     Console: what is in the container, as large icons, small icons, a list or (the default) a detail list with a Name and Type
///     column and one column per detail the items report, sortable by clicking a header. Double-click or Enter opens an item (a
///     container is navigated into, selecting it in the Explorer); Backspace goes up a level; the right-click menu is the item's own
///     Explorer menu; F5 reads the container again.
/// </summary>
public sealed class ContainerView : UserControl
{
    /// <summary>The most items listed; the rest are counted.</summary>
    private const int ItemLimit = 2000;

    /// <summary>The most detail columns; MMC snap-ins rarely show more.</summary>
    private const int DetailColumnLimit = 8;

    /// <summary>The view chosen last (for every container, this session), like MMC's View menu.</summary>
    private static ContainerViewMode _mode = ContainerViewMode.Detail;

    private readonly string                 _key;
    private readonly ListView               _list = new();
    private readonly GridView               _grid = new();
    private readonly List<string>           _columns = [];
    private readonly TextBlock              _empty;
    private readonly TextBlock              _status;
    private readonly TextBlock              _title;
    private readonly TextBlock              _kind;
    private readonly AppIcon                _icon = new() { Size = 32, VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox               _modePicker;
    private readonly Button                 _up;
    private          ExplorerNode           _node;
    private          List<ContainerRow>     _rows = [];
    private          int                    _detailsGeneration;
    private          string?                _sortBy;
    private          bool                   _sortDown;
    private          bool                   _hooked;

    /// <summary>Whether <paramref name="node" /> holds (or can hold) other nodes, so it gets this view rather than the details-only one.</summary>
    public static bool IsContainer(ExplorerNode node)
    {
        return node.Children.Any(c => !c.IsHidden) || node.LoadChildren is not null || node.Reload is not null || node.NewLocation is not null;
    }

    public ContainerView(ExplorerNode node)
    {
        _node = node;
        _key  = node.Key;

        // ---- header: the container's icon, name and kind, then the commands of the result pane
        _title = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _kind  = LabUi.Label(string.Empty, true);
        var names = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(_title);
        names.Children.Add(_kind);
        var heading = new DockPanel { Margin = new Thickness(12, 10, 12, 4) };
        DockPanel.SetDock(_icon, Dock.Left);
        heading.Children.Add(_icon);
        heading.Children.Add(names);

        _up = LabUi.Tool("Up", "ArrowUp", GoUp, "Go to the container above this one (Backspace)");
        _modePicker = new ComboBox
                      {
                          ItemsSource       = new[] { "Large Icons", "Small Icons", "List", "Detail" },
                          SelectedIndex     = (int)_mode,
                          MinWidth          = 110,
                          Margin            = new Thickness(6, 0, 0, 0),
                          VerticalAlignment = VerticalAlignment.Center,
                          ToolTip           = "How the items are laid out (as the View menu of the Microsoft Management Console has it)"
                      };
        _modePicker.SelectionChanged += (_, _) =>
                                        {
                                            _mode = (ContainerViewMode)Math.Max(0, _modePicker.SelectedIndex);
                                            ApplyMode();
                                        };
        var viewLabel = LabUi.Label("View:", true);
        viewLabel.Margin = new Thickness(12, 0, 0, 0);
        var bar = LabUi.Bar(_up, LabUi.Tool("Refresh", "Refresh", () => _ = RefreshAsync(), "Read what is in the container again (F5)"), viewLabel, _modePicker);

        var top = new StackPanel();
        top.Children.Add(heading);
        top.Children.Add(bar);

        // ---- the result pane
        _grid.AllowsColumnReorder = true;
        _list.BorderThickness     = new Thickness(0);
        _list.SelectionMode       = SelectionMode.Extended;
        _list.SetResourceReference(BackgroundProperty, "Theme.Background");
        _list.SetResourceReference(ForegroundProperty, "Theme.Text");
        _list.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnHeaderClick));
        _list.MouseDoubleClick += (_, e) =>
                                  {
                                      if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(_list, d) is ListViewItem { DataContext: ContainerRow row })
                                      {
                                          e.Handled = true;
                                          OpenItem(row);
                                      }
                                  };
        _list.KeyDown          += OnKey;
        _list.SelectionChanged += (_, _) => UpdateStatus();
        ContextCommands.Attach(_list);

        _empty = LabUi.Label("There are no items to show in this view.", true);
        _empty.Margin              = new Thickness(0, 24, 0, 0);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;

        var body = new Grid();
        body.Children.Add(_list);
        body.Children.Add(_empty);

        _status = LabUi.Label(string.Empty, true);
        _status.Margin = new Thickness(8, 3, 8, 3);
        var statusBar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = _status };
        statusBar.SetResourceReference(Border.BorderBrushProperty, "Theme.Border");

        var root = LabUi.Layout(top, body, statusBar);
        root.SetResourceReference(Panel.BackgroundProperty, "Theme.Background");
        Content = root;

        PreviewKeyDown += (_, e) =>
                          {
                              if (e.Key == Key.F5)
                              {
                                  e.Handled = true;
                                  _ = RefreshAsync();
                              }
                          };
        Loaded   += (_, _) => Hook(true);
        Unloaded += (_, _) => Hook(false);

        ApplyMode();
        Show(node);

        // a container whose contents are read on demand, never opened in the tree: read them now (the tree is rebuilt with them)
        if (node.LoadChildren is { } load && node.Children.All(c => c.Kind == "Placeholder"))
            _ = LoadAsync(load);
    }

    private static ExplorerView? Explorer => (Application.Current?.MainWindow as MainWindow)?.ExplorerControl;

    private void Hook(bool on)
    {
        if (Explorer is not { } explorer || on == _hooked) return;

        _hooked = on;
        if (on) explorer.Rebuilt += OnTreeRebuilt;
        else explorer.Rebuilt    -= OnTreeRebuilt;

        // the tree may have been rebuilt while the view was hidden
        if (on && explorer.FindNode(_key) is { } current && !ReferenceEquals(current, _node)) Show(current);
    }

    private void OnTreeRebuilt(object? sender, EventArgs e)
    {
        if (Explorer?.FindNode(_key) is { } current) Show(current);
    }

    private async Task LoadAsync(Func<Task> load)
    {
        try
        {
            _status.Text = "Reading...";
            await load();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Reading the contents of {Key} for its container view failed", _key);
            _status.Text = "The contents could not be read: " + ex.Message;
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            await _node.RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Refreshing {Key} failed", _key);
            App.Status("Could not refresh: " + ex.Message);
        }
    }

    // ---- what is shown ----------------------------------------------------------------------------------------------------

    private void Show(ExplorerNode node)
    {
        _node        = node;
        _title.Text  = node.Display;
        _kind.Text   = node.Kind;
        _icon.Icon   = node.Icon;
        _up.IsEnabled = node.Parent is not null;

        var keep = _list.SelectedItems.OfType<ContainerRow>().Select(r => r.Node.Key).ToHashSet(StringComparer.Ordinal);

        var children = node.Children.Where(c => !c.IsHidden && c.Kind != "Placeholder").ToList();
        _rows = children.Take(ItemLimit).Select(c => new ContainerRow(c, _columns)).ToList();
        _overflow = Math.Max(0, children.Count - ItemLimit);
        bool loading = node.Children.Any(c => c.Kind == "Placeholder");
        _empty.Text = loading ? "Reading..." : "There are no items to show in this view.";

        ApplySort();
        foreach (var row in _rows.Where(r => keep.Contains(r.Node.Key))) _list.SelectedItems.Add(row);
        UpdateStatus();
        ReadDetails();
    }

    private int _overflow;

    /// <summary>
    ///     Reads the items' details (their Properties rows) a few at a time, yielding to the UI between them so a big folder does not
    ///     freeze the window; each new detail name becomes a column (up to <see cref="DetailColumnLimit" />).
    /// </summary>
    private async void ReadDetails()
    {
        int generation = ++_detailsGeneration;
        var rows       = _rows;
        int n          = 0;
        foreach (var row in rows)
        {
            if (generation != _detailsGeneration) return;

            row.ReadDetails();
            foreach (string name in row.DetailNames)
                if (!_columns.Contains(name) && _columns.Count < DetailColumnLimit)
                {
                    _columns.Add(name);
                    AddDetailColumn(_columns.Count - 1);
                }

            row.Changed();
            if (++n % 25 == 0) await Dispatcher.Yield(DispatcherPriority.Background);
        }

        if (generation == _detailsGeneration && _sortBy is not null && _sortBy.StartsWith('#')) ApplySort();
    }

    private void BuildGridColumns()
    {
        _grid.Columns.Clear();
        _sortKeys.Clear();
        _grid.Columns.Add(Tagged(new GridViewColumn { Header = "Name", Width = 260, CellTemplate = NameTemplate(16, false) }, "Name"));
        _grid.Columns.Add(Tagged(new GridViewColumn { Header = "Type", Width = 130, DisplayMemberBinding = new Binding(nameof(ContainerRow.Kind)) }, "Type"));
        for (int i = 0; i < _columns.Count; i++) AddDetailColumn(i);
    }

    private void AddDetailColumn(int index)
    {
        _grid.Columns.Add(Tagged(new GridViewColumn { Header = _columns[index], Width = 140, DisplayMemberBinding = new Binding($"[{index}]") }, "#" + index));
    }

    /// <summary>What each column sorts by: "Name", "Type", or "#" and the detail column's number.</summary>
    private readonly Dictionary<GridViewColumn, string> _sortKeys = [];

    private GridViewColumn Tagged(GridViewColumn column, string sortKey)
    {
        _sortKeys[column] = sortKey;
        return column;
    }

    /// <summary>The icon and the name, side by side (small) or the name under the icon (large).</summary>
    private static DataTemplate NameTemplate(double size, bool stacked)
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, stacked ? Orientation.Vertical : Orientation.Horizontal);
        if (stacked)
        {
            panel.SetValue(WidthProperty, 88d);
            panel.SetValue(MarginProperty, new Thickness(4, 6, 4, 6));
        }

        var icon = new FrameworkElementFactory(typeof(AppIcon));
        icon.SetBinding(AppIcon.IconProperty, new Binding(nameof(ContainerRow.Icon)));
        icon.SetValue(AppIcon.SizeProperty, size);
        icon.SetValue(MarginProperty, stacked ? new Thickness(0, 0, 0, 4) : new Thickness(0, 0, 6, 0));
        icon.SetValue(HorizontalAlignmentProperty, stacked ? HorizontalAlignment.Center : HorizontalAlignment.Left);
        icon.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        panel.AppendChild(icon);

        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(ContainerRow.Name)));
        text.SetBinding(ToolTipProperty, new Binding(nameof(ContainerRow.Name)));
        text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        if (stacked)
        {
            text.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
            text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            text.SetValue(TextBlock.MaxHeightProperty, 34d);
        }
        else
        {
            text.SetValue(TextBlock.MaxWidthProperty, 240d);
        }

        panel.AppendChild(text);
        return new DataTemplate { VisualTree = panel };
    }

    private static ItemsPanelTemplate WrapPanelOf(Orientation orientation)
    {
        var wrap = new FrameworkElementFactory(typeof(WrapPanel));
        wrap.SetValue(WrapPanel.OrientationProperty, orientation);
        return new ItemsPanelTemplate(wrap);
    }

    private void ApplyMode()
    {
        switch (_mode)
        {
            case ContainerViewMode.Detail:
                BuildGridColumns();
                _list.ItemTemplate = null;
                _list.ClearValue(ItemsControl.ItemsPanelProperty);
                _list.View = _grid;
                ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Auto);
                ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Auto);
                break;

            case ContainerViewMode.LargeIcons:
            case ContainerViewMode.SmallIcons:
                _list.View         = null;
                _list.ItemTemplate = _mode == ContainerViewMode.LargeIcons ? NameTemplate(32, true) : NameTemplate(16, false);
                _list.ItemsPanel   = WrapPanelOf(Orientation.Horizontal);
                ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
                ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Auto);
                break;

            case ContainerViewMode.List:
                _list.View         = null;
                _list.ItemTemplate = NameTemplate(16, false);
                _list.ItemsPanel   = WrapPanelOf(Orientation.Vertical); // top to bottom, then the next column, as MMC's List view
                ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Auto);
                ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
                break;
        }
    }

    private void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: { } column } || !_sortKeys.TryGetValue(column, out var tag)) return;

        _sortDown = _sortBy == tag && !_sortDown;
        _sortBy   = tag;
        ApplySort();
    }

    /// <summary>The rows in the chosen order: the container's own order until a header is clicked; numbers (and sizes) by value.</summary>
    private void ApplySort()
    {
        IEnumerable<ContainerRow> rows = _rows;
        if (_sortBy is { } by)
        {
            Func<ContainerRow, string> text = by switch
                                              {
                                                  "Name" => r => r.Name,
                                                  "Type" => r => r.Kind,
                                                  _      => r => int.TryParse(by.AsSpan(1), out int i) ? r[i] : string.Empty
                                              };
            var comparer = Comparer<string>.Create(CompareNatural);
            rows = _sortDown ? rows.OrderByDescending(text, comparer) : rows.OrderBy(text, comparer);
        }

        var list = rows.ToList();
        _list.ItemsSource = list;
        _list.Visibility  = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = list.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Numbers (with an optional unit: "12 KB") by value, everything else as text, case ignored.</summary>
    private static int CompareNatural(string? a, string? b)
    {
        a ??= string.Empty;
        b ??= string.Empty;
        if (LeadingNumber(a) is { } x && LeadingNumber(b) is { } y && x != y) return x.CompareTo(y);
        return string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
    }

    private static double? LeadingNumber(string text)
    {
        int end = 0;
        while (end < text.Length && (char.IsDigit(text[end]) || text[end] is '.' or ',' or '-')) end++;
        if (end == 0) return null;

        if (!double.TryParse(text[..end].Replace(",", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) return null;

        string unit = text[end..].Trim().ToUpperInvariant();
        double scale = unit switch
                       {
                           "KB" or "K" => 1024d,
                           "MB" or "M" => 1024d * 1024,
                           "GB" or "G" => 1024d * 1024 * 1024,
                           "TB"        => 1024d * 1024 * 1024 * 1024,
                           _           => 1d
                       };
        return value * scale;
    }

    private void UpdateStatus()
    {
        int count    = _rows.Count + _overflow;
        string text  = count == 1 ? "1 item" : $"{count:N0} items";
        if (_overflow > 0) text += $" ({ItemLimit:N0} shown)";
        if (_list.SelectedItems.Count > 0) text += $"  ·  {_list.SelectedItems.Count:N0} selected";
        _status.Text = text;
    }

    // ---- acting on the items ----------------------------------------------------------------------------------------------

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when _list.SelectedItem is ContainerRow row:
                e.Handled = true;
                OpenItem(row);
                break;

            case Key.Back:
                e.Handled = true;
                GoUp();
                break;
        }
    }

    /// <summary>
    ///     What double-click does in MMC: a container is navigated into (selected in the Explorer, so its own view replaces this one);
    ///     anything else does what a double-click on it in the Explorer does (opens its view as a tab, or its default action).
    /// </summary>
    private void OpenItem(ContainerRow row)
    {
        var item = Explorer?.FindNode(row.Node.Key) ?? row.Node;
        try
        {
            if (IsContainer(item) || (item.Open is null && item.Activate is null))
            {
                if (Explorer?.SelectNode(item.Key) != true) item.Opener?.Invoke(false);
            }
            else if (item.Opener is { } open && item.DocKey is not null && item.Open is not null)
            {
                open(true);
            }
            else if (item.Activate is { } activate)
            {
                activate();
            }
            else
            {
                item.Opener?.Invoke(true);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Opening {Key} from its container view failed", item.Key);
            App.Status("Could not open it: " + ex.Message);
        }
    }

    private void GoUp()
    {
        if (_node.Parent is { } parent) Explorer?.SelectNode(parent.Key);
    }

    /// <summary>
    ///     One item of the container. It stands for its Explorer node (<see cref="IModelHolder" />), so its right-click menu is the
    ///     node's; detail values are reached by column number (<c>[2]</c>), the names being the view's shared column list.
    /// </summary>
    private sealed class ContainerRow(ExplorerNode node, List<string> columns) : IModelHolder, INotifyPropertyChanged
    {
        private Dictionary<string, string>? _details;

        public ExplorerNode Node => node;
        public string       Name => node.Display;
        public string       Kind => node.KindNote ?? node.Kind;
        public Geometry?    Icon => node.Icon;

        public object? Model => node;

        public string this[int index] => index < columns.Count && _details?.TryGetValue(columns[index], out var v) == true ? v : string.Empty;

        public IEnumerable<string> DetailNames => _details?.Keys ?? Enumerable.Empty<string>();

        public void ReadDetails()
        {
            if (_details is not null) return;

            _details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var (name, value) in node.Details?.Invoke() ?? [])
                {
                    string label = name.Trim();
                    if (label.Length == 0 || label.Equals("Name", StringComparison.OrdinalIgnoreCase) || label.Equals("Type", StringComparison.OrdinalIgnoreCase) ||
                        label.Equals("Kind", StringComparison.OrdinalIgnoreCase)) continue; // the Name and Type columns say these

                    // a value of several lines (a stack trace) shows its first line in a cell
                    string first = (value ?? string.Empty).Split('\n')[0].TrimEnd('\r');
                    _details.TryAdd(label, first);
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Reading the details of {Key} failed", node.Key);
            }
        }

        public void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
