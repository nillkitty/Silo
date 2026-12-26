using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Serilog;
using Silo.Converters;
using Silo.Labs;
using Silo.Model;
using Silo.Providers.Data;
using Silo.Toolbar;
using Silo.ViewModel;

namespace Silo.Views;

/// <summary>
///     The object behind the Silo's "Audit Log" node in the Explorer: says what it is for the Properties pane and shows
///     <see cref="AuditLogView" /> when selected.
/// </summary>
public sealed class AuditLogModel(OpenSilo silo, Uri uri, IconRef? icon) : INodeDetails, INodeViewProvider
{
    public OpenSilo Silo     { get; } = silo;
    public IconRef? Icon     { get; } = icon;
    public string   Name     => "Audit Log";
    public string   TypeName => "Audit Log";
    public Uri      Uri      { get; } = uri;

    public IEnumerable<(string Name, string Value)> GetDetails()
    {
        yield return ("Contains", "What was done to this Silo (the Audit table) and every save of it (the SaveLog table)");
        yield return ("URI", Uri.OriginalString);
    }

    public UIElement BuildView() => new AuditLogView(Silo);
}

/// <summary>
///     The contents of a Silo's audit log: one line per event and per save, newest first, in a sortable list with a filter, a choice
///     of what to show (events, saves) and Copy / Export. Read in the background; Refresh (F5) reads it again.
/// </summary>
public sealed class AuditLogView : UserControl
{
    private readonly OpenSilo        _silo;
    private readonly ListView        _list = new();
    private readonly TextBox         _filter;
    private readonly CheckBox        _events;
    private readonly CheckBox        _saves;
    private readonly TextBlock       _status;
    private readonly TextBlock       _empty;
    private          List<AuditRow>  _all = [];
    private          List<AuditRow>  _shown = [];
    private          string          _sortBy = nameof(AuditRow.TimeUtc);
    private          bool            _sortDown = true;

    public AuditLogView(OpenSilo silo)
    {
        _silo = silo;

        _events = Check("_Events", "Rows of the Audit table: what was done to the Silo");
        _saves  = Check("_Saves",  "Rows of the SaveLog table: every save of the file, by whom and where");
        _filter = new TextBox { MinWidth = 200, Margin = new Thickness(6, 0, 2, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Show only the lines whose text contains this" };
        _filter.TextChanged += (_, _) => Apply();
        var filterLabel = LabUi.Label("Filter:", true);
        filterLabel.Margin = new Thickness(10, 0, 0, 0);

        var bar = LabUi.Bar(LabUi.Tool("Refresh", "Refresh", Load, "Read the audit log again (F5)"),
                            _events, _saves, filterLabel, _filter,
                            LabUi.Tool("Copy", "TbCopy", CopyShown, "Copy the lines shown (or the selected ones), tab-separated"),
                            LabUi.Tool("Export...", "TbExport", Export, "Save the lines shown as a CSV file"));

        BuildList();

        _empty = LabUi.Label("Loading the audit log...", true);
        _empty.Margin = new Thickness(12, 8, 12, 8);
        _empty.TextWrapping = TextWrapping.Wrap;

        _status = LabUi.Label(string.Empty, true);
        _status.Margin = new Thickness(8, 3, 8, 3);

        var body = new Grid();
        body.Children.Add(_list);
        body.Children.Add(_empty);

        var title = new TextBlock { Text = "Audit Log", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 10, 12, 0) };
        var top   = new StackPanel();
        top.Children.Add(title);
        top.Children.Add(bar);

        var root = LabUi.Layout(top, body, _status);
        root.SetResourceReference(Panel.BackgroundProperty, "Theme.Background");
        Content = root;

        PreviewKeyDown += (_, e) =>
                          {
                              if (e.Key == Key.F5)
                              {
                                  e.Handled = true;
                                  Load();
                              }
                          };
        Loaded += (_, _) => Load();
    }

    private CheckBox Check(string text, string tip)
    {
        var box = new CheckBox { Content = text, IsChecked = true, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
        box.SetResourceReference(ForegroundProperty, "Theme.Text");
        box.Checked   += (_, _) => Apply();
        box.Unchecked += (_, _) => Apply();
        return box;
    }

    private void BuildList()
    {
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = string.Empty, Width = 28, CellTemplate = IconTemplate() });
        view.Columns.Add(Column("Time",    nameof(AuditRow.TimeText), 150));
        view.Columns.Add(Column("Kind",    nameof(AuditRow.KindText), 60));
        view.Columns.Add(Column("User",    nameof(AuditRow.User),     150));
        view.Columns.Add(Column("Machine", nameof(AuditRow.Machine),  110));
        view.Columns.Add(Column("Message", nameof(AuditRow.Message),  380));
        view.Columns.Add(Column("Detail",  nameof(AuditRow.Detail),   320));

        _list.View          = view;
        _list.SelectionMode = SelectionMode.Extended;
        _list.BorderThickness = new Thickness(0);
        _list.SetResourceReference(BackgroundProperty, "Theme.Background");
        _list.SetResourceReference(ForegroundProperty, "Theme.Text");
        _list.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnHeaderClick));
        _list.KeyDown += (_, e) =>
                         {
                             if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
                             {
                                 e.Handled = true;
                                 CopyShown();
                             }
                         };
        _list.SelectionChanged += (_, _) => UpdateStatus();
    }

    private static GridViewColumn Column(string header, string property, double width) =>
        new() { Header = header, Width = width, DisplayMemberBinding = new Binding(property) };

    private static DataTemplate IconTemplate()
    {
        var icon = new FrameworkElementFactory(typeof(AppIcon));
        icon.SetBinding(AppIcon.IconProperty, new Binding(nameof(AuditRow.Icon)));
        icon.SetValue(AppIcon.SizeProperty, 14d);
        icon.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        return new DataTemplate { VisualTree = icon };
    }

    private void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: { } column }) return;

        string property = (column.DisplayMemberBinding as Binding)?.Path.Path ?? nameof(AuditRow.KindText);
        if (property == nameof(AuditRow.TimeText)) property = nameof(AuditRow.TimeUtc);

        _sortDown = _sortBy == property ? !_sortDown : property == nameof(AuditRow.TimeUtc);
        _sortBy   = property;
        Apply();
    }

    /// <summary>Reads the log in the background, then shows it.</summary>
    private async void Load()
    {
        if (_silo.Data is not IAuditStore store)
        {
            _all = [];
            _empty.Text = "This Silo's storage does not keep an audit log.";
            Apply();
            return;
        }

        _status.Text = "Reading the audit log...";
        try
        {
            var records = await Task.Run(() => store.GetAuditLog());
            _all = records.Select(r => new AuditRow(r)).ToList();
            _empty.Text = "The audit log is empty: nothing has been recorded or saved in this Silo yet.";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Reading the audit log failed");
            _all = [];
            _empty.Text = "The audit log could not be read: " + ex.Message;
        }

        Apply();
    }

    private void Apply()
    {
        if (_events is null || _saves is null || _filter is null) return; // still being built

        string filter = _filter.Text.Trim();
        IEnumerable<AuditRow> rows = _all.Where(r => r.Record.Kind == AuditRecordKind.Event ? _events.IsChecked == true : _saves.IsChecked == true);
        if (filter.Length > 0) rows = rows.Where(r => r.Matches(filter));

        Func<AuditRow, IComparable> key = _sortBy switch
                                          {
                                              nameof(AuditRow.KindText) => r => r.KindText,
                                              nameof(AuditRow.User)     => r => r.User,
                                              nameof(AuditRow.Machine)  => r => r.Machine,
                                              nameof(AuditRow.Message)  => r => r.Message,
                                              nameof(AuditRow.Detail)   => r => r.Detail,
                                              _                         => r => r.TimeUtc
                                          };
        _shown = (_sortDown ? rows.OrderByDescending(key) : rows.OrderBy(key)).ToList();
        _list.ItemsSource = _shown;

        bool hasAny = _shown.Count > 0;
        _list.Visibility  = hasAny ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = hasAny ? Visibility.Collapsed : Visibility.Visible;
        if (!hasAny && _all.Count > 0) _empty.Text = "No lines match what is shown.";
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        int events = _all.Count(r => r.Record.Kind == AuditRecordKind.Event);
        int saves  = _all.Count - events;
        string text = $"{_shown.Count:N0} of {_all.Count:N0} line(s) shown  ·  {events:N0} event(s), {saves:N0} save(s)";
        if (_list.SelectedItems.Count > 1) text += $"  ·  {_list.SelectedItems.Count} selected";
        _status.Text = text;
    }

    private IReadOnlyList<AuditRow> Chosen() => _list.SelectedItems.Count > 1 ? _list.SelectedItems.OfType<AuditRow>().ToList() : _shown;

    private void CopyShown()
    {
        var rows = Chosen();
        var text = new StringBuilder("Time\tKind\tUser\tMachine\tMessage\tDetail").AppendLine();
        foreach (var r in rows) text.AppendLine(string.Join('\t', r.TimeText, r.KindText, r.User, r.Machine, r.Message, r.Detail));
        LabUi.Copy(text.ToString());
        App.Status($"Copied {rows.Count:N0} audit log line(s)");
    }

    private void Export()
    {
        var dialog = new SaveFileDialog
                     {
                         Title    = "Export the audit log",
                         Filter   = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
                         FileName = $"{_silo.Name ?? "Silo"} audit log.csv"
                     };
        if (dialog.ShowDialog() != true) return;

        static string Csv(string s) => s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

        try
        {
            var text = new StringBuilder("TimeUtc,Kind,User,Machine,Message,Detail").AppendLine();
            foreach (var r in Chosen())
                text.AppendLine(string.Join(',', r.TimeUtc.ToString("O", CultureInfo.InvariantCulture), r.KindText, Csv(r.User), Csv(r.Machine), Csv(r.Message), Csv(r.Detail)));
            File.WriteAllText(dialog.FileName, text.ToString(), Encoding.UTF8);
            App.Status("Exported the audit log to " + dialog.FileName);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Exporting the audit log failed");
            App.Alert("The audit log could not be exported: " + ex.Message);
        }
    }

    /// <summary>A line of the log as the list shows it.</summary>
    private sealed class AuditRow(AuditRecord record)
    {
        public AuditRecord Record   { get; } = record;
        public DateTime    TimeUtc  => Record.TimeUtc;
        public string      TimeText => Record.TimeUtc == DateTime.MinValue ? string.Empty : Record.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
        public string      KindText => Record.Kind == AuditRecordKind.Save ? "Save" : "Event";
        public string      User     => Record.User;
        public string      Machine  => Record.Machine ?? string.Empty;
        public string      Message  => Record.Message;
        public string      Detail   => Record.Detail ?? string.Empty;
        public Geometry?   Icon     => ToolbarIcons.Find(Record.Kind == AuditRecordKind.Save ? "TbSave" : "History");

        public bool Matches(string text) =>
            new[] { TimeText, KindText, User, Machine, Message, Detail }.Any(s => s.Contains(text, StringComparison.CurrentCultureIgnoreCase));
    }
}
