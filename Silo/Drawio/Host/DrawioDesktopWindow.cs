using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Input;
using System.Xml.Linq;
using Microsoft.Win32;
using Serilog;
using Silo.Drawio.Mx;
using Silo.Drawio.Options;
using Silo.Model;
using Silo.Providers.Format;
using Silo.Ui.Windows;
using Diagram = Silo.DbModel.Global.Diagram;

namespace Silo.Drawio.Host;

/// <summary>
///     A top-level window that works like the draw.io desktop app: one diagram per window, kept in a <c>.drawio</c> file
///     (or in a Silo, when opened from one), with New Window / Open / Open Recent / Save / Save As / Export / Close and the
///     usual shortcuts (Ctrl+N, Ctrl+O, Ctrl+S, Ctrl+Shift+S, Ctrl+W), the file name and an unsaved-changes marker in the
///     title bar, and a Save / Don't Save / Cancel prompt on close. Everything else is draw.io's own editor.
/// </summary>
/// <remarks>
///     Opened from the Diagram menu, the canvas's "Open in window" button, the Explorer, or on its own with
///     <c>silo.exe /DRAW [file]</c> (no main Silo window at all; see <see cref="Hosting.LaunchMode.Draw" />).
/// </remarks>
public sealed class DrawioDesktopWindow : Window
{
    private const string AppTitle = "draw.io";
    private const int    MaxRecent = 12;

    private static readonly string RecentFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Silo", "drawio-recent.json");

    private static readonly List<DrawioDesktopWindow> Open = [];

    private readonly ILogger    _log = Log.ForContext<DrawioDesktopWindow>();
    private readonly DrawioView _view;
    private readonly MenuItem   _recentMenu = new() { Header = "Open _Recent" };
    private readonly MenuItem   _windowMenu = new() { Header = "_Window" };

    private string?        _path;      // the file this window edits, if any
    private OpenSilo?      _silo;      // or the Silo and diagram it edits
    private IDiagramStore? _store;
    private int            _diagramId;
    private string         _name = "Untitled Diagram";
    private bool           _dirty;
    private bool           _loading;
    private bool           _closeApproved;

    private DrawioDesktopWindow()
    {
        _view = new DrawioView(DrawioProfiles.Desktop);
        _view.DocumentChanged += (_, _) =>
                                 {
                                     if (!_loading) SetDirty(true);
                                 };
        _view.SaveRequested += async (_, exit) =>
                               {
                                   if (await SaveAsync() && exit) Close();
                               };
        _view.EditorReady += (_, _) => _loading = false;

        var root = new DockPanel();
        var menu = BuildMenu();
        DockPanel.SetDock(menu, Dock.Top);
        root.Children.Add(menu);
        root.Children.Add(_view);
        DrawioDesign.Attach(root, _view);

        Content = root;
        Width   = 1200;
        Height  = 820;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Cascade();

        PreviewKeyDown += OnPreviewKeyDown;
        Closed         += OnClosed;

        Open.Add(this);
        UpdateTitle();
    }

    // ---- opening windows ---------------------------------------------------------------------------------------------

    /// <summary>Opens a window on a new, empty diagram.</summary>
    public static DrawioDesktopWindow ShowNew()
    {
        var w = new DrawioDesktopWindow();
        w._loading = true;
        _ = w._view.LoadXmlAsync(DrawioDocument.EmptyXml);
        w.Show();
        w.Activate();
        return w;
    }

    /// <summary>Opens <paramref name="path" /> in a window (an existing one, if the file is already open there).</summary>
    public static DrawioDesktopWindow? ShowFile(string path)
    {
        var full = Path.GetFullPath(path);
        if (Open.FirstOrDefault(w => string.Equals(w._path, full, StringComparison.OrdinalIgnoreCase)) is { } existing)
        {
            existing.BringToFront();
            return existing;
        }

        var w = new DrawioDesktopWindow();
        if (!w.LoadFile(full))
        {
            w._closeApproved = true;
            w.Close();
            return null;
        }

        w.Show();
        w.Activate();
        return w;
    }

    /// <summary>Opens the diagram <paramref name="id" /> of <paramref name="silo" /> in a window; Save writes it back into the Silo.</summary>
    public static DrawioDesktopWindow? ShowDiagram(OpenSilo silo, int id)
    {
        if (Open.FirstOrDefault(w => ReferenceEquals(w._silo, silo) && w._diagramId == id && w._store is not null) is { } existing)
        {
            existing.BringToFront();
            return existing;
        }

        if (silo.Data is not IDiagramStore store || store.GetDiagram(id) is not { } diagram)
        {
            App.Status("That diagram is not in the Silo");
            return null;
        }

        var w = new DrawioDesktopWindow();
        w.AttachSilo(silo, store, diagram);
        w.Show();
        w.Activate();
        return w;
    }

    /// <summary>Opens a window on <paramref name="xml" /> as an untitled, unsaved diagram.</summary>
    public static DrawioDesktopWindow ShowXml(string? xml, string? name = null)
    {
        var w = new DrawioDesktopWindow();
        if (name is not null) w._name = name;
        w._loading = true;
        _ = w._view.LoadXmlAsync(xml ?? DrawioDocument.EmptyXml);
        w.SetDirty(xml is not null);
        w.Show();
        w.Activate();
        return w;
    }

    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void Cascade()
    {
        var area   = SystemParameters.WorkArea;
        int offset = Open.Count % 8 * 28;
        Left = Math.Max(area.Left, area.Left + (area.Width - Width) / 2 + offset - 98);
        Top  = Math.Max(area.Top, area.Top + (area.Height - Height) / 2 + offset - 98);
        if (Width > area.Width) Width   = area.Width;
        if (Height > area.Height) Height = area.Height;
    }

    // ---- document state ----------------------------------------------------------------------------------------------

    /// <summary>A window with nothing in it worth keeping: an untitled diagram that was never changed.</summary>
    private bool IsPristine => _path is null && _store is null && !_dirty;

    private void SetDirty(bool dirty)
    {
        if (_dirty == dirty) return;
        _dirty = dirty;
        UpdateTitle();
    }

    private void UpdateTitle()
    {
        string where = _store is not null && _silo?.Name is { } siloName ? $" [{siloName}]" : "";
        Title = $"{(_dirty ? "*" : "")}{_name}{where} - {AppTitle}";
        _view.Title = _name;
    }

    private bool LoadFile(string path)
    {
        string xml;
        try
        {
            xml = ReadDiagram(path);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Opening {path} failed", path);
            MessageBox.Show($"Could not open \"{path}\".\n\n{ex.Message}", AppTitle, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        DetachSilo();
        _path    = path;
        _name    = Path.GetFileName(path);
        _loading = true;
        _ = _view.LoadXmlAsync(xml);
        _dirty = false;
        UpdateTitle();
        AddRecent(path);
        return true;
    }

    /// <summary>
    ///     The diagram XML of a file: a <c>.drawio</c> / <c>.xml</c> file as it is (normalised, which also unpacks compressed
    ///     pages), or the diagram embedded in an editable <c>.svg</c> (its <c>content</c> attribute).
    /// </summary>
    private static string ReadDiagram(string path)
    {
        string text = File.ReadAllText(path);
        if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            var content = XDocument.Parse(text).Root?.Attribute("content")?.Value;
            if (string.IsNullOrWhiteSpace(content)) throw new InvalidDataException("This SVG has no draw.io diagram in it.");
            text = content;
        }

        return DrawioDocument.Parse(text).ToXml();
    }

    private void AttachSilo(OpenSilo silo, IDiagramStore store, Diagram diagram)
    {
        DetachSilo();
        _path      = null;
        _silo      = silo;
        _store     = store;
        _diagramId = diagram.Id;
        _name      = diagram.Name;
        silo.SaveHooks.Add(FlushIntoSiloAsync);
        if (App.Instance is { } app) app.SiloClosing += OnSiloClosing;

        _loading = true;
        _view.SetProfile(DrawioProfiles.Desktop);
        _view.Override = diagram.OptionsJson is { Length: > 0 } json ? DrawioOptions.FromJson(json) : null;
        _ = _view.LoadXmlAsync(diagram.Xml);
        _dirty = false;
        UpdateTitle();
    }

    private void DetachSilo()
    {
        if (_silo is null) return;

        _silo.SaveHooks.Remove(FlushIntoSiloAsync);
        if (App.Instance is { } app) app.SiloClosing -= OnSiloClosing;
        _silo  = null;
        _store = null;
    }

    /// <summary>Saving the Silo first writes this window's unsaved edit into it.</summary>
    private async Task FlushIntoSiloAsync()
    {
        if (_dirty && _store is not null) await SaveAsync();
    }

    /// <summary>The Silo is going away: the diagram stays open here as an unsaved, untitled copy (Save asks for a file).</summary>
    private void OnSiloClosing(object? sender, OpenSilo silo)
    {
        if (!ReferenceEquals(silo, _silo)) return;

        DetachSilo();
        SetDirty(true);
        UpdateTitle();
    }

    // ---- File commands -----------------------------------------------------------------------------------------------

    private static string OpenFilter =>
        Formats.Filter([Formats.Of<DrawioFormat>(), Formats.Of<XmlFormat>()], "draw.io diagrams", true) + "|Editable SVG (*.svg)|*.svg";

    private void OpenWithDialog()
    {
        var dlg = new OpenFileDialog { Filter = OpenFilter, Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;

        foreach (var file in dlg.FileNames) OpenPath(file);
    }

    /// <summary>Opens a file the way draw.io desktop does: in this window if it is still an empty untitled one, else in a new window.</summary>
    private void OpenPath(string path)
    {
        if (!File.Exists(path))
        {
            RemoveRecent(path);
            MessageBox.Show($"\"{path}\" no longer exists.", AppTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (IsPristine && !Open.Any(w => string.Equals(w._path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)))
            LoadFile(Path.GetFullPath(path));
        else
            ShowFile(path);
    }

    /// <summary>Saves to the file or Silo the diagram came from (asking for a file when there is none). False if it did not save.</summary>
    public async Task<bool> SaveAsync()
    {
        if (_store is not null) return await SaveIntoSiloAsync();
        if (_path is null) return await SaveAsAsync();

        return await WriteFileAsync(_path);
    }

    private async Task<bool> SaveAsAsync()
    {
        var drawio = Formats.Of<DrawioFormat>();
        var dlg = new SaveFileDialog
                  {
                      Filter   = drawio.Filter() + "|XML file (*.xml)|*.xml",
                      FileName = drawio.FileName(Path.GetFileNameWithoutExtension(_name)),
                      InitialDirectory = _path is null ? null : Path.GetDirectoryName(_path)
                  };
        if (dlg.ShowDialog(this) != true) return false;

        if (!await WriteFileAsync(dlg.FileName)) return false;

        DetachSilo();
        _path = Path.GetFullPath(dlg.FileName);
        _name = Path.GetFileName(_path);
        UpdateTitle();
        AddRecent(_path);
        return true;
    }

    private async Task<string> CurrentXmlAsync()
    {
        await _view.GetXmlAsync();
        return _view.UserXml ?? DrawioDocument.EmptyXml;
    }

    private async Task<bool> WriteFileAsync(string path)
    {
        try
        {
            string xml = await CurrentXmlAsync();
            await File.WriteAllTextAsync(path, xml);
            _view.SetStatus(null, false);
            SetDirty(false);
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Saving {path} failed", path);
            MessageBox.Show(this, $"Could not save \"{path}\".\n\n{ex.Message}", AppTitle, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private async Task<bool> SaveIntoSiloAsync()
    {
        if (_store is null) return false;

        try
        {
            string xml = await CurrentXmlAsync();
            if (_store.GetDiagram(_diagramId) is not { } latest)
            {
                // deleted from the Silo meanwhile: keep the work by saving it to a file instead
                DetachSilo();
                UpdateTitle();
                return await SaveAsAsync();
            }

            var edited = latest.Clone();
            edited.Xml         = xml;
            edited.OptionsJson = _view.Override?.ToJson();
            edited.Modified    = DateTime.UtcNow;
            var saved = _store.SaveDiagram(edited);
            _name = saved.Name;
            DiagramEvents.RaiseChanged();
            _view.SetStatus(null, false);
            SetDirty(false);
            App.Status($"Saved \"{saved.Name}\" into the Silo (save the Silo to write it to disk)");
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Saving the diagram into the Silo failed");
            MessageBox.Show(this, "Could not save the diagram into the Silo.\n\n" + ex.Message, AppTitle, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private async Task ExportAsync(string format, string extension, string description)
    {
        string? data = await _view.ExportAsync(format, 30000);
        if (data is null)
        {
            MessageBox.Show(this, "The editor did not export the diagram.", AppTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string baseName = Path.GetFileNameWithoutExtension(_name);
        if (baseName.EndsWith(".drawio", StringComparison.OrdinalIgnoreCase)) baseName = baseName[..^7];
        var dlg = new SaveFileDialog
                  {
                      Filter   = $"{description} (*{extension})|*{extension}",
                      FileName = baseName + extension,
                      InitialDirectory = _path is null ? null : Path.GetDirectoryName(_path)
                  };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            await File.WriteAllBytesAsync(dlg.FileName, DecodeExport(data));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not export to \"{dlg.FileName}\".\n\n{ex.Message}", AppTitle, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>An export payload as bytes: a data URI (base64 or URL-encoded) or plain text (SVG / XML).</summary>
    private static byte[] DecodeExport(string data)
    {
        if (!data.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return Encoding.UTF8.GetBytes(data);

        int comma = data.IndexOf(',');
        string header = data[..comma], body = data[(comma + 1)..];
        return header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                   ? Convert.FromBase64String(body)
                   : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(body));
    }

    /// <summary>Asks to save unsaved changes. True when the window may close (saved, or the person chose not to).</summary>
    private async Task<bool> ConfirmDiscardAsync()
    {
        if (!_dirty) return true;

        BringToFront();
        var (button, _) = PromptDialog.Show(AppTitle, $"Save changes to \"{_name}\"?", ["Save", "Don't Save", "Cancel"]);
        return button switch
               {
                   0 => await SaveAsync(),
                   1 => true,
                   _ => false
               };
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closeApproved || e.Cancel || !_dirty) return;

        e.Cancel = true; // decided asynchronously
        if (!await ConfirmDiscardAsync()) return;

        _closeApproved = true;
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Open.Remove(this);
        DetachSilo();
        _view.Dispose();
        foreach (var w in Open) w.RefreshWindowMenu();
    }

    /// <summary>Closes every draw.io window, each asking about its unsaved changes; stops at the first Cancel.</summary>
    private static async Task CloseAllAsync()
    {
        foreach (var w in Open.ToList())
        {
            if (!await w.ConfirmDiscardAsync()) return;
            w._closeApproved = true;
            w.Close();
        }
    }

    // ---- menu and keys -----------------------------------------------------------------------------------------------

    private Menu BuildMenu()
    {
        var file = new MenuItem { Header = "_File" };
        file.Items.Add(Item("_New Window", "Ctrl+N", () => ShowNew()));
        file.Items.Add(Item("_Open...", "Ctrl+O", OpenWithDialog));
        file.Items.Add(_recentMenu);
        file.Items.Add(new Separator());
        file.Items.Add(Item("_Save", "Ctrl+S", () => _ = SaveAsync()));
        file.Items.Add(Item("Save _As...", "Ctrl+Shift+S", () => _ = SaveAsAsync()));
        file.Items.Add(new Separator());

        var export = new MenuItem { Header = "_Export As" };
        export.Items.Add(Item("_PNG...", null, () => _ = ExportAsync("png", ".png", "PNG image")));
        export.Items.Add(Item("PNG (_editable, diagram embedded)...", null, () => _ = ExportAsync("xmlpng", ".drawio.png", "Editable PNG image")));
        export.Items.Add(Item("_SVG...", null, () => _ = ExportAsync("svg", ".svg", "SVG image")));
        export.Items.Add(Item("SVG (e_ditable, diagram embedded)...", null, () => _ = ExportAsync("xmlsvg", ".drawio.svg", "Editable SVG image")));
        export.Items.Add(Item("_HTML...", null, () => _ = ExportAsync("html", ".html", "HTML page")));
        export.Items.Add(Item("_XML...", null, async () =>
                                                {
                                                    string xml = await CurrentXmlAsync();
                                                    await ExportTextAsync(xml, ".xml", "XML file");
                                                }));
        file.Items.Add(export);
        file.Items.Add(Item("_Print...", "Ctrl+P", () => _view.InvokeAction("print")));
        file.Items.Add(new Separator());
        file.Items.Add(Item("_Close", "Ctrl+W", Close));
        file.Items.Add(Item("E_xit", null, () => _ = CloseAllAsync()));
        file.SubmenuOpened += (_, _) => RefreshRecentMenu();

        _windowMenu.SubmenuOpened += (_, _) => RefreshWindowMenu();
        RefreshWindowMenu();

        var menu = new Menu();
        menu.Items.Add(file);
        menu.Items.Add(_windowMenu);
        return menu;
    }

    private async Task ExportTextAsync(string text, string extension, string description)
    {
        var dlg = new SaveFileDialog
                  {
                      Filter   = $"{description} (*{extension})|*{extension}",
                      FileName = Path.GetFileNameWithoutExtension(_name) + extension
                  };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            await File.WriteAllTextAsync(dlg.FileName, text);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, AppTitle, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static MenuItem Item(string header, string? gesture, Action click)
    {
        var item = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
        item.Click += (_, _) => click();
        return item;
    }

    private void RefreshRecentMenu()
    {
        _recentMenu.Items.Clear();
        var recent = LoadRecent();
        int n      = 0;
        foreach (var path in recent)
        {
            var p = path;
            var label = $"{(++n < 10 ? "_" + n : n.ToString())}  {p.Replace("_", "__")}";
            _recentMenu.Items.Add(Item(label, null, () => OpenPath(p)));
        }

        if (recent.Count > 0)
        {
            _recentMenu.Items.Add(new Separator());
            _recentMenu.Items.Add(Item("_Clear Recent", null, () => SaveRecent([])));
        }
        else
        {
            _recentMenu.Items.Add(new MenuItem { Header = "(none)", IsEnabled = false });
        }
    }

    private void RefreshWindowMenu()
    {
        _windowMenu.Items.Clear();
        _windowMenu.Items.Add(Item("_Minimize", null, () => WindowState = WindowState.Minimized));
        _windowMenu.Items.Add(new Separator());
        foreach (var w in Open)
        {
            var target = w;
            var item   = new MenuItem { Header = (w._dirty ? "*" : "") + w._name.Replace("_", "__"), IsCheckable = true, IsChecked = ReferenceEquals(w, this) };
            item.Click += (_, _) => target.BringToFront();
            _windowMenu.Items.Add(item);
        }
    }

    /// <summary>
    ///     The window's own shortcuts. WebView2 hands Ctrl/Alt combinations to WPF before the page sees them, so these win
    ///     over draw.io's bindings for the same keys (draw.io's embed mode has no file commands of its own).
    /// </summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key  = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        Action? run = (mods, key) switch
                      {
                          (ModifierKeys.Control, Key.N)                      => () => ShowNew(),
                          (ModifierKeys.Control, Key.O)                      => OpenWithDialog,
                          (ModifierKeys.Control, Key.S)                      => () => _ = SaveAsync(),
                          (ModifierKeys.Control | ModifierKeys.Shift, Key.S) => () => _ = SaveAsAsync(),
                          (ModifierKeys.Control, Key.W)                      => Close,
                          (ModifierKeys.Control, Key.F4)                     => Close,
                          _                                                  => null
                      };
        if (run is null) return;

        e.Handled = true;
        run();
    }

    // ---- recent files ------------------------------------------------------------------------------------------------

    private static List<string> LoadRecent()
    {
        try
        {
            return File.Exists(RecentFile) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(RecentFile)) ?? [] : [];
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Reading the recent draw.io files failed");
            return [];
        }
    }

    private static void SaveRecent(List<string> list)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecentFile)!);
            File.WriteAllText(RecentFile, JsonSerializer.Serialize(list));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Writing the recent draw.io files failed");
        }
    }

    private static void AddRecent(string path)
    {
        var list = LoadRecent();
        list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, path);
        if (list.Count > MaxRecent) list.RemoveRange(MaxRecent, list.Count - MaxRecent);
        SaveRecent(list);
    }

    private static void RemoveRecent(string path)
    {
        var list = LoadRecent();
        if (list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) > 0) SaveRecent(list);
    }
}
