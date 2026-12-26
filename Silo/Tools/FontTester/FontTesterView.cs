using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using Serilog;
using Silo.Commanding;

namespace Silo.Tools.FontTester;

/// <summary>
///     The Font Tester: the installed fonts on the left (find by part of the name, tick the ones to compare, sort by name or by when they
///     were installed), the sample text drawn in every ticked font on the right. Right-click a font in either list to show its file in
///     Explorer or copy its name.
/// </summary>
public sealed class FontTesterView : Grid
{
    private const string DefaultSample = "The quick brown fox jumps over the lazy dog. 0123456789";

    private static readonly string[] SortChoices = ["Name", "Newest installed first", "Oldest installed first"];

    private readonly PreviewModel                    _model    = new();
    private readonly ObservableCollection<FontEntry> _shown    = [];
    private readonly DataGrid                        _grid     = new();
    private readonly ListBox                         _preview  = new();
    private readonly TextBox                         _find     = new() { VerticalContentAlignment = VerticalAlignment.Center };
    private readonly CheckBox                        _onlyTicked = new() { Content = "_Ticked only", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly ComboBox                        _sort     = new() { ItemsSource = SortChoices, SelectedIndex = 0, MinWidth = 170 };
    private readonly TextBlock                       _status   = new() { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75, Text = "Reading the installed fonts..." };
    private readonly TextBlock                       _empty    = new() { Text = "Tick fonts on the left to see the sample text in them.", Opacity = 0.6, Margin = new Thickness(12), TextWrapping = TextWrapping.Wrap };
    private          List<FontEntry>                 _all      = [];
    private          ICollectionView?                _view;

    public FontTesterView()
    {
        Margin = new Thickness(8);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380), MinWidth = 240 });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });

        var left = BuildFontList();
        SetColumn(left, 0);
        Children.Add(left);

        var splitter = new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        SetColumn(splitter, 1);
        Children.Add(splitter);

        var right = BuildPreview();
        SetColumn(right, 2);
        Children.Add(right);

        _ = LoadAsync();
    }

    // ---- the font list ----------------------------------------------------------------------------------------------

    private UIElement BuildFontList()
    {
        var panel = new DockPanel();

        var findRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var findLabel = new Label { Content = "_Find:", Target = _find, Padding = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(findLabel, Dock.Left);
        findRow.Children.Add(findLabel);
        findRow.Children.Add(_find);
        _find.ToolTip     =  "Shows the fonts whose name contains this text (several words: all of them)";
        _find.TextChanged += (_, _) => _view?.Refresh();
        DockPanel.SetDock(findRow, Dock.Top);
        panel.Children.Add(findRow);

        var optionRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        optionRow.Children.Add(_onlyTicked);
        DockPanel.SetDock(_onlyTicked, Dock.Left);
        var sortLabel = new Label { Content = "_Sort:", Target = _sort, Padding = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(sortLabel, Dock.Left);
        optionRow.Children.Add(sortLabel);
        optionRow.Children.Add(_sort);
        _onlyTicked.Click         += (_, _) => _view?.Refresh();
        _sort.SelectionChanged    += (_, _) => ApplySort();
        DockPanel.SetDock(optionRow, Dock.Top);
        panel.Children.Add(optionRow);

        var buttons = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var tickShown = new Button { Content = "Tick _All Shown", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
        var untick = new Button { Content = "_Untick All", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
        tickShown.Click += (_, _) => SetTicked(_view?.Cast<FontEntry>().ToList() ?? [], true);
        untick.Click    += (_, _) => SetTicked(_all, false);
        DockPanel.SetDock(tickShown, Dock.Left);
        DockPanel.SetDock(untick, Dock.Left);
        buttons.Children.Add(tickShown);
        buttons.Children.Add(untick);
        buttons.Children.Add(_status);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);

        _grid.AutoGenerateColumns      = false;
        _grid.IsReadOnly               = true;
        _grid.CanUserAddRows           = false;
        _grid.CanUserSortColumns       = true;
        _grid.HeadersVisibility        = DataGridHeadersVisibility.Column;
        _grid.GridLinesVisibility      = DataGridGridLinesVisibility.None;
        _grid.SelectionMode            = DataGridSelectionMode.Extended;
        _grid.EnableRowVirtualization  = true;
        _grid.Columns.Add(new DataGridTemplateColumn
                          {
                              Header         = "Show",
                              CellTemplate   = Template("""<CheckBox IsChecked="{Binding IsSelected, UpdateSourceTrigger=PropertyChanged}" HorizontalAlignment="Center" VerticalAlignment="Center" Focusable="False" />"""),
                              SortMemberPath = nameof(FontEntry.IsSelected),
                              Width          = DataGridLength.SizeToHeader
                          });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(FontEntry.Name)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn
                          {
                              Header         = "Installed",
                              Binding        = new Binding(nameof(FontEntry.InstalledText)),
                              SortMemberPath = nameof(FontEntry.Installed),
                              Width          = DataGridLength.SizeToCells
                          });
        _grid.RowStyle = new Style(typeof(DataGridRow)) { Setters = { new Setter(ToolTipProperty, new Binding(nameof(FontEntry.FilesText))) } };

        // Space ticks or unticks the highlighted rows (all the same way: ticked if any was not); a double-click toggles one
        _grid.PreviewKeyDown += (_, e) =>
                                {
                                    if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None) return;
                                    var rows = _grid.SelectedItems.OfType<FontEntry>().ToList();
                                    if (rows.Count == 0) return;
                                    SetTicked(rows, rows.Any(r => !r.IsSelected));
                                    e.Handled = true;
                                };
        _grid.MouseDoubleClick += (_, e) =>
                                  {
                                      if (EntryAt(e.OriginalSource) is { } entry) entry.IsSelected = !entry.IsSelected;
                                  };
        _grid.ContextMenu        =  new ContextMenu();
        _grid.ContextMenuOpening += (_, e) => FillMenu(_grid.ContextMenu, e);
        panel.Children.Add(_grid);
        return panel;
    }

    private void SetTicked(IReadOnlyList<FontEntry> entries, bool ticked)
    {
        foreach (var entry in entries) entry.IsSelected = ticked;
    }

    private bool Matches(object item)
    {
        if (item is not FontEntry entry) return false;
        if (_onlyTicked.IsChecked == true && !entry.IsSelected) return false;

        foreach (string word in _find.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (entry.Name.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) < 0)
                return false;

        return true;
    }

    private void ApplySort()
    {
        if (_view is null) return;

        using (_view.DeferRefresh())
        {
            _view.SortDescriptions.Clear();
            switch (_sort.SelectedIndex)
            {
                case 1:
                    _view.SortDescriptions.Add(new SortDescription(nameof(FontEntry.Installed), ListSortDirection.Descending));
                    break;
                case 2:
                    _view.SortDescriptions.Add(new SortDescription(nameof(FontEntry.Installed), ListSortDirection.Ascending));
                    break;
            }

            _view.SortDescriptions.Add(new SortDescription(nameof(FontEntry.Name), ListSortDirection.Ascending));
        }

        // the column headers show the sort too
        foreach (var column in _grid.Columns)
            column.SortDirection = column.SortMemberPath == nameof(FontEntry.Installed) && _sort.SelectedIndex > 0
                                       ? _sort.SelectedIndex == 1 ? ListSortDirection.Descending : ListSortDirection.Ascending
                                       : column.SortMemberPath == nameof(FontEntry.Name) && _sort.SelectedIndex == 0 ? ListSortDirection.Ascending : null;
    }

    private async Task LoadAsync()
    {
        try
        {
            _all = await Task.Run(FontCatalog.Load);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "The installed fonts could not be read");
            _status.Text = "The installed fonts could not be read: " + ex.Message;
            return;
        }

        foreach (var entry in _all)
            entry.PropertyChanged += (_, e) =>
                                     {
                                         if (e.PropertyName == nameof(FontEntry.IsSelected)) OnTicked((FontEntry)entry);
                                     };

        _grid.ItemsSource = _all;
        _view             = CollectionViewSource.GetDefaultView(_all);
        _view.Filter      = Matches;
        ApplySort();
        UpdateStatus();
        _find.Focus();
    }

    private void OnTicked(FontEntry entry)
    {
        if (entry.IsSelected && !_shown.Contains(entry)) _shown.Add(entry);
        else if (!entry.IsSelected) _shown.Remove(entry);

        _empty.Visibility = _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        _status.Text = $"{_shown.Count} of {_all.Count} ticked";
    }

    // ---- the preview ------------------------------------------------------------------------------------------------

    private UIElement BuildPreview()
    {
        var panel = new DockPanel { Margin = new Thickness(4, 0, 0, 0) };

        var sample = new TextBox
                     {
                         Text                          = DefaultSample,
                         AcceptsReturn                 = true,
                         TextWrapping                  = TextWrapping.Wrap,
                         MinHeight                     = 48,
                         MaxHeight                     = 120,
                         VerticalScrollBarVisibility   = ScrollBarVisibility.Auto,
                         ToolTip                       = "The text to show in every ticked font"
                     };
        sample.SetBinding(TextBox.TextProperty, new Binding(nameof(PreviewModel.SampleText)) { Source = _model, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        var sampleRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var sampleLabel = new Label { Content = "Sample _text:", Target = sample, Padding = new Thickness(0, 4, 6, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(sampleLabel, Dock.Left);
        sampleRow.Children.Add(sampleLabel);
        sampleRow.Children.Add(sample);
        DockPanel.SetDock(sampleRow, Dock.Top);
        panel.Children.Add(sampleRow);

        var size = new Slider { Minimum = 8, Maximum = 144, Width = 220, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
        size.SetBinding(RangeBase.ValueProperty, new Binding(nameof(PreviewModel.PreviewSize)) { Source = _model });
        var sizeText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), MinWidth = 40 };
        sizeText.SetBinding(TextBlock.TextProperty, new Binding(nameof(PreviewModel.PreviewSize)) { Source = _model, StringFormat = "{0:0} pt" });
        var sizeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        sizeRow.Children.Add(new Label { Content = "Si_ze:", Target = size, Padding = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        sizeRow.Children.Add(size);
        sizeRow.Children.Add(sizeText);
        DockPanel.SetDock(sizeRow, Dock.Top);
        panel.Children.Add(sizeRow);

        _preview.ItemsSource                   = _shown;
        _preview.DataContext                   = _model;
        _preview.HorizontalContentAlignment    = HorizontalAlignment.Stretch;
        _preview.SelectionMode                 = SelectionMode.Single;
        ScrollViewer.SetHorizontalScrollBarVisibility(_preview, ScrollBarVisibility.Disabled);
        ScrollViewer.SetCanContentScroll(_preview, false); // smooth scrolling: the items can be tall
        _preview.ItemTemplate = Template("""
                                         <StackPanel Margin="4,6,4,10">
                                           <TextBlock FontSize="11" Opacity="0.7">
                                             <Run Text="{Binding Name, Mode=OneWay}" FontWeight="SemiBold" />
                                             <Run Text="{Binding InstalledText, Mode=OneWay}" />
                                           </TextBlock>
                                           <TextBlock Text="{Binding DataContext.SampleText, RelativeSource={RelativeSource AncestorType=ListBox}}"
                                                      FontSize="{Binding DataContext.PreviewSize, RelativeSource={RelativeSource AncestorType=ListBox}}"
                                                      FontFamily="{Binding Family}" TextWrapping="Wrap" Margin="0,2,0,0" />
                                         </StackPanel>
                                         """);
        _preview.ContextMenu        =  new ContextMenu();
        _preview.ContextMenuOpening += (_, e) => FillMenu(_preview.ContextMenu, e);
        _preview.KeyDown += (_, e) =>
                            {
                                // Delete unticks the font under the cursor in the preview
                                if (e.Key == Key.Delete && _preview.SelectedItem is FontEntry entry)
                                {
                                    entry.IsSelected = false;
                                    e.Handled        = true;
                                }
                            };

        var previewHost = new Grid();
        previewHost.Children.Add(_preview);
        previewHost.Children.Add(_empty);
        _empty.IsHitTestVisible = false;
        panel.Children.Add(previewHost);
        return panel;
    }

    // ---- the context menu -------------------------------------------------------------------------------------------

    private static FontEntry? EntryAt(object source)
    {
        return (source as FrameworkElement)?.DataContext as FontEntry ?? ((source as FrameworkContentElement)?.DataContext as FontEntry);
    }

    private void FillMenu(ContextMenu menu, ContextMenuEventArgs e)
    {
        if (EntryAt(e.OriginalSource) is not { } entry)
        {
            e.Handled = true; // not on a font: no menu
            return;
        }

        menu.Items.Clear();

        if (entry.Files.Count <= 1)
        {
            var reveal = new MenuItem { Header = "_Reveal in Explorer", IsEnabled = entry.Files.Count == 1, ToolTip = entry.FilesText };
            if (entry.Files.Count == 1) reveal.Click += (_, _) => Reveal(entry.Files[0]);
            menu.Items.Add(reveal);
        }
        else
        {
            // a family spread over several files (Regular, Bold, Italic...): one entry per file
            var reveal = new MenuItem { Header = "_Reveal in Explorer" };
            foreach (string file in entry.Files)
            {
                var item = new MenuItem { Header = Path.GetFileName(file).Replace("_", "__"), ToolTip = file };
                item.Click += (_, _) => Reveal(file);
                reveal.Items.Add(item);
            }

            menu.Items.Add(reveal);
        }

        var copy = new MenuItem { Header = "_Copy Name" };
        copy.Click += (_, _) => Clipboard.SetText(entry.Name);
        menu.Items.Add(copy);

        menu.Items.Add(new Separator());
        var toggle = new MenuItem { Header = entry.IsSelected ? "_Untick" : "_Tick" };
        toggle.Click += (_, _) => entry.IsSelected = !entry.IsSelected;
        menu.Items.Add(toggle);
    }

    private static void Reveal(string file)
    {
        _ = new ShellExecutor().Reveal(file);
    }

    private static DataTemplate Template(string body)
    {
        return (DataTemplate)XamlReader.Parse("<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" + body + "</DataTemplate>");
    }

    /// <summary>What the preview items bind to: the sample text and its size.</summary>
    private sealed class PreviewModel : INotifyPropertyChanged
    {
        private string _sampleText = DefaultSample;
        private double _previewSize = 28;

        public string SampleText
        {
            get => _sampleText;
            set
            {
                if (_sampleText == value) return;
                _sampleText = value;
                OnPropertyChanged();
            }
        }

        public double PreviewSize
        {
            get => _previewSize;
            set
            {
                if (Math.Abs(_previewSize - value) < 0.01) return;
                _previewSize = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
