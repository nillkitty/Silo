using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using Microsoft.Win32;
using Silo.Model;
using Silo.Ui.Documents;
using Silo.Ui.Windows;

namespace Silo.Notebooks;

/// <summary>
///     A notebook in a document tab, written on paper (<see cref="NotebookMotif" />): a header with its name and language, then its cells
///     one under another on the lines -- Markdown text (shown written out, edited on a double-click) or code, with the response written
///     under it in the motif's hand. Code runs in the notebook's kernel (<see cref="NotebookKernel" />): one state per language, kept until
///     Restart, so cells build on each other; while writing, the same state completes names, checks the code and says what names are
///     (<see cref="CodeAssist" />). <c>expr.*</c> on a cell's last line shows what <c>expr</c> is made of.
/// </summary>
/// <remarks>
///     Keys: Shift+Enter (or Alt+Enter, or ▶) moves the caret to a fresh cell under the cell, then runs it, so the caret never sits over
///     the response; Ctrl+Enter runs it and stays. Esc leaves a Markdown cell's text; Ctrl+Space completes; Ctrl+V pastes a picture
///     too (<see cref="CellView" />). Ctrl+S saves. Runs wait their turn:
///     Run All while a cell runs queues after it, and Stop ends what runs and what waits.
/// </remarks>
public sealed class NotebookView : DockPanel, IDocumentContent, IDocumentCloseGuard
{
    private readonly NotebookKernel _kernel = new();
    private readonly StackPanel     _cells  = new();
    private readonly ScrollViewer   _scroll;
    private readonly PaperPanel     _paper;
    private readonly TextBlock      _status   = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly ComboBox       _language = new() { MinWidth = 110, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox       _motif    = new() { MinWidth = 120, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox       _codeFont     = new() { Width = 150, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox       _responseFont = new() { Width = 150, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox       _ghost    = new(){ Content = "Ghostwriter", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
    private readonly SemaphoreSlim  _turn     = new(1, 1);
    private          NotebookSource _source;
    private          Notebook       _notebook;
    private          bool           _dirty;
    private          int            _runs;
    private          int            _generation; // Stop moves it on: a run that was waiting sees it and does not start

    public NotebookView(NotebookSource source)
    {
        _source = source;
        try
        {
            _notebook = source.Load();
        }
        catch (Exception ex)
        {
            _notebook = Notebook.New(source.Title);
            App.Alert(ex, "Reading the notebook");
        }

        _runs = _notebook.Cells.Max(c => c.ExecutionCount) ?? 0;
        // the cells can reach the Silo they are in (silo / $silo)
        if ((source.Silo ?? App.Instance?.ActiveSilo) is { } silo) _kernel.Globals["silo"] = silo;
        _kernel.Globals["app"] = global::Silo.Scripting.SiloApi.Instance; // the whole app: Silos, items, commands, tools (see SiloApi)

        Style = new NotebookStyle(NotebookMotif.Find(_notebook.Motif), _notebook.Ghostwriter, _notebook.CodeFont, _notebook.ResponseFont, _notebook.ResponseBold);
        this.SetResourceReference(BackgroundProperty, "Theme.Background");
        LastChildFill = true;

        var toolbar = Toolbar();
        SetDock(toolbar, Dock.Top);
        Children.Add(toolbar);

        _paper  = new PaperPanel(Style) { Child = _cells };
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _paper };
        Children.Add(_scroll);
        Fill();

        InputBindings.Add(new KeyBinding(new Relay(() => Save()), Key.S, ModifierKeys.Control));
        Loaded   += (_, _) => PaperThemes.Changed += OnPapersChanged;
        Unloaded += (_, _) => PaperThemes.Changed -= OnPapersChanged;
        Status("Ready");
    }

    /// <summary>The notebook as it is now (cells, outputs).</summary>
    public Notebook Notebook => _notebook;

    public NotebookSource Source => _source;

    /// <summary>How the notebook is drawn now (its paper, its line height, whether responses are written out).</summary>
    internal new NotebookStyle Style { get; private set; }

    internal NotebookKernel Kernel => _kernel;

    // ---- the paper ---------------------------------------------------------------------------------------------------

    /// <summary>Lays the header and the cells on the paper (again: the paper changed).</summary>
    private void Fill()
    {
        foreach (var view in CellViews) view.Release();
        _cells.Children.Clear();
        _cells.Children.Add(Header());
        foreach (var cell in _notebook.Cells) _cells.Children.Add(new CellView(this, cell));
        if (_notebook.Cells.Count == 0) Insert(0, new NotebookCell(CellKind.Code));
        // room to write under the last cell
        _cells.Children.Add(new Border { Height = Style.LineHeight * 6 });
    }

    /// <summary>The header strip: the notebook's name (double-click renames it) and its language, over a line, as at the top of a page.</summary>
    private FrameworkElement Header()
    {
        double lh = Style.LineHeight;
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Style.MarginX) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var title = new TextBlock
                    {
                        Text              = _source is FileNotebookSource ? System.IO.Path.GetFileNameWithoutExtension(_source.Title) : _source.Title,
                        FontFamily        = Style.ResponseFont,
                        FontSize          = Math.Min(22, lh * 1.3),
                        FontWeight        = FontWeights.Bold,
                        Foreground        = Style.Brush(Style.Motif.Ink),
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip           = _source.Location + " (double-click to rename)",
                        Margin            = new Thickness(0, 0, 40, 0)
                    };
        title.MouseLeftButtonDown += (_, e) =>
                                     {
                                         if (e.ClickCount == 2) Rename();
                                     };
        var language = new TextBlock
                       {
                           Text              = NotebookLanguages.Find(_notebook.Language)?.DisplayName ?? _notebook.Language,
                           FontFamily        = Style.ResponseFont,
                           FontSize          = Math.Min(20, lh * 1.15),
                           Foreground        = Style.Brush(Style.Motif.Ink),
                           VerticalAlignment = VerticalAlignment.Center
                       };
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(title);
        line.Children.Add(language);
        Grid.SetColumn(line, 1);
        row.Children.Add(line);

        // two lines tall, the rule inside them, then a blank line
        row.Height = lh * 2 - 1.5;
        return new Border { Child = row, Height = lh * 2, BorderThickness = new Thickness(0, 0, 0, 1.5), BorderBrush = Style.Brush(Style.Motif.Ink), Margin = new Thickness(0, 0, 0, lh) };
    }

    private void ChangeStyle(NotebookMotif motif, bool ghostwriter, bool changed = true)
    {
        foreach (var view in CellViews) view.Commit();
        _notebook.Motif       = motif.Key;
        _notebook.Ghostwriter = ghostwriter;
        Style                 = new NotebookStyle(motif, ghostwriter, _notebook.CodeFont, _notebook.ResponseFont, _notebook.ResponseBold);
        _paper.Style          = Style;
        Fill();
        if (changed) Changed();
    }

    /// <summary>Opens the paper editor on this notebook's paper; the notebook takes what was saved.</summary>
    private void EditPaper()
    {
        string? saved = PaperEditorWindow.Edit(NotebookMotif.Find(_notebook.Motif));
        if (saved is null) return;

        // deleted: the usual paper; otherwise the one saved (a tweak, or a new one)
        ChangeStyle(NotebookMotif.Find(saved.Length == 0 ? null : saved), Style.Ghostwriter);
        FillPapers();
    }

    /// <summary>The papers in the Paper box, as they are now (one was saved, reset or deleted).</summary>
    private void FillPapers()
    {
        _loadingPapers = true;
        _motif.Items.Clear();
        foreach (var motif in NotebookMotif.All) _motif.Items.Add(motif);
        _motif.SelectedItem = NotebookMotif.All.FirstOrDefault(m => m.Key == Style.Motif.Key) ?? _motif.Items.OfType<NotebookMotif>().FirstOrDefault(m => m.Key == NotebookMotif.Find(_notebook.Motif).Key);
        _loadingPapers = false;
    }

    private bool _loadingPapers;

    /// <summary>A paper was changed (here or in another notebook): the box lists them afresh, and this notebook draws its paper again.</summary>
    private void OnPapersChanged()
    {
        Dispatcher.BeginInvoke(() =>
                               {
                                   ChangeStyle(NotebookMotif.Find(_notebook.Motif), Style.Ghostwriter, changed: false);
                                   FillPapers();
                               });
    }

    // ---- IDocumentContent, IDocumentCloseGuard ---------------------------------------------------------------------

    public event EventHandler? PinRequested;
    public event EventHandler? TitleChanged;

    public string DocumentTitle => _source.Title + (_dirty ? " •" : string.Empty);

    public bool ConfirmClose()
    {
        if (!_dirty) return true;

        var answer = MessageBox.Show(Window.GetWindow(this)!, $"Save the changes to {_source.Title}?", "Notebook", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch
               {
                   MessageBoxResult.Yes => Save(),
                   MessageBoxResult.No  => true,
                   _                    => false
               };
    }

    /// <summary>The tab went away: whatever the kernel holds is let go.</summary>
    internal void Release()
    {
        _generation++;
        foreach (var view in CellViews) view.Release();
        _kernel.Dispose();
    }

    // ---- the toolbar -----------------------------------------------------------------------------------------------

    private Border Toolbar()
    {
        var bar = new WrapPanel { Margin = new Thickness(6, 4, 6, 4) };
        bar.Children.Add(Button("▶ Run All", "Run every code cell, top to bottom", () => _ = RunAllAsync()));
        bar.Children.Add(Button("■ Stop", "Stop what runs, and what waits to", Stop));
        bar.Children.Add(Button("↻ Restart", "Forget every variable and table the cells made", Restart));
        bar.Children.Add(Button("Clear Outputs", "Take every cell's response away", ClearOutputs));
        bar.Children.Add(Gap());
        bar.Children.Add(Button("+ Code", "Add a code cell at the end", () => Insert(_notebook.Cells.Count, new NotebookCell(CellKind.Code), true)));
        bar.Children.Add(Button("+ Text", "Add a Markdown text cell at the end", () => Insert(_notebook.Cells.Count, new NotebookCell(CellKind.Markdown), true)));
        bar.Children.Add(Gap());

        bar.Children.Add(Label("Language"));
        foreach (var language in NotebookLanguages.All) _language.Items.Add(language);
        _language.SelectedItem = NotebookLanguages.Find(_notebook.Language) ?? NotebookLanguages.All[0];
        _language.ToolTip      = "The language of code cells that do not choose their own";
        _language.SelectionChanged += (_, _) =>
                                      {
                                          if (_language.SelectedItem is not NotebookLanguage l || l.Id == _notebook.Language) return;
                                          foreach (var view in CellViews) view.Commit();
                                          _notebook.Language = l.Id;
                                          Fill();
                                          Changed();
                                      };
        bar.Children.Add(_language);

        bar.Children.Add(Label("Paper"));
        FillPapers();
        _motif.ToolTip      = "What the notebook is written on";
        _motif.SelectionChanged += (_, _) =>
                                   {
                                       if (!_loadingPapers && _motif.SelectedItem is NotebookMotif m && m.Key != Style.Motif.Key) ChangeStyle(m, Style.Ghostwriter);
                                   };
        bar.Children.Add(_motif);
        bar.Children.Add(Button("✎", "Edit the paper: its colours, lines, margin, inks and hand (save a tweak, or a paper of your own)", EditPaper));

        _ghost.IsChecked = Style.Ghostwriter;
        _ghost.ToolTip   = "Write responses out as if by hand";
        _ghost.Click    += (_, _) => ChangeStyle(NotebookMotif.Find(Style.Motif.Key), _ghost.IsChecked == true);
        bar.Children.Add(_ghost);

        bar.Children.Add(Label("You write in"));
        FillFonts(_codeFont, "Usual (Cascadia Mono)", _notebook.CodeFont);
        _codeFont.ToolTip = "The font you write code and text in, whatever the paper";
        _codeFont.SelectionChanged += (_, _) => ChangeFont(_codeFont, f => _notebook.CodeFont = f, _notebook.CodeFont);
        bar.Children.Add(_codeFont);

        bar.Children.Add(Label("Silo writes in"));
        FillFonts(_responseFont, "The paper's hand", _notebook.ResponseFont);
        _responseFont.ToolTip = "The font responses are written in, whatever the paper";
        _responseFont.SelectionChanged += (_, _) => ChangeFont(_responseFont, f => _notebook.ResponseFont = f, _notebook.ResponseFont);
        bar.Children.Add(_responseFont);

        var bold = new ToggleButton { Content = "B", FontWeight = FontWeights.Bold, IsChecked = _notebook.ResponseBold, Width = 24, MinHeight = 24, Margin = new Thickness(4, 0, 0, 0), ToolTip = "Write responses in bold" };
        bold.Click += (_, _) =>
                      {
                          _notebook.ResponseBold = bold.IsChecked == true;
                          ChangeStyle(NotebookMotif.Find(_notebook.Motif), Style.Ghostwriter);
                      };
        bar.Children.Add(bold);
        bar.Children.Add(Gap());

        bar.Children.Add(Button("Save", "Save the notebook (Ctrl+S)", () => Save()));
        bar.Children.Add(Button("Rename...", "Give the notebook another name", Rename));
        bar.Children.Add(Button("Export...", "Save a copy as a Jupyter notebook (.ipynb) or as Markdown (.md)", Export));
        bar.Children.Add(_status);

        var border = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) };
        border.SetResourceReference(Border.BorderBrushProperty, "Theme.Border");
        border.SetResourceReference(Border.BackgroundProperty, "Theme.BackgroundAlt");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");
        return border;
    }

    /// <summary>A font box: first the one the paper (or the app) would use, then every installed font, each shown in itself.</summary>
    private static void FillFonts(ComboBox box, string usual, string? chosen)
    {
        box.Items.Add(new ComboBoxItem { Content = usual, FontStyle = FontStyles.Italic });
        foreach (string font in NotebookStyle.InstalledFonts) box.Items.Add(new ComboBoxItem { Content = font, Tag = font, FontFamily = new FontFamily(font) });
        if (chosen is not null && !NotebookStyle.InstalledFonts.Contains(chosen, StringComparer.OrdinalIgnoreCase))
            box.Items.Add(new ComboBoxItem { Content = chosen + " (not installed)", Tag = chosen });
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Tag as string, chosen, StringComparison.OrdinalIgnoreCase)) ?? box.Items[0];
    }

    private void ChangeFont(ComboBox box, Action<string?> set, string? was)
    {
        string? font = (box.SelectedItem as ComboBoxItem)?.Tag as string;
        if (string.Equals(font, was, StringComparison.OrdinalIgnoreCase)) return;
        set(font);
        ChangeStyle(NotebookMotif.Find(_notebook.Motif), Style.Ghostwriter);
    }

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };

    internal static Button Button(string text, string tip, Action click)
    {
        var button = new Button { Content = text, ToolTip = tip, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 4, 0), MinHeight = 30, FontSize = 14 };
        button.Click += (_, _) => click();
        return button;
    }

    private static FrameworkElement Gap() => new Border { Width = 1, Margin = new Thickness(6, 3, 8, 3), Background = Brushes.Gray, Opacity = 0.4 };

    private void Status(string text) => _status.Text = text + (_kernel.Started.Count > 0 ? "  ·  running: " + string.Join(", ", _kernel.Started.Select(id => NotebookLanguages.Find(id)?.DisplayName ?? id)) : string.Empty);

    // ---- cells -------------------------------------------------------------------------------------------------------

    private IEnumerable<CellView> CellViews => _cells.Children.OfType<CellView>();

    /// <summary>Where cell <paramref name="index" /> of the notebook stands among the panel's children (after the header).</summary>
    private static int Slot(int index) => index + 1;

    internal void Insert(int index, NotebookCell cell, bool focus = false)
    {
        index = Math.Clamp(index, 0, _notebook.Cells.Count);
        _notebook.Cells.Insert(index, cell);
        var view = new CellView(this, cell);
        _cells.Children.Insert(Slot(index), view);
        Changed();
        if (focus) view.FocusEditor(true);
    }

    internal void Remove(CellView view)
    {
        int index = _notebook.Cells.IndexOf(view.Cell);
        view.Release();
        _cells.Children.Remove(view);
        _notebook.Cells.Remove(view.Cell);
        if (_notebook.Cells.Count == 0) Insert(0, new NotebookCell(CellKind.Code));
        else CellViews.ElementAtOrDefault(Math.Min(index, _notebook.Cells.Count - 1))?.FocusEditor();
        Changed();
    }

    internal void Move(CellView view, int by)
    {
        int index = _notebook.Cells.IndexOf(view.Cell), to = index + by;
        if (index < 0 || to < 0 || to >= _notebook.Cells.Count) return;

        _cells.Children.Remove(view);
        _cells.Children.Insert(Slot(to), view);
        _notebook.Cells.RemoveAt(index);
        _notebook.Cells.Insert(to, view.Cell);
        view.FocusEditor();
        Changed();
    }

    internal int IndexOf(CellView view) => _notebook.Cells.IndexOf(view.Cell);

    /// <summary>
    ///     The cell to write in after <paramref name="view" /> runs: the next one when it is an empty code cell, otherwise a new code
    ///     cell (in the same language) put right after it.
    /// </summary>
    internal CellView WriteNext(CellView view)
    {
        int index = IndexOf(view);
        if (CellViews.ElementAtOrDefault(index + 1) is { Cell: { Kind: CellKind.Code, Outputs.Count: 0 } next } nextView && string.IsNullOrWhiteSpace(next.Source)) return nextView;

        Insert(index + 1, new NotebookCell(CellKind.Code, language: view.Cell.Kind == CellKind.Code ? view.Cell.Language : null));
        return CellViews.ElementAt(index + 1);
    }

    /// <summary>Shows the controls of one cell only: the one under the mouse, else the one being written in.</summary>
    internal void UpdateChrome()
    {
        var views = CellViews.ToList();
        var shown = views.FirstOrDefault(v => v.IsMouseOver) ?? views.FirstOrDefault(v => v.IsKeyboardFocusWithin);
        foreach (var view in views) view.ShowChrome(view == shown);
    }

    /// <summary>Something in the notebook changed: it needs saving.</summary>
    internal void Changed()
    {
        if (!_dirty)
        {
            _dirty = true;
            TitleChanged?.Invoke(this, EventArgs.Empty);
        }

        PinRequested?.Invoke(this, EventArgs.Empty);
    }

    internal string LanguageOf(NotebookCell cell) => _notebook.LanguageOf(cell);

    // ---- running -----------------------------------------------------------------------------------------------------

    /// <summary>Runs one cell when its turn comes (after what runs or waits now).</summary>
    internal async Task<bool> RunAsync(CellView view)
    {
        if (view.Cell.Kind != CellKind.Code) return true;

        int generation = _generation;
        view.SetWaiting();
        await _turn.WaitAsync();
        try
        {
            if (generation != _generation || !_cells.Children.Contains(view))
            {
                view.SetIdle();
                return false;
            }

            string language = LanguageOf(view.Cell);
            view.Commit();
            view.Cell.Outputs.Clear();
            view.Cell.ExecutionCount = null;
            view.BeginRun();
            Status($"Running cell {IndexOf(view) + 1}...");

            var (ok, elapsed) = await _kernel.RunAsync(view.Cell.Source, language, output => Dispatcher.Invoke(() =>
                                                                                                                {
                                                                                                                    view.Cell.Outputs.Add(output);
                                                                                                                    view.ShowOutput(output);
                                                                                                                }));
            view.Cell.ExecutionCount = ++_runs;
            view.EndRun(ok, elapsed);
            Status(ok ? $"Cell {IndexOf(view) + 1} ran in {Seconds(elapsed)}" : $"Cell {IndexOf(view) + 1} failed");
            Changed();

            // what the cell defined is known now: the problems of the others are looked for again
            foreach (var other in CellViews) other.Relint();
            return ok;
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>Runs every code cell, top to bottom; stops at the first that fails.</summary>
    public async Task RunAllAsync()
    {
        int generation = ++_generation;
        foreach (var view in CellViews.Where(v => v.Cell.Kind == CellKind.Code).ToList())
        {
            if (generation != _generation) return;
            if (!await RunAsync(view))
            {
                if (generation == _generation) Status($"Stopped at cell {IndexOf(view) + 1}: it failed");
                return;
            }
        }

        Status("Ran every cell");
    }

    private void Stop()
    {
        _generation++;
        _kernel.Stop();
        Status("Stopped");
    }

    private void Restart() => _ = RestartAsync();

    /// <summary>Stops what runs, waits for it to end (its state is not pulled from under it), then forgets every language's state.</summary>
    private async Task RestartAsync()
    {
        _generation++;
        _kernel.Stop();
        Status("Restarting...");
        await _turn.WaitAsync();
        try
        {
            _kernel.Restart();
            _runs = 0;
            foreach (var view in CellViews)
            {
                view.SetIdle();
                view.Relint();
            }

            Status("Restarted: every variable and table is gone");
        }
        finally
        {
            _turn.Release();
        }
    }

    private void ClearOutputs()
    {
        foreach (var view in CellViews)
        {
            view.Cell.Outputs.Clear();
            view.Cell.ExecutionCount = null;
            view.ClearOutput();
        }

        Changed();
    }

    internal static string Seconds(TimeSpan elapsed) => elapsed.TotalSeconds < 1 ? $"{elapsed.TotalMilliseconds:0} ms" : $"{elapsed.TotalSeconds:0.0#} s";

    // ---- keeping it --------------------------------------------------------------------------------------------------

    /// <summary>Saves where the notebook is kept (asks for a file when it is kept nowhere yet); true when it was saved.</summary>
    public bool Save()
    {
        foreach (var view in CellViews) view.Commit();

        if (!_source.CanSave)
        {
            if (_source is UntitledNotebookSource) return SaveAsFile();
            App.Status($"{_source.Title} cannot be saved here ({_source.Location}): export a copy instead");
            return false;
        }

        try
        {
            _source.Save(_notebook);
            _dirty = false;
            TitleChanged?.Invoke(this, EventArgs.Empty);
            Status("Saved");
            return true;
        }
        catch (Exception ex)
        {
            App.Alert(ex, "Saving the notebook");
            return false;
        }
    }

    private bool SaveAsFile()
    {
        var dialog = new SaveFileDialog { Title = "Save the notebook", Filter = "Jupyter notebook (*.ipynb)|*.ipynb", FileName = _source.Title + ".ipynb", AddExtension = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return false;

        var file = new FileNotebookSource(dialog.FileName);
        try
        {
            file.Save(_notebook);
        }
        catch (Exception ex)
        {
            App.Alert(ex, "Saving the notebook");
            return false;
        }

        string oldKey = _source.Key;
        _source = file;
        NotebookDocuments.Rekey(this, oldKey);
        _dirty = false;
        TitleChanged?.Invoke(this, EventArgs.Empty);
        Status("Saved as " + file.Path);
        return true;
    }

    private void Rename()
    {
        if (!_source.CanRename)
        {
            App.Status(_source is FileNotebookSource ? "A notebook file is renamed where it is kept (Explorer, Windows)" : "This notebook cannot be renamed");
            return;
        }

        string? name = PromptDialog.Ask("Rename Notebook", "The notebook's new name:", "Rename", _source.Title);
        if (name is null || name == _source.Title) return;
        if (SiloDocuments.Problem(name) is { } problem)
        {
            App.Status(problem);
            return;
        }

        string oldKey = _source.Key;
        if (!_source.Rename(name.Trim()))
        {
            App.Status($"There is already a notebook called {name.Trim()}");
            return;
        }

        NotebookDocuments.Rekey(this, oldKey);
        TitleChanged?.Invoke(this, EventArgs.Empty);
        foreach (var view in CellViews) view.Commit();
        Fill();
    }

    private void Export()
    {
        foreach (var view in CellViews) view.Commit();

        var dialog = new SaveFileDialog
                     {
                         Title        = "Export the notebook",
                         Filter       = "Jupyter notebook (*.ipynb)|*.ipynb|Markdown (*.md)|*.md",
                         FileName     = _source.Title,
                         AddExtension = true
                     };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        try
        {
            string text = dialog.FilterIndex == 2 ? NotebookMarkdown.Write(_notebook) : Ipynb.Write(_notebook);
            System.IO.File.WriteAllText(dialog.FileName, text);
            App.Status("Exported " + System.IO.Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            App.Alert(ex, "Exporting the notebook");
        }
    }

    /// <summary>A command made of an action (for key bindings).</summary>
    internal sealed class Relay(Action action) : ICommand
    {
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => action();

        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }
    }
}

/// <summary>
///     One cell of a <see cref="NotebookView" /> on the paper: in the gutter left of the margin its run count (and, on hover, a run
///     button); right of it the text, then the response; a blank line after. The cell's controls (kind, language, moves) float at its
///     top right while the mouse is over it, so the page stays a page.
/// </summary>
internal sealed class CellView : Grid
{
    private readonly NotebookView _owner;
    private readonly NotebookStyle _style;
    private readonly TextEditor   _editor;
    private readonly Border       _rendered = new() { Cursor = Cursors.IBeam, Background = Brushes.Transparent };
    private readonly OutputView   _output;
    private readonly TextBlock    _count;
    private readonly TextBlock    _timing;
    private readonly Button       _run;
    private readonly FrameworkElement _chrome;
    private readonly ComboBox     _language = new() { MinWidth = 150, FontSize = 14, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 6, 0) };
    private          CodeAssist?  _assist;
    private          bool         _editingText;
    private          bool         _selecting;

    public CellView(NotebookView owner, NotebookCell cell)
    {
        _owner = owner;
        _style = owner.Style;
        Cell   = cell;
        double lh = _style.LineHeight;
        var muted = _style.Brush(_style.Motif.Muted);

        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_style.MarginX) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Margin     = new Thickness(0, 0, 16, lh); // a blank line after each cell
        Background = Brushes.Transparent;         // so the mouse finds it between its lines

        _editor = new TextEditor
                  {
                      Text                          = cell.Source,
                      FontFamily                    = _style.CodeFont,
                      FontSize                      = NotebookStyle.CodeSize,
                      ShowLineNumbers               = false,
                      WordWrap                      = true,
                      VerticalScrollBarVisibility   = ScrollBarVisibility.Disabled,
                      HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                      Background                    = Brushes.Transparent,
                      Foreground                    = _style.Brush(_style.Motif.Ink),
                      Padding                       = new Thickness(0),
                      MinHeight                     = lh
                  };
        _editor.TextArea.Caret.CaretBrush            = _style.Brush(_style.Motif.Ink);
        _editor.TextArea.SelectionBrush              = _style.Brush(Color.FromArgb(0x55, _style.Motif.Response.R, _style.Motif.Response.G, _style.Motif.Response.B));
        _editor.TextArea.SelectionForeground         = null;
        _editor.TextArea.SelectionBorder             = null;
        _editor.Options.EnableHyperlinks             = false;
        _editor.Options.ConvertTabsToSpaces          = true;
        _editor.Options.IndentationSize              = 4;
        _editor.Options.HighlightCurrentLine         = false;
        _editor.TextChanged += (_, _) =>
                               {
                                   if (Cell.Source == _editor.Text) return;
                                   Cell.Source = _editor.Text;
                                   _owner.Changed();
                               };
        _editor.PreviewKeyDown    += OnKey;
        _editor.LostKeyboardFocus += (_, _) =>
                                     {
                                         if (Cell.Kind == CellKind.Markdown && _editingText && !IsKeyboardFocusWithin) ShowText();
                                     };

        _output = new OutputView(_style);

        // the gutter: run count, the run button on hover, how long it took
        _count  = new TextBlock { FontFamily = _style.CodeFont, FontSize = 11, Foreground = muted, Height = lh, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 14, 0) };
        _timing = new TextBlock { FontSize = 10, Foreground = muted, Height = lh, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 14, 0), Visibility = Visibility.Collapsed };
        _run    = new Button
                  {
                      Content = "▶", ToolTip = "Run the cell and write on in the next (Shift+Enter; Ctrl+Enter runs it and stays)", Width = 32, Height = Math.Min(30, lh * 2 - 2),
                      Padding = new Thickness(0), FontSize = 15, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                      Margin = new Thickness(0, 0, 10, 0), Visibility = Visibility.Hidden
                  };
        _run.Click += (_, _) => Run(advance: true);
        var gutter = new StackPanel();
        gutter.Children.Add(_count);
        gutter.Children.Add(new Border { Height = lh * 2, Child = _run }); // whole lines, so the gutter keeps to the lines
        gutter.Children.Add(_timing);
        Children.Add(gutter);

        // the page: the text, then the response, each kept to the lines
        var page = new StackPanel();
        page.Children.Add(new LineSnap(_editor, lh));
        page.Children.Add(new LineSnap(_rendered, lh));
        page.Children.Add(new LineSnap(_output, lh));
        SetColumn(page, 1);
        Children.Add(page);

        _chrome = Chrome();
        SetColumn(_chrome, 1);
        Children.Add(_chrome);

        _rendered.MouseLeftButtonDown += (_, e) =>
                                         {
                                             if (e.ClickCount == 2) EditText();
                                         };
        MouseEnter += (_, _) => _owner.UpdateChrome();
        MouseLeave += (_, _) => _owner.UpdateChrome();
        IsKeyboardFocusWithinChanged += (_, _) => _owner.UpdateChrome();
        CommandManager.AddPreviewExecutedHandler(_editor.TextArea, OnPasting);

        _output.AddRange(cell.Outputs);
        ShowCount();
        Arrange();
    }

    public NotebookCell Cell { get; }

    /// <summary>Shows or hides the cell's controls (the notebook shows one cell's at a time: <see cref="NotebookView.UpdateChrome" />).</summary>
    internal void ShowChrome(bool show)
    {
        _chrome.Visibility = show ? Visibility.Visible : Visibility.Hidden;
        _run.Visibility    = show && Cell.Kind == CellKind.Code ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>The cell's controls: kind and language, move, add, duplicate, delete. They float over the top right of the cell.</summary>
    private FrameworkElement Chrome()
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Hidden };

        _language.Items.Add("Text (Markdown)");
        foreach (var language in NotebookLanguages.All) _language.Items.Add(language);
        SelectLanguage();
        _language.SelectionChanged += (_, _) => OnLanguagePicked();
        bar.Children.Add(_language);
        bar.Children.Add(Small("▲", "Move the cell up", () => _owner.Move(this, -1)));
        bar.Children.Add(Small("▼", "Move the cell down", () => _owner.Move(this, 1)));
        bar.Children.Add(Small("+", "Add a code cell below", () => _owner.Insert(_owner.IndexOf(this) + 1, new NotebookCell(CellKind.Code), true)));
        bar.Children.Add(Small("⧉", "Duplicate the cell", Duplicate));
        bar.Children.Add(Small("✕", "Delete the cell", () => _owner.Remove(this)));

        var border = new Border { Child = bar, Padding = new Thickness(3), CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        border.SetResourceReference(Border.BackgroundProperty, "Theme.BackgroundAlt");
        border.Visibility = Visibility.Hidden;
        bar.Visibility    = Visibility.Visible;
        return border;
    }

    private static Button Small(string text, string tip, Action click)
    {
        var button = new Button { Content = text, ToolTip = tip, Width = 34, Height = 32, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), FontSize = 16 };
        button.Click += (_, _) => click();
        return button;
    }

    private void SelectLanguage()
    {
        _selecting = true;
        _language.SelectedIndex = Cell.Kind == CellKind.Markdown ? 0 : 1 + NotebookLanguages.All.ToList().FindIndex(l => l.Id == _owner.LanguageOf(Cell));
        _selecting = false;
    }

    private void OnLanguagePicked()
    {
        if (_selecting) return;

        if (_language.SelectedIndex == 0)
        {
            if (Cell.Kind == CellKind.Markdown) return;
            Cell.Kind     = CellKind.Markdown;
            Cell.Language = null;
            Cell.Outputs.Clear();
            Cell.ExecutionCount = null;
            _output.Clear();
        }
        else if (_language.SelectedItem is NotebookLanguage language)
        {
            Cell.Kind = CellKind.Code;
            // the notebook's own language is left unsaid, so changing the notebook's changes the cell
            Cell.Language = language.Id == _owner.Notebook.Language ? null : language.Id;
        }

        _owner.Changed();
        ShowCount();
        Arrange();
    }

    /// <summary>Shows the cell as its kind wants: code in the editor (with its help); Markdown written out (or in the editor while edited).</summary>
    private void Arrange()
    {
        bool code = Cell.Kind == CellKind.Code;
        _output.Visibility = code ? Visibility.Visible : Visibility.Collapsed;
        _editor.SyntaxHighlighting = code ? NotebookHighlighting.For(NotebookLanguages.Find(_owner.LanguageOf(Cell)), _style.Motif.Dark) : NotebookHighlighting.MarkdownFor(_style.Motif.Dark);

        if (code)
        {
            _assist ??= CodeAssist.Attach(_editor, () => Cell.Kind == CellKind.Code ? _owner.LanguageOf(Cell) : null, _owner.Kernel.Assist);
            _assist.Relint();
        }
        else
        {
            _assist?.Detach();
            _assist = null;
        }

        if (code || _editingText || string.IsNullOrWhiteSpace(Cell.Source))
        {
            _editor.Visibility   = Visibility.Visible;
            _rendered.Visibility = Visibility.Collapsed;
            _editingText         = !code;
        }
        else
        {
            ShowText();
        }

        _owner.UpdateChrome();
    }

    private void ShowText()
    {
        _editingText         = false;
        _rendered.Child      = MarkdownView.Build(Cell.Source, _style, Cell.Attachments);
        _rendered.Visibility = Visibility.Visible;
        _editor.Visibility   = Visibility.Collapsed;
    }

    private void EditText()
    {
        _editingText         = true;
        _editor.Visibility   = Visibility.Visible;
        _rendered.Visibility = Visibility.Collapsed;
        FocusEditor(true);
    }

    public void FocusEditor(bool atEnd = false)
    {
        if (Cell.Kind == CellKind.Markdown && !_editingText) EditText();

        Dispatcher.BeginInvoke(() =>
                               {
                                   _editor.Focus();
                                   Keyboard.Focus(_editor.TextArea);
                                   if (atEnd) _editor.CaretOffset = _editor.Document.TextLength;
                                   BringIntoView();
                               }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Takes what the editor holds into the cell (before a save).</summary>
    public void Commit()
    {
        Cell.Source = _editor.Text;
        // pictures whose reference was deleted go with it
        foreach (string name in Cell.Attachments.Keys.Where(k => !Cell.Source.Contains("attachment:" + k, StringComparison.Ordinal) &&
                                                                  !Cell.Source.Contains("attachment:" + Uri.EscapeDataString(k), StringComparison.Ordinal)).ToList())
            Cell.Attachments.Remove(name);
    }

    /// <summary>Looks for problems in the code again (what the notebook defined changed).</summary>
    public void Relint() => _assist?.Relint();

    /// <summary>The cell leaves the page: its help stops.</summary>
    public void Release()
    {
        _assist?.Detach();
        _assist = null;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (e.Key == Key.Enter && modifiers == ModifierKeys.Shift)
        {
            e.Handled = true;
            Run(advance: true);
        }
        else if (e.Key == Key.Enter && modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            Run(advance: false);
        }
        else if (e.Key == Key.Enter && modifiers == ModifierKeys.Alt || e.SystemKey == Key.Enter && modifiers == ModifierKeys.Alt)
        {
            e.Handled = true;
            Run(advance: true);
        }
        else if (e.Key == Key.Escape && Cell.Kind == CellKind.Markdown)
        {
            e.Handled = true;
            ShowText();
        }
    }

    /// <summary>
    ///     Runs the cell (a Markdown cell: shows it written out). With <paramref name="advance" />, the caret first moves to the cell to
    ///     write in next (<see cref="NotebookView.WriteNext" />), so it is never left over the response.
    /// </summary>
    private void Run(bool advance)
    {
        if (advance) _owner.WriteNext(this).FocusEditor();

        if (Cell.Kind == CellKind.Markdown) ShowText();
        else _ = _owner.RunAsync(this);
    }

    private void Duplicate()
    {
        Commit();
        var copy = new NotebookCell(Cell.Kind, Cell.Source, Cell.Language);
        foreach (var (name, attachment) in Cell.Attachments) copy.Attachments[name] = attachment;
        _owner.Insert(_owner.IndexOf(this) + 1, copy, true);
    }

    // ---- pasting pictures --------------------------------------------------------------------------------------------

    /// <summary>
    ///     Pasting a picture (or a picture file): a Markdown cell takes it as an attachment at the caret; an empty code cell becomes a
    ///     Markdown cell holding it; any other code cell gets a Markdown cell under it holding it.
    /// </summary>
    private void OnPasting(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste || PastedImage() is not { } image) return;
        e.Handled = true;

        if (Cell.Kind == CellKind.Markdown)
        {
            _editor.Document.Replace(_editor.SelectionStart, _editor.SelectionLength, Attach(Cell, image));
            return;
        }

        if (string.IsNullOrWhiteSpace(_editor.Text))
        {
            _language.SelectedIndex = 0; // a Markdown cell now (OnLanguagePicked)
            _editor.Text            = Attach(Cell, image);
            Commit();
            ShowText();
            _owner.WriteNext(this).FocusEditor();
            return;
        }

        var cell = new NotebookCell(CellKind.Markdown);
        cell.Source = Attach(cell, image);
        _owner.Insert(_owner.IndexOf(this) + 1, cell);
    }

    /// <summary>Keeps the picture in the cell and gives the Markdown that shows it.</summary>
    private string Attach(NotebookCell cell, (string Mime, string Extension, byte[] Data) image)
    {
        string name = "image1" + image.Extension;
        for (int n = 2; cell.Attachments.ContainsKey(name); n++) name = $"image{n}{image.Extension}";
        cell.Attachments[name] = new CellAttachment(image.Mime, image.Data);
        _owner.Changed();
        return $"![{System.IO.Path.GetFileNameWithoutExtension(name)}](attachment:{name})";
    }

    private static readonly Dictionary<string, string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
                                                                    {
                                                                        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif",
                                                                        [".bmp"] = "image/bmp"
                                                                    };

    /// <summary>The picture on the clipboard: a picture file copied in Explorer, PNG data, or a bitmap (kept as PNG); null for none.</summary>
    private static (string Mime, string Extension, byte[] Data)? PastedImage()
    {
        try
        {
            if (Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList().Cast<string>().FirstOrDefault() is { } file &&
                ImageTypes.TryGetValue(System.IO.Path.GetExtension(file), out string? mime) && System.IO.File.Exists(file))
            {
                string extension = System.IO.Path.GetExtension(file).ToLowerInvariant();
                return (mime, extension == ".jpeg" ? ".jpg" : extension, System.IO.File.ReadAllBytes(file));
            }

            if (Clipboard.GetData("PNG") is System.IO.MemoryStream png) return ("image/png", ".png", png.ToArray());

            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } bitmap)
            {
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using var stream = new System.IO.MemoryStream();
                encoder.Save(stream);
                return ("image/png", ".png", stream.ToArray());
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.IO.IOException or UnauthorizedAccessException)
        {
            App.Status("The picture could not be pasted: " + ex.Message);
        }

        return null;
    }

    // ---- run states --------------------------------------------------------------------------------------------------

    public void SetWaiting()
    {
        _count.Text    = "[ ]";
        _count.ToolTip = "Waiting to run";
    }

    public void SetIdle() => ShowCount();

    public void BeginRun()
    {
        _count.Text        = "[*]";
        _count.ToolTip     = "Running";
        _run.IsEnabled     = false;
        _timing.Visibility = Visibility.Collapsed;
        _output.Clear();
    }

    public void EndRun(bool ok, TimeSpan elapsed)
    {
        _run.IsEnabled     = true;
        _timing.Text       = (ok ? "✓ " : "✗ ") + NotebookView.Seconds(elapsed);
        _timing.Visibility = Visibility.Visible;
        ShowCount();
    }

    public void ShowOutput(CellOutput output) => _output.Add(output);

    public void ClearOutput()
    {
        _output.Clear();
        _timing.Visibility = Visibility.Collapsed;
        ShowCount();
    }

    private void ShowCount()
    {
        _count.Text    = Cell.Kind == CellKind.Code ? Cell.ExecutionCount is { } n ? $"[{n}]" : "[ ]" : string.Empty;
        _count.ToolTip = Cell.ExecutionCount is { } m ? $"Run {m} of this notebook" : "Not run yet";
    }
}
