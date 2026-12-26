using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Serilog;
using Silo.Converters;
using Silo.Explorer;
using Silo.Labs;
using Silo.Model;
using Silo.Providers.Definitions;
using Silo.Toolbar;
using Silo.Ui.Documents;
using Typing;
using EnumFlags = Silo.DbModel.Meta.EnumFlags;
using EnumType = Silo.DbModel.Meta.EnumType;

namespace Silo.Typing;

/// <summary>
///     One value of the enum in <see cref="EnumEditorView" />: its label, value and note as typed, with what the view works out from them
///     (the value in hex, the bits it sets, what is wrong with it).
/// </summary>
public sealed class EnumEditRow : INotifyPropertyChanged
{
    private string  _name = string.Empty, _value = string.Empty, _description = string.Empty;
    private string? _problem;
    private string  _hex = string.Empty, _bits = string.Empty;

    /// <summary>The stored value's id; 0 for a value added in the editor.</summary>
    public int Id { get; set; }

    public string Name
    {
        get => _name;
        set => Set(ref _name, value ?? string.Empty);
    }

    public string Value
    {
        get => _value;
        set => Set(ref _value, value ?? string.Empty);
    }

    public string Description
    {
        get => _description;
        set => Set(ref _description, value ?? string.Empty);
    }

    /// <summary>What is wrong with the value (empty label, a value of the wrong kind, one used twice), or null.</summary>
    public string? Problem
    {
        get => _problem;
        internal set
        {
            if (Set(ref _problem, value)) OnChanged(nameof(ProblemIcon));
        }
    }

    public Geometry? ProblemIcon => _problem is null ? null : ToolbarIcons.Find("StateFailed");

    /// <summary>The value in hex, for a whole-number enum.</summary>
    public string Hex
    {
        get => _hex;
        internal set => Set(ref _hex, value);
    }

    /// <summary>The bits the value sets ("bit 3", "bits 0, 2"), for a bitmask.</summary>
    public string Bits
    {
        get => _bits;
        internal set => Set(ref _bits, value);
    }

    public bool IsBlank => string.IsNullOrWhiteSpace(Name) && string.IsNullOrWhiteSpace(Value) && string.IsNullOrWhiteSpace(Description);

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnChanged(name);
        return true;
    }

    private void OnChanged(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
///     The editor of one enum, in a document tab: what the New Enum dialog has (the name, what the values are, the description and the
///     flags, a grid of the values) and more -- every value is checked as it is typed (the problem shows on its row and in the list
///     below the grid), whole numbers show in hex and, for a bitmask, as the bits they set; values can be renumbered (in order, or as
///     bits), pasted in from text, copied out as C# or JSON, and tried out (type a value, a label or, for a bitmask, a number made of
///     several bits). Apply (Ctrl+S, which then saves the Silo as well) keeps the enum in the Silo; Revert puts back what is kept.
///     Selecting an enum's value in the Explorer selects its row here.
/// </summary>
public sealed class EnumEditorView : UserControl, IDocumentContent, IDocumentCloseGuard
{
    private readonly OpenSilo                          _silo;
    private readonly int                               _enumId;
    private readonly ObservableCollection<EnumEditRow> _rows = [];

    private readonly TextBox   _name        = new() { MinWidth = 220 };
    private readonly ComboBox  _type        = new() { MinWidth = 220 };
    private readonly TextBox   _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 44, MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly CheckBox  _bitmask     = new() { Content = "_Bitmask: values are bits that can be combined" };
    private readonly CheckBox  _known       = new() { Content = "_Only known values are kept; others are stripped on import" };
    private readonly CheckBox  _numbers     = new() { Content = "Always show the _number instead of the label" };
    private readonly DataGrid  _grid        = new();
    private readonly TextBlock _title       = new() { FontSize = 20, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _state       = new() { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ItemsControl _problems = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBox   _try         = new() { MinWidth = 220, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _tryResult   = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button    _apply;
    private readonly Button    _revert;

    private EnumRecord _saved;
    private bool       _dirty;
    private bool       _loading;
    private bool       _hooked;

    private static readonly Brush Red = LabUi.Red;

    /// <summary>The key of an enum's editor tab (the enum's node and its values' nodes in the Explorer share it).</summary>
    public static string DocKey(int enumId) => "enum:" + enumId;

    /// <summary>
    ///     Opens (or brings forward) the editor of the enum as a permanent tab; then selects the value <paramref name="valueId" />, or adds a
    ///     new value row when <paramref name="addValue" />.
    /// </summary>
    public static void Open(OpenSilo silo, int enumId, int? valueId = null, bool addValue = false)
    {
        if (Application.Current?.MainWindow is not MainWindow main) return;

        string title = silo.Data is IEnumStore store && store.GetEnum(enumId) is { } e ? e.Name : "Enum";
        main.Documents.Open(DocKey(enumId), title, () => new EnumEditorView(silo, enumId), pin: true);
        if (main.Documents.ContentOf(DocKey(enumId)) is EnumEditorView view)
            view.Dispatcher.BeginInvoke(new Action(() =>
                                                   {
                                                       if (addValue) view.AddValue();
                                                       else if (valueId is { } id) view.SelectValue(id);
                                                   }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <param name="silo">The Silo the enum is in.</param>
    /// <param name="enumId">The enum.</param>
    /// <param name="selectValueId">A value whose row is selected once the editor is showing (the Explorer node it was opened from).</param>
    public EnumEditorView(OpenSilo silo, int enumId, int? selectValueId = null)
    {
        _silo   = silo;
        _enumId = enumId;
        _saved  = Store?.GetEnum(enumId) ?? EnumRecord.Create("(deleted)");

        _type.ItemsSource       = Enum.GetValues<EnumType>().Select(t => new { Type = t, Text = DefinitionText.Describe(t) }).ToList();
        _type.SelectedValuePath = "Type";
        _type.DisplayMemberPath = "Text";

        _apply  = LabUi.Tool("Apply", "TbSave", () => Apply(), "Keep the enum in the Silo (Ctrl+S: and save the Silo)");
        _revert = LabUi.Tool("Revert", "Undo", Revert, "Put back the enum as the Silo has it");
        var bar = LabUi.Bar(_apply, _revert, Separator(),
                            LabUi.Tool("Add value", "Plus", AddValue, "Add a value, with the next value suggested (Insert)"),
                            LabUi.Tool("Duplicate", "TbCopy", Duplicate, "Add a copy of the selected values (Ctrl+D)"),
                            LabUi.Tool("Remove", "TbDelete", RemoveSelected, "Remove the selected values (Delete)"),
                            Separator(),
                            LabUi.Tool("Renumber", "Sequence", Renumber, "Give the values new numbers in the order shown: 0, 1, 2... (for a bitmask: 1, 2, 4...; a value of 0 stays 0)"),
                            LabUi.Tool("Paste values", "TbPaste", PasteValues, "Add values from text on the clipboard: one per line, \"Label\", \"Label = 5\" or Label, value and note separated by tabs"),
                            CopyMenu(),
                            Separator(),
                            LabUi.Tool("Delete enum...", "TbDelete", DeleteEnum, "Delete this enum and all its values from the Silo"));

        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var glyph   = LabUi.Icon("Enum", 22);
        if (glyph is not null)
        {
            glyph.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(glyph, Dock.Left);
            heading.Children.Add(glyph);
        }

        DockPanel.SetDock(_title, Dock.Left);
        heading.Children.Add(_title);
        heading.Children.Add(_state);

        // ---- the enum itself
        var form = new Grid { Margin = new Thickness(0, 6, 0, 4) };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 640 });
        AddField(form, 0, "_Name",        _name, "Other parts of the Silo refer to this enum as enum:Name, so renaming it breaks those references.");
        AddField(form, 1, "_Values are",  _type, null);
        AddField(form, 2, "_Description", _description, null);
        var flags = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var box in new[] { _bitmask, _known, _numbers })
        {
            box.Margin = new Thickness(0, 0, 0, 3);
            box.SetResourceReference(ForegroundProperty, "Theme.Text");
            flags.Children.Add(box);
        }

        AddField(form, 3, "Flags", flags, null);

        // ---- the values
        BuildGrid();
        var valuesTitle = new TextBlock { Text = "Known values", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 4) };

        // ---- try it
        _try.ToolTip = "A value, a label or (for a bitmask) a number made of several bits: says what the enum makes of it";
        _try.TextChanged += (_, _) => UpdateTry();
        var tryRow = new DockPanel();
        var tryLabel = LabUi.Label("Try a value or label:", true);
        tryLabel.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(tryLabel, Dock.Left);
        tryRow.Children.Add(tryLabel);
        tryRow.Children.Add(_try);
        var tryBox = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        tryBox.Children.Add(tryRow);
        tryBox.Children.Add(_tryResult);

        var bottom = new StackPanel();
        bottom.Children.Add(_problems);
        bottom.Children.Add(tryBox);

        var values = new DockPanel();
        DockPanel.SetDock(valuesTitle, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        values.Children.Add(valuesTitle);
        values.Children.Add(bottom);
        values.Children.Add(_grid);

        var top = new StackPanel();
        top.Children.Add(heading);
        top.Children.Add(form);

        var page = new DockPanel { Margin = new Thickness(16, 10, 16, 12) };
        DockPanel.SetDock(top, Dock.Top);
        page.Children.Add(top);
        page.Children.Add(values);

        var root = LabUi.Layout(bar, page);
        root.SetResourceReference(Panel.BackgroundProperty, "Theme.Background");
        Content = root;

        // ---- every change marks the editor changed and is checked at once
        _name.TextChanged        += (_, _) => Changed();
        _description.TextChanged += (_, _) => Changed();
        _type.SelectionChanged   += (_, _) =>
                                    {
                                        ApplyType();
                                        Changed();
                                    };
        foreach (var box in new[] { _bitmask, _known, _numbers })
        {
            box.Checked   += (_, _) => Changed();
            box.Unchecked += (_, _) => Changed();
        }

        _rows.CollectionChanged += OnRowsChanged;

        PreviewKeyDown += OnKey;
        Loaded         += (_, _) =>
                          {
                              Hook(true);
                              if (selectValueId is { } first)
                              {
                                  SelectValue(first);
                                  selectValueId = null;
                              }
                          };
        Unloaded       += (_, _) => Hook(false);

        Load(_saved);
    }

    private IEnumStore? Store => _silo.Data as IEnumStore;

    private bool IsWritable => _silo.IsWritable && Store is not null;

    private EnumType SelectedType => _type.SelectedValue is EnumType t ? t : EnumType.Integral;

    private bool IsBitmask => _bitmask.IsChecked == true && EnumRules.SupportsBitmask(SelectedType);

    private static UIElement Separator()
    {
        var line = new Border { Width = 1, Margin = new Thickness(6, 3, 6, 3) };
        line.SetResourceReference(Border.BackgroundProperty, "Theme.Border");
        return line;
    }

    private static void AddField(Grid grid, int row, string label, FrameworkElement field, string? hint)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var text = new Label { Content = label, Target = field, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(0, 3, 14, 0) };
        text.SetResourceReference(ForegroundProperty, "Theme.TextMuted");
        Grid.SetRow(text, row);

        field.Margin = new Thickness(0, 0, 0, 8);
        if (hint is not null) field.ToolTip = hint;
        Grid.SetRow(field, row);
        Grid.SetColumn(field, 1);

        grid.Children.Add(text);
        grid.Children.Add(field);
    }

    private void BuildGrid()
    {
        _grid.AutoGenerateColumns = false;
        _grid.CanUserAddRows      = true;
        _grid.CanUserDeleteRows   = false; // Delete removes through RemoveSelected, so the change is tracked
        _grid.CanUserResizeRows   = false;
        _grid.CanUserSortColumns  = true;
        _grid.HeadersVisibility   = DataGridHeadersVisibility.Column;
        _grid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
        _grid.SelectionMode       = DataGridSelectionMode.Extended;
        _grid.ItemsSource         = _rows;
        _grid.MinHeight           = 140;

        // the problem of the row, as a red mark with the reason in its tool tip
        var mark = new FrameworkElementFactory(typeof(AppIcon));
        mark.SetBinding(AppIcon.IconProperty, new Binding(nameof(EnumEditRow.ProblemIcon)));
        mark.SetBinding(ToolTipProperty, new Binding(nameof(EnumEditRow.Problem)));
        mark.SetValue(AppIcon.SizeProperty, 14d);
        mark.SetValue(ForegroundProperty, Red);
        mark.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        _grid.Columns.Add(new DataGridTemplateColumn { Width = 26, CanUserSort = false, IsReadOnly = true, CellTemplate = new DataTemplate { VisualTree = mark } });

        _grid.Columns.Add(Edit("Label", nameof(EnumEditRow.Name), 200));
        _grid.Columns.Add(Edit("Value", nameof(EnumEditRow.Value), 150));
        _grid.Columns.Add(Shown("Hex", nameof(EnumEditRow.Hex), 110));
        _grid.Columns.Add(Shown("Bits", nameof(EnumEditRow.Bits), 110));
        var note = Edit("Note", nameof(EnumEditRow.Description), 200);
        note.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        _grid.Columns.Add(note);

        _grid.InitializingNewItem += (_, e) =>
                                     {
                                         if (e.NewItem is EnumEditRow row) row.Value = EnumRules.SuggestNextValue(Draft());
                                     };
    }

    private static DataGridTextColumn Edit(string header, string property, double width) =>
        new() { Header = header, Width = width, SortMemberPath = property, Binding = new Binding(property) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged } };

    private static DataGridTextColumn Shown(string header, string property, double width)
    {
        var column = new DataGridTextColumn { Header = header, Width = width, IsReadOnly = true, SortMemberPath = property, Binding = new Binding(property) { Mode = BindingMode.OneWay } };
        var style  = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Theme.TextMuted")));
        style.Setters.Add(new Setter(TextBlock.FontFamilyProperty, LabUi.Mono));
        column.ElementStyle = style;
        return column;
    }

    private UIElement CopyMenu()
    {
        var button = LabUi.Tool("Copy as", "TbCopy", () => { }, "Copy the enum as code or data");
        var menu   = new ContextMenu();
        void Item(string header, Func<EnumRecord, string> make)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) =>
                          {
                              LabUi.Copy(make(EnumRules.Normalize(Draft())));
                              App.Status($"Copied the enum as {header.Replace("_", string.Empty)}");
                          };
            menu.Items.Add(item);
        }

        Item("_C# enum", EnumCode.CSharp);
        Item("_TypeScript enum", EnumCode.TypeScript);
        Item("_JSON", EnumCode.Json);
        Item("Ta_ble (tab-separated)", EnumCode.Table);
        button.ContextMenu = menu;
        button.Click += (_, _) =>
                        {
                            menu.PlacementTarget = button;
                            menu.IsOpen          = true;
                        };
        return button;
    }

    // ---- loading and keeping up --------------------------------------------------------------------------------------------

    private void Load(EnumRecord e)
    {
        _loading = true;
        try
        {
            _saved              = e;
            _name.Text          = e.Name;
            _description.Text   = e.Description ?? string.Empty;
            _type.SelectedValue = e.Type;
            _bitmask.IsChecked  = (e.Flags & EnumFlags.Bitmask) != 0;
            _known.IsChecked    = (e.Flags & EnumFlags.KnownValuesOnly) != 0;
            _numbers.IsChecked  = (e.Flags & EnumFlags.DontUseName) != 0;

            _rows.Clear();
            foreach (var v in e.Values) _rows.Add(new EnumEditRow { Id = v.Id, Name = v.Name, Value = v.Value ?? string.Empty, Description = v.Description ?? string.Empty });
            ApplyType();
        }
        finally
        {
            _loading = false;
        }

        _dirty = false;
        Check();
        UpdateState();
        TitleChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Hook(bool on)
    {
        if (on == _hooked) return;

        _hooked = on;
        var explorer = (Application.Current?.MainWindow as MainWindow)?.ExplorerControl;
        if (on)
        {
            DefinitionEvents.Changed += OnDefinitionsChanged;
            if (explorer is not null) explorer.NodeSelected += OnExplorerSelected;
            OnDefinitionsChanged(null, EventArgs.Empty); // it may have changed while the tab was hidden
        }
        else
        {
            DefinitionEvents.Changed -= OnDefinitionsChanged;
            if (explorer is not null) explorer.NodeSelected -= OnExplorerSelected;
        }
    }

    /// <summary>The enum was changed elsewhere (or deleted): an editor with no changes of its own shows it as it is now.</summary>
    private void OnDefinitionsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
                                          {
                                              EnumRecord? now;
                                              try
                                              {
                                                  now = Store?.GetEnum(_enumId);
                                              }
                                              catch (Exception ex)
                                              {
                                                  Log.Warning(ex, "Reading enum {Id} for its editor failed", _enumId);
                                                  return;
                                              }

                                              if (now is null)
                                              {
                                                  // deleted: the tab goes (an editor with changes keeps them, so they can be copied out)
                                                  if (!_dirty && Application.Current?.MainWindow is MainWindow main) main.Documents.Close(DocKey(_enumId));
                                                  else _state.Text = "This enum is no longer in the Silo.";
                                                  return;
                                              }

                                              if (!_dirty && DefinitionText.Stamp(now) != DefinitionText.Stamp(_saved)) Load(now);
                                          }), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>A value of this enum selected in the Explorer selects its row.</summary>
    private void OnExplorerSelected(object? sender, ExplorerNode? node)
    {
        string prefix = $"types/enums/{_enumId}/";
        if (node?.Key is { } key && key.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(key[prefix.Length..], out int valueId))
            SelectValue(valueId);
    }

    public void SelectValue(int valueId)
    {
        if (_rows.FirstOrDefault(r => r.Id == valueId) is not { } row) return;

        _grid.SelectedItem = row;
        _grid.ScrollIntoView(row);
    }

    // ---- changes --------------------------------------------------------------------------------------------------------

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var row in e.OldItems?.OfType<EnumEditRow>() ?? []) row.PropertyChanged -= OnRowChanged;
        foreach (var row in e.NewItems?.OfType<EnumEditRow>() ?? []) row.PropertyChanged += OnRowChanged;
        if (e.Action == NotifyCollectionChangedAction.Reset)
            foreach (var row in _rows)
            {
                row.PropertyChanged -= OnRowChanged;
                row.PropertyChanged += OnRowChanged;
            }

        Changed();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        // what the view works out itself is not a change
        if (e.PropertyName is nameof(EnumEditRow.Name) or nameof(EnumEditRow.Value) or nameof(EnumEditRow.Description)) Changed();
    }

    private void Changed()
    {
        if (_loading) return;

        if (!_dirty)
        {
            _dirty = true;
            PinRequested?.Invoke(this, EventArgs.Empty); // a preview tab that is edited stays
        }

        TitleChanged?.Invoke(this, EventArgs.Empty); // the tab shows the name as typed, and * for changes

        Check();
        UpdateState();
    }

    /// <summary>Only integral and byte enums can be bitmasks; the hex column is for whole numbers, the bits column for bitmasks.</summary>
    private void ApplyType()
    {
        bool supported = EnumRules.SupportsBitmask(SelectedType);
        _bitmask.IsEnabled = supported && IsWritable;
        if (!supported && !_loading) _bitmask.IsChecked = false;

        _grid.Columns[3].Visibility = SelectedType is EnumType.Integral or EnumType.Byte or EnumType.Signed ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Checks the whole enum and each value, marking the rows and listing what is wrong; works out each value's hex and bits.</summary>
    private void Check()
    {
        var type  = SelectedType;
        var names = _rows.Where(r => !r.IsBlank).GroupBy(r => r.Name.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key)
                         .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var canonical = new Dictionary<EnumEditRow, string>();
        foreach (var row in _rows.Where(r => !r.IsBlank))
            if (EnumRules.TryNormalizeValue(type, row.Value, out string c, out _))
                canonical[row] = c;
        var twice = canonical.GroupBy(p => p.Value).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();

        _grid.Columns[4].Visibility = IsBitmask ? Visibility.Visible : Visibility.Collapsed; // the bits column, for a bitmask
        foreach (var row in _rows)
        {
            if (row.IsBlank)
            {
                row.Problem = null;
                row.Hex     = row.Bits = string.Empty;
                continue;
            }

            string? problem = null;
            if (row.Name.Trim().Length == 0) problem = "The value has no label.";
            else if (names.Contains(row.Name.Trim())) problem = $"The label \"{row.Name.Trim()}\" is used by more than one value.";

            if (!EnumRules.TryNormalizeValue(type, row.Value, out string value, out string? error)) problem ??= error;
            else if (twice.Contains(value)) problem ??= $"The value {value} is given to more than one label.";

            row.Problem = problem;
            row.Hex     = HexOf(type, canonical.GetValueOrDefault(row));
            row.Bits    = IsBitmask ? BitsOf(canonical.GetValueOrDefault(row)) : string.Empty;
        }

        IReadOnlyList<string> problems;
        try
        {
            var others = Store?.GetEnums().Where(e => e.Id != _enumId).Select(e => e.Name) ?? [];
            problems = EnumRules.Validate(Draft(), others);
        }
        catch (Exception ex)
        {
            problems = ["The enum could not be checked: " + ex.Message];
        }

        _problems.Items.Clear();
        foreach (string p in problems)
            _problems.Items.Add(new TextBlock { Text = "• " + p, Foreground = Red, TextWrapping = TextWrapping.Wrap });

        _apply.IsEnabled = IsWritable && _dirty && problems.Count == 0;
        UpdateTry();
    }

    private static string HexOf(EnumType type, string? canonical)
    {
        if (canonical is null) return string.Empty;

        return type switch
               {
                   EnumType.Integral or EnumType.Byte when ulong.TryParse(canonical, NumberStyles.None, CultureInfo.InvariantCulture, out ulong u) => "0x" + u.ToString(type == EnumType.Byte ? "X2" : "X", CultureInfo.InvariantCulture),
                   EnumType.Signed when long.TryParse(canonical, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l) => l < 0 ? "-0x" + (-(BigInteger)l).ToString("X", CultureInfo.InvariantCulture).TrimStart('0') : "0x" + l.ToString("X", CultureInfo.InvariantCulture),
                   _ => string.Empty
               };
    }

    private static string BitsOf(string? canonical)
    {
        if (canonical is null || !ulong.TryParse(canonical, NumberStyles.None, CultureInfo.InvariantCulture, out ulong u)) return string.Empty;
        if (u == 0) return "none";

        var bits = Enumerable.Range(0, 64).Where(b => (u & (1UL << b)) != 0).ToList();
        return bits.Count == 1 ? "bit " + bits[0] : "bits " + string.Join(", ", bits);
    }

    private void UpdateState()
    {
        _title.Text   = string.IsNullOrWhiteSpace(_name.Text) ? "(unnamed enum)" : _name.Text.Trim();
        _revert.IsEnabled = _dirty;
        if (!IsWritable)
        {
            _state.Text       = "Read-only: this Silo cannot be changed.";
            _state.Foreground = LabUi.Gray;
        }
        else if (_dirty)
        {
            _state.Text       = "Changed (not applied yet)";
            _state.Foreground = Red;
        }
        else
        {
            _state.Text = $"enum:{_saved.Name}  ·  {_saved.Values.Count} value(s)";
            _state.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");
        }

        _grid.IsReadOnly = !IsWritable;
    }

    /// <summary>The enum as the editor shows it now (not yet checked).</summary>
    private EnumRecord Draft()
    {
        var flags = EnumFlags.None;
        if (_bitmask.IsChecked == true) flags |= EnumFlags.Bitmask;
        if (_known.IsChecked == true) flags |= EnumFlags.KnownValuesOnly;
        if (_numbers.IsChecked == true) flags |= EnumFlags.DontUseName;

        var values = _rows.Where(r => !r.IsBlank)
                          .Select(r => new EnumValueRecord(r.Id, r.Name.Trim(), r.Value, string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim()))
                          .ToList();
        return new EnumRecord(_enumId, _name.Text.Trim(), string.IsNullOrWhiteSpace(_description.Text) ? null : _description.Text.Trim(), SelectedType, flags, values);
    }

    // ---- commands -------------------------------------------------------------------------------------------------------

    private void OnKey(object sender, KeyEventArgs e)
    {
        bool inGridEdit = _grid.IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBox;
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            // the enum is applied, then the window's Ctrl+S saves the Silo (unless the enum cannot be kept: it says why, and nothing is saved)
            if (_dirty && !Apply()) e.Handled = true;
        }
        else if (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.None && !inGridEdit)
        {
            e.Handled = true;
            AddValue();
        }
        else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None && _grid.IsKeyboardFocusWithin && !inGridEdit)
        {
            e.Handled = true;
            RemoveSelected();
        }
        else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control && _grid.IsKeyboardFocusWithin && !inGridEdit)
        {
            e.Handled = true;
            Duplicate();
        }
    }

    /// <summary>Keeps the enum in the Silo. False (with the reason shown) when it cannot be kept.</summary>
    private bool Apply()
    {
        if (!IsWritable || Store is not { } store) return false;

        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);

        var draft    = Draft();
        var problems = EnumRules.Validate(draft, store.GetEnums().Where(e => e.Id != _enumId).Select(e => e.Name));
        if (problems.Count > 0)
        {
            Check();
            App.Status("The enum cannot be kept yet: " + problems[0]);
            return false;
        }

        try
        {
            var saved = store.SaveEnum(draft);
            Load(saved);
            DefinitionEvents.RaiseChanged();
            if (Application.Current?.MainWindow is MainWindow main) main.Documents.Rename(DocKey(_enumId), saved.Name);
            App.Status($"Kept the enum {saved.Name} ({saved.Values.Count} value(s)) in the Silo");
            return true;
        }
        catch (DefinitionException ex)
        {
            App.Alert(ex.Message, "Enum");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Saving enum {Id} failed", _enumId);
            App.Alert("The enum could not be kept: " + ex.Message, "Enum");
        }

        return false;
    }

    private void Revert()
    {
        if (Store?.GetEnum(_enumId) is { } now) Load(now);
        else Load(_saved);
    }

    public void AddValue()
    {
        if (!IsWritable) return;

        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        var row = new EnumEditRow { Value = EnumRules.SuggestNextValue(Draft()) };
        _rows.Add(row);
        _grid.SelectedItem = row;
        _grid.ScrollIntoView(row);
        _grid.CurrentCell = new DataGridCellInfo(row, _grid.Columns[1]);
        _grid.Focus();
        _grid.BeginEdit();
    }

    private void Duplicate()
    {
        if (!IsWritable) return;

        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        foreach (var source in _grid.SelectedItems.OfType<EnumEditRow>().ToList())
        {
            var draft = Draft();
            _rows.Add(new EnumEditRow { Name = UniqueLabel(source.Name + " copy"), Value = EnumRules.SuggestNextValue(draft), Description = source.Description });
        }
    }

    private string UniqueLabel(string wanted)
    {
        string label = wanted;
        for (int n = 2; _rows.Any(r => string.Equals(r.Name.Trim(), label, StringComparison.OrdinalIgnoreCase)); n++) label = $"{wanted} {n}";
        return label;
    }

    private void RemoveSelected()
    {
        if (!IsWritable) return;

        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        foreach (var row in _grid.SelectedItems.OfType<EnumEditRow>().ToList()) _rows.Remove(row);
    }

    /// <summary>New numbers, in the order the grid shows the values: 0, 1, 2... (a signed or float enum starts from its first value), or bits for a bitmask.</summary>
    private void Renumber()
    {
        if (!IsWritable) return;

        var type = SelectedType;
        if (type is EnumType.String or EnumType.Bool or EnumType.Guid)
        {
            App.Status($"A {type} enum has no numbers to renumber");
            return;
        }

        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        var shown = _grid.Items.OfType<EnumEditRow>().Where(r => !r.IsBlank).ToList();
        if (shown.Count == 0) return;

        if (IsBitmask)
        {
            int bit = 0;
            foreach (var row in shown)
            {
                // a "none" value of 0 stays 0; every other value gets the next bit
                if (EnumRules.TryNormalizeValue(type, row.Value, out string c, out _) && c == "0") continue;
                if (bit > (type == EnumType.Byte ? 7 : 63)) break;
                row.Value = (1UL << bit++).ToString(CultureInfo.InvariantCulture);
            }
        }
        else
        {
            long start = type == EnumType.Signed && EnumRules.TryNormalizeValue(type, shown[0].Value, out string first, out _) && long.TryParse(first, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long f) ? f : 0;
            for (int i = 0; i < shown.Count; i++) shown[i].Value = (start + i).ToString(CultureInfo.InvariantCulture);
        }

        App.Status($"Renumbered {shown.Count} value(s)");
    }

    /// <summary>Adds the values in the text on the clipboard, one a line: "Label", "Label = 5", "Label: 5", or label, value and note separated by tabs or commas.</summary>
    private void PasteValues()
    {
        if (!IsWritable) return;

        string text;
        try
        {
            text = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
        }
        catch (Exception ex)
        {
            App.Status("The clipboard could not be read: " + ex.Message);
            return;
        }

        int added = 0;
        foreach (string raw in text.Replace("\r", string.Empty).Split('\n'))
        {
            string line = raw.Trim().TrimEnd(',', ';');
            if (line.Length == 0 || line.StartsWith("//") || line.StartsWith('#')) continue;

            string[] parts = line.Contains('\t') ? line.Split('\t')
                           : line.Contains('=')  ? line.Split('=', 2)
                           : line.Contains(':')  ? line.Split(':', 2)
                           : line.Contains(',')  ? line.Split(',', 3)
                                                 : [line];
            string label = parts[0].Trim().Trim('"');
            if (label.Length == 0) continue;

            string value = parts.Length > 1 ? parts[1].Trim().Trim('"') : string.Empty;
            string note  = parts.Length > 2 ? parts[2].Trim().Trim('"') : string.Empty;
            if (value.Length == 0) value = EnumRules.SuggestNextValue(Draft());

            var existing = _rows.FirstOrDefault(r => string.Equals(r.Name.Trim(), label, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.Value = value;
                if (note.Length > 0) existing.Description = note;
            }
            else
            {
                _rows.Add(new EnumEditRow { Name = label, Value = value, Description = note });
            }

            added++;
        }

        App.Status(added == 0 ? "The clipboard has no values to add (one a line: Label, or Label = value)" : $"Added or changed {added} value(s) from the clipboard");
    }

    private void DeleteEnum()
    {
        if (!IsWritable) return;

        _dirty = false; // the deletion asks for itself; a deleted enum's editor closes
        DefinitionActions.DeleteEnum(_silo, _enumId);
        if (Store?.GetEnum(_enumId) is not null) _dirty = !DefinitionText.Stamp(Draft()).Equals(DefinitionText.Stamp(_saved));
    }

    /// <summary>What the enum makes of the text in the "try" box: the label of a value, the value of a label, or the bits of a combination.</summary>
    private void UpdateTry()
    {
        string text = _try.Text.Trim();
        if (text.Length == 0)
        {
            _tryResult.Text = string.Empty;
            return;
        }

        var e = EnumRules.Normalize(Draft());
        if (EnumRules.ValueFor(e, text) is { } value)
        {
            _tryResult.Text       = $"\"{text}\" is the label of {value}.";
            _tryResult.Foreground = LabUi.Green;
            return;
        }

        if (EnumRules.LabelFor(e, text) is { } label)
        {
            _tryResult.Text       = $"{text} is \"{label}\".";
            _tryResult.Foreground = LabUi.Green;
            return;
        }

        if (IsBitmask && EnumRules.TryNormalizeValue(e.Type, text, out string c, out _) && ulong.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out ulong n))
        {
            var parts = new List<string>();
            ulong left = n;
            foreach (var v in e.Values)
                if (ulong.TryParse(v.Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong bits) && bits != 0 && (n & bits) == bits)
                {
                    parts.Add(v.Name);
                    left &= ~bits;
                }

            if (parts.Count > 0)
            {
                _tryResult.Text       = $"{c} is {string.Join(" | ", parts)}" + (left != 0 ? $", with 0x{left:X} not named by any value." : ".");
                _tryResult.Foreground = left != 0 ? LabUi.Amber : LabUi.Green;
                return;
            }
        }

        bool known = (e.Flags & EnumFlags.KnownValuesOnly) != 0;
        _tryResult.Text       = EnumRules.TryNormalizeValue(e.Type, text, out string ok, out string? error)
                                    ? $"{ok} is not one of the known values" + (known ? ", so it would be stripped on import." : ".")
                                    : error ?? "Not a value of this enum.";
        _tryResult.Foreground = LabUi.Amber;
    }

    // ---- IDocumentContent, IDocumentCloseGuard ----------------------------------------------------------------------------

    public event EventHandler? PinRequested;
    public event EventHandler? TitleChanged;

    public string? DocumentTitle => (string.IsNullOrWhiteSpace(_name.Text) ? _saved.Name : _name.Text.Trim()) + (_dirty ? " *" : string.Empty);

    public bool ConfirmClose()
    {
        if (!_dirty || !IsWritable) return true;

        var answer = MessageBox.Show($"Keep the changes to the enum \"{_title.Text}\" in the Silo?", "Enum", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch
               {
                   MessageBoxResult.Yes => Apply(),
                   MessageBoxResult.No  => true,
                   _                    => false
               };
    }
}

/// <summary>An enum written out as code or data, for "Copy as".</summary>
internal static class EnumCode
{
    /// <summary>A label as an identifier: letters, digits and underscores, not starting with a digit.</summary>
    private static string Identifier(string label)
    {
        var text = new StringBuilder();
        bool upper = true;
        foreach (char c in label)
        {
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                text.Append(upper ? char.ToUpperInvariant(c) : c);
                upper = false;
            }
            else
            {
                upper = true;
            }
        }

        if (text.Length == 0 || char.IsDigit(text[0])) text.Insert(0, '_');
        return text.ToString();
    }

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    public static string CSharp(EnumRecord e)
    {
        var text = new StringBuilder();
        if (!string.IsNullOrEmpty(e.Description)) text.AppendLine($"/// <summary>{e.Description}</summary>");
        if ((e.Flags & EnumFlags.Bitmask) != 0) text.AppendLine("[Flags]");

        bool numeric = e.Type is EnumType.Integral or EnumType.Signed or EnumType.Byte;
        string underlying = e.Type switch
                            {
                                EnumType.Byte     => " : byte",
                                EnumType.Integral => e.Values.Any(v => ulong.TryParse(v.Value, out ulong u) && u > uint.MaxValue) ? " : ulong" : " : uint",
                                EnumType.Signed   => e.Values.Any(v => long.TryParse(v.Value, out long l) && (l > int.MaxValue || l < int.MinValue)) ? " : long" : string.Empty,
                                _                 => string.Empty
                            };
        text.AppendLine($"public enum {Identifier(e.Name)}{underlying}");
        text.AppendLine("{");
        foreach (var v in e.Values)
        {
            if (!string.IsNullOrEmpty(v.Description)) text.AppendLine($"    /// <summary>{v.Description}</summary>");
            text.AppendLine(numeric ? $"    {Identifier(v.Name)} = {v.Value}," : $"    {Identifier(v.Name)}, // {v.Value}");
        }

        text.AppendLine("}");
        return text.ToString();
    }

    public static string TypeScript(EnumRecord e)
    {
        bool numeric = e.Type is EnumType.Integral or EnumType.Signed or EnumType.Byte or EnumType.Float;
        var text = new StringBuilder();
        if (!string.IsNullOrEmpty(e.Description)) text.AppendLine($"/** {e.Description} */");
        text.AppendLine($"export enum {Identifier(e.Name)} {{");
        foreach (var v in e.Values)
        {
            if (!string.IsNullOrEmpty(v.Description)) text.AppendLine($"  /** {v.Description} */");
            text.AppendLine($"  {Identifier(v.Name)} = {(numeric ? v.Value : Quote(v.Value ?? string.Empty))},");
        }

        text.AppendLine("}");
        return text.ToString();
    }

    public static string Json(EnumRecord e)
    {
        var data = new
                   {
                       name        = e.Name,
                       description = e.Description,
                       type        = e.Type.ToString(),
                       flags       = DefinitionText.Describe(e.Flags),
                       values      = e.Values.Select(v => new { label = v.Name, value = v.Value, note = v.Description })
                   };
        return System.Text.Json.JsonSerializer.Serialize(data, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    public static string Table(EnumRecord e)
    {
        var text = new StringBuilder("Label\tValue\tNote").AppendLine();
        foreach (var v in e.Values) text.AppendLine($"{v.Name}\t{v.Value}\t{v.Description}");
        return text.ToString();
    }
}
