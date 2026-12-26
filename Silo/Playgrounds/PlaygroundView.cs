using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using Silo.Model;
using Silo.Ui.Documents;
using Silo.Ui.Windows;

namespace Silo.Notebooks;

/// <summary>
///     A playground in a document tab: code on the left, what it output on the right. Unlike a notebook it keeps no state: every run
///     starts afresh with the whole text, so what is shown is always what the text does. With Auto-run on it runs by itself a moment
///     after typing stops (stopped after <see cref="AutoRunLimit" />, so a loop typed halfway does not run away).
/// </summary>
/// <remarks>F5 or Ctrl+Enter runs, Shift+F5 stops, Ctrl+S saves. A playground grown into something to keep becomes a notebook (To Notebook).</remarks>
public sealed class PlaygroundView : Grid, IDocumentContent, IDocumentCloseGuard
{
    /// <summary>How long a run started by typing may take.</summary>
    public static readonly TimeSpan AutoRunLimit = TimeSpan.FromSeconds(10);

    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New");

    private readonly TextEditor      _editor;
    private readonly OutputView      _output   = new(new NotebookStyle(NotebookMotif.Plain, false)) { Margin = new Thickness(10, 6, 10, 10) };
    private readonly TextBlock       _status   = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly ComboBox        _language = new() { MinWidth = 120, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
    private readonly CheckBox        _auto     = new() { Content = "Auto-run", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private          NotebookKernel  _kernel   = new();
    private readonly CodeAssist      _assist;
    private          bool            _dirty;
    private          int             _run; // which run is current: output from an older one is dropped

    public PlaygroundView(OpenSilo? silo, Playground playground)
    {
        Silo       = silo;
        Playground = playground;
        Key        = PlaygroundDocuments.KeyOf(silo, playground.Name);
        this.SetResourceReference(BackgroundProperty, "Theme.Background");

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(55, GridUnitType.Star), MinWidth = 160 });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(45, GridUnitType.Star), MinWidth = 160 });

        var toolbar = Toolbar();
        SetColumnSpan(toolbar, 3);
        Children.Add(toolbar);

        _editor = new TextEditor
                  {
                      Text                          = playground.Code,
                      FontFamily                    = Mono,
                      FontSize                      = 13,
                      ShowLineNumbers               = true,
                      Padding                       = new Thickness(4),
                      HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                      VerticalScrollBarVisibility   = ScrollBarVisibility.Auto
                  };
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.SetResourceReference(Control.BackgroundProperty, "Theme.Background");
        _editor.SetResourceReference(Control.ForegroundProperty, "Theme.Text");
        _editor.SetResourceReference(TextEditor.LineNumbersForegroundProperty, "Theme.TextMuted");
        _editor.TextChanged += (_, _) =>
                               {
                                   Playground.Code = _editor.Text;
                                   Changed();
                                   if (_auto.IsChecked == true)
                                   {
                                       _debounce.Stop();
                                       _debounce.Start();
                                   }
                               };
        _assist = CodeAssist.Attach(_editor, () => Playground.Language, language => _kernel.Assist(language));
        SetRow(_editor, 1);
        Children.Add(_editor);

        var splitter = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        splitter.SetResourceReference(BackgroundProperty, "Theme.Border");
        SetRow(splitter, 1);
        SetColumn(splitter, 1);
        Children.Add(splitter);

        var outputScroll = new ScrollViewer { Content = _output, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        SetRow(outputScroll, 1);
        SetColumn(outputScroll, 2);
        Children.Add(outputScroll);

        _debounce.Tick += (_, _) =>
                          {
                              _debounce.Stop();
                              _ = RunAsync(true);
                          };

        InputBindings.Add(new KeyBinding(new NotebookView.Relay(() => _ = RunAsync(false)), System.Windows.Input.Key.F5, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new NotebookView.Relay(() => _ = RunAsync(false)), System.Windows.Input.Key.Enter, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new NotebookView.Relay(Stop), System.Windows.Input.Key.F5, ModifierKeys.Shift));
        InputBindings.Add(new KeyBinding(new NotebookView.Relay(() => Save()), System.Windows.Input.Key.S, ModifierKeys.Control));

        ApplyLanguage();
        Status(silo is null ? "Not kept in a Silo: save it into one, or turn it into a notebook" : "Ready: F5 runs");
        // the first look shows what it does
        if (playground.AutoRun && !string.IsNullOrWhiteSpace(playground.Code)) Loaded += FirstRun;
    }

    private void FirstRun(object sender, RoutedEventArgs e)
    {
        Loaded -= FirstRun;
        _ = RunAsync(true);
    }

    public OpenSilo?  Silo       { get; }
    public Playground Playground { get; }
    public string     Key        { get; private set; }

    // ---- IDocumentContent, IDocumentCloseGuard ---------------------------------------------------------------------

    public event EventHandler? PinRequested;
    public event EventHandler? TitleChanged;

    public string DocumentTitle => Playground.Name + (_dirty ? " •" : string.Empty);

    public bool ConfirmClose()
    {
        if (!_dirty || Silo is null) return true; // an untitled playground is scratch: closing it lets it go

        var answer = MessageBox.Show(Window.GetWindow(this)!, $"Save the changes to {Playground.Name}?", "Playground", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch
               {
                   MessageBoxResult.Yes => Save(),
                   MessageBoxResult.No  => true,
                   _                    => false
               };
    }

    internal void Release()
    {
        _debounce.Stop();
        _run++;
        _assist.Detach();
        _kernel.Dispose();
    }

    /// <summary>The stored playground was renamed (from the Explorer).</summary>
    internal void Renamed(string name)
    {
        string oldKey = Key;
        Playground.Name = name;
        Key             = PlaygroundDocuments.KeyOf(Silo, name);
        PlaygroundDocuments.Rekey(this, oldKey, Key);
        TitleChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- toolbar ---------------------------------------------------------------------------------------------------

    private Border Toolbar()
    {
        var bar = new WrapPanel { Margin = new Thickness(6, 4, 6, 4) };
        foreach (var language in NotebookLanguages.Runnable) _language.Items.Add(language);
        _language.SelectedItem      = NotebookLanguages.Find(Playground.Language) ?? NotebookLanguages.Runnable[0];
        _language.ToolTip           = "What the playground is written in";
        _language.SelectionChanged += (_, _) =>
                                      {
                                          if (_language.SelectedItem is not NotebookLanguage l || l.Id == Playground.Language) return;
                                          bool sample = string.IsNullOrWhiteSpace(_editor.Text) || _editor.Text == Playground.Sample(Playground.Language);
                                          Playground.Language = l.Id;
                                          ApplyLanguage();
                                          if (sample) _editor.Text = Playground.Sample(l.Id); // the example follows; what the person wrote stays
                                          Changed();
                                          if (_auto.IsChecked == true) _ = RunAsync(true);
                                      };
        bar.Children.Add(_language);
        bar.Children.Add(NotebookView.Button("▶ Run", "Run the whole text afresh (F5, Ctrl+Enter)", () => _ = RunAsync(false)));
        bar.Children.Add(NotebookView.Button("■ Stop", "Stop the run (Shift+F5)", Stop));
        _auto.IsChecked = Playground.AutoRun;
        _auto.ToolTip   = $"Run by itself a moment after typing stops (such a run is stopped after {AutoRunLimit.TotalSeconds:0} s)";
        _auto.Click    += (_, _) =>
                          {
                              Playground.AutoRun = _auto.IsChecked == true;
                              Changed();
                          };
        bar.Children.Add(_auto);
        bar.Children.Add(NotebookView.Button("Clear", "Clear the output", () => _output.Clear()));
        bar.Children.Add(NotebookView.Button("Save", "Keep the playground in the Silo (Ctrl+S)", () => Save()));
        bar.Children.Add(NotebookView.Button("To Notebook", "Make a notebook of it: the code as its first cell", ToNotebook));
        bar.Children.Add(_status);

        var border = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) };
        border.SetResourceReference(Border.BorderBrushProperty, "Theme.Border");
        border.SetResourceReference(Border.BackgroundProperty, "Theme.BackgroundAlt");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");
        return border;
    }

    private void ApplyLanguage() => _editor.SyntaxHighlighting = NotebookHighlighting.For(NotebookLanguages.Find(Playground.Language));

    private void Status(string text) => _status.Text = text;

    private void Changed()
    {
        if (!_dirty)
        {
            _dirty = true;
            TitleChanged?.Invoke(this, EventArgs.Empty);
        }

        PinRequested?.Invoke(this, EventArgs.Empty);
    }

    // ---- running ---------------------------------------------------------------------------------------------------

    /// <summary>Runs the whole text in a fresh kernel; a run started while one runs replaces it.</summary>
    private async Task RunAsync(bool automatic)
    {
        int run = ++_run;
        _debounce.Stop();

        // afresh: the last run's state (and the run itself, if it is still going) is let go
        var old = _kernel;
        old.Stop();
        _kernel = new NotebookKernel { Timeout = automatic ? AutoRunLimit : null };
        if (Silo is not null) _kernel.Globals["silo"] = Silo;
        _kernel.Globals["app"] = global::Silo.Scripting.SiloApi.Instance; // the whole app: Silos, items, commands, tools (see SiloApi)
        _ = Task.Run(async () =>
                     {
                         // let the old run end (it was asked to stop) before its state is thrown away under it
                         for (int i = 0; i < 150 && old.IsBusy; i++) await Task.Delay(200);
                         try
                         {
                             old.Dispose();
                         }
                         catch (Exception ex)
                         {
                             Serilog.Log.Debug(ex, "A playground's old run did not close cleanly");
                         }
                     });

        var kernel = _kernel;
        var pending = new List<CellOutput>();
        Status(automatic ? "Running (as you type)..." : "Running...");

        var (ok, elapsed) = await kernel.RunAsync(_editor.Text, Playground.Language, output =>
                                                                                     {
                                                                                         lock (pending) pending.Add(output);
                                                                                     });
        if (run != _run) return; // a newer run has the output

        _output.Clear();
        lock (pending) _output.AddRange(pending);
        if (!_output.HasOutput) _output.Add(new CellOutput(OutputKind.Text, ok ? "(no output)" : "(failed, with nothing to say)"));
        Status((ok ? "✓ " : "✗ ") + NotebookView.Seconds(elapsed) + (automatic ? "  ·  as you type" : string.Empty));
    }

    private void Stop()
    {
        _debounce.Stop();
        _kernel.Stop();
        Status("Stopped");
    }

    // ---- keeping ---------------------------------------------------------------------------------------------------

    public bool Save()
    {
        if (Silo is null)
        {
            App.Status("This playground is not in a Silo: open one to keep playgrounds, or make it a notebook");
            return false;
        }

        try
        {
            SiloDocuments.Save(Silo, SiloDocumentKind.Playgrounds, Playground.Name, Playground.ToJson());
            _dirty = false;
            TitleChanged?.Invoke(this, EventArgs.Empty);
            Status("Saved");
            return true;
        }
        catch (Exception ex)
        {
            App.Alert(ex, "Saving the playground");
            return false;
        }
    }

    private void ToNotebook() => NotebookDocuments.FromCode(Playground.Name.Replace("Playground", "Notebook", StringComparison.OrdinalIgnoreCase), Playground.Language, _editor.Text);
}
