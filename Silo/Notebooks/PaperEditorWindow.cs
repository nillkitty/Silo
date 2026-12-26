using System.Windows.Controls;
using System.Windows.Media;
using Silo.Ui.Windows;

namespace Silo.Notebooks;

/// <summary>
///     Notebook ▸ Paper ▸ Edit: every property of a paper (its colour, lines, margin, inks and the hand responses are written in), with a
///     preview that follows as they change. A built-in paper is saved as tweaked (and can be reset to how it comes); Save as New makes a
///     paper of one's own from what is shown. Plain follows the app's theme, so it is only ever the start of a new one.
/// </summary>
public sealed class PaperEditorWindow : Window
{
    private readonly PaperTheme _theme;
    private readonly bool       _builtIn;
    private readonly Border     _preview = new() { BorderThickness = new Thickness(1), MinWidth = 380 };
    private readonly TextBlock  _problem = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    /// <summary>The key of the paper that was saved (to switch the notebook to it); null when nothing was.</summary>
    public string? SavedKey { get; private set; }

    private PaperEditorWindow(NotebookMotif motif)
    {
        _theme   = PaperTheme.From(motif.Resolved());
        _builtIn = PaperThemes.IsBuiltIn(motif.Key);

        Title                 = "Paper: " + motif.Name;
        Width                 = 900;
        SizeToContent         = SizeToContent.Height;
        ResizeMode            = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar         = false;
        Owner                 = Application.Current?.MainWindow;
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        this.SetResourceReference(BackgroundProperty, "Theme.Background");
        this.SetResourceReference(ForegroundProperty, "Theme.Text");

        var form = new StackPanel { Margin = new Thickness(0, 0, 16, 0), MinWidth = 380 };
        form.Children.Add(Row("Name", Text(_theme.Name, v => _theme.Name = v)));
        form.Children.Add(Row("Description", Text(_theme.Description, v => _theme.Description = v)));
        form.Children.Add(Heading("The paper"));
        form.Children.Add(Row("Paper", ColorBox(_theme.Paper, v => _theme.Paper = v ?? "#FFFFFF", optional: false)));
        form.Children.Add(Row("Stripes", ColorBox(_theme.Stripe, v => _theme.Stripe = v), "Every other line filled (a ledger)"));
        form.Children.Add(Row("Rules", ColorBox(_theme.Rule, v => _theme.Rule = v), "A line under every line of text"));
        form.Children.Add(Row("Grid", ColorBox(_theme.Grid, v => _theme.Grid = v), "Squares a line high (graph paper)"));
        form.Children.Add(Row("Margin line", ColorBox(_theme.Margin, v => _theme.Margin = v)));
        form.Children.Add(Row(string.Empty, Check("Dashed", _theme.MarginDashed, v => _theme.MarginDashed = v), Check("Double", _theme.MarginDouble, v => _theme.MarginDouble = v)));
        form.Children.Add(Heading("The ink"));
        form.Children.Add(Row("Code", ColorBox(_theme.Ink, v => _theme.Ink = v ?? "#000000", optional: false), "The text written in the cells"));
        form.Children.Add(Row("Responses", ColorBox(_theme.Response, v => _theme.Response = v ?? "#2A4D9B", optional: false), "What running a cell writes back"));
        form.Children.Add(Row("Muted", ColorBox(_theme.Muted, v => _theme.Muted = v ?? "#808080", optional: false), "Run counts, table headers, notes"));
        form.Children.Add(Row("Errors", ColorBox(_theme.Error, v => _theme.Error = v ?? "#C62828", optional: false)));
        form.Children.Add(Row("Response hand", FontBox(), "The font responses are written in (fallbacks after commas)"));
        form.Children.Add(Row(string.Empty, Check("Dark paper (code coloured for a dark page)", _theme.Dark, v => _theme.Dark = v)));
        form.Children.Add(_problem);

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        bool plain = motif.Key == NotebookMotif.Plain.Key;
        if (!plain) buttons.Children.Add(Button(_builtIn ? "Save" : "Save", "Keep the changes to this paper", Save));
        buttons.Children.Add(Button("Save as New...", "Make a paper of your own from what is shown", SaveAsNew));
        if (_builtIn && !plain && PaperThemes.IsTweaked(motif.Key)) buttons.Children.Add(Button("Reset", "Take the paper back to how it comes", Reset));
        if (!_builtIn) buttons.Children.Add(Button("Delete", "Delete this paper of yours", Delete));
        buttons.Children.Add(Button("Close", "Close without saving", Close));
        if (plain)
        {
            var note = new TextBlock { Text = "Plain follows the app's theme: change it here and Save as New to keep a paper of its colours.", TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 6, 0, 0) };
            form.Children.Add(note);
        }

        form.Children.Add(buttons);

        var right = new StackPanel();
        right.Children.Add(Heading("Preview"));
        _preview.SetResourceReference(Border.BorderBrushProperty, "Theme.Border");
        right.Children.Add(_preview);

        var root = new Grid { Margin = new Thickness(16) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(form);
        Grid.SetColumn(right, 1);
        root.Children.Add(right);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        Preview();
    }

    /// <summary>Edits <paramref name="motif" />; returns the key of the paper saved (the notebook switches to it), or null.</summary>
    public static string? Edit(NotebookMotif motif)
    {
        var window = new PaperEditorWindow(motif);
        window.ShowDialog();
        return window.SavedKey;
    }

    // ---- the preview -------------------------------------------------------------------------------------------

    /// <summary>A page of a notebook on the paper as it is now: a header, a cell, its response, a table and an error.</summary>
    private void Preview()
    {
        var style = new NotebookStyle(_theme.ToMotif() with { Key = "preview" }, false);
        double lh = style.LineHeight;
        var page = new StackPanel { Margin = new Thickness(style.MarginX, 0, 12, 0) };

        TextBlock Line(string text, Color color, FontFamily font, double size, FontWeight? weight = null) =>
            new()
            {
                Text = text, Foreground = style.Brush(color), FontFamily = font, FontSize = size, FontWeight = weight ?? FontWeights.Normal, Height = lh,
                LineHeight = lh, LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Height = lh * 2 };
        var title = Line(_theme.Name.Length > 0 ? _theme.Name : "notebook1", style.Motif.Ink, style.ResponseFont, Math.Min(22, lh * 1.3), FontWeights.Bold);
        title.Height = title.LineHeight = lh * 2;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new Thickness(0, 0, 40, 0);
        header.Children.Add(title);
        var language = Line("C#", style.Motif.Ink, style.ResponseFont, Math.Min(20, lh * 1.15));
        language.Height = language.LineHeight = lh * 2;
        header.Children.Add(language);

        page.Children.Add(new Border { Child = header, Height = lh * 2, BorderThickness = new Thickness(0, 0, 0, 1.5), BorderBrush = style.Brush(style.Motif.Ink), Margin = new Thickness(-style.MarginX, 0, -12, lh), Padding = new Thickness(style.MarginX, 0, 0, 0) });
        page.Children.Add(Line("4 + 3", style.Motif.Ink, style.CodeFont, NotebookStyle.CodeSize));
        page.Children.Add(Line("7", style.Motif.Response, style.ResponseFont, style.ResponseSize, style.ResponseWeight));
        page.Children.Add(new Border { Height = lh });
        page.Children.Add(Line("System.DateTime.Now", style.Motif.Ink, style.CodeFont, NotebookStyle.CodeSize));
        page.Children.Add(Line(DateTime.Now.ToString("MMM dd yyyy hh:mm:ss tt"), style.Motif.Response, style.ResponseFont, style.ResponseSize, style.ResponseWeight));
        page.Children.Add(new Border { Height = lh });
        page.Children.Add(Line("parts.*", style.Motif.Ink, style.CodeFont, NotebookStyle.CodeSize));
        var columns = Line("Kind     Name      Type", style.Motif.Muted, style.ResponseFont, style.ResponseSize, style.ResponseWeight);
        columns.TextDecorations = TextDecorations.Underline;
        page.Children.Add(columns);
        page.Children.Add(Line("Property Count     int", style.Motif.Response, style.ResponseFont, style.ResponseSize, style.ResponseWeight));
        page.Children.Add(Line("Method   Add       void", style.Motif.Response, style.ResponseFont, style.ResponseSize, style.ResponseWeight));
        page.Children.Add(new Border { Height = lh });
        page.Children.Add(Line("int broken = \"text\";", style.Motif.Ink, style.CodeFont, NotebookStyle.CodeSize));
        page.Children.Add(Line("error CS0029: Cannot implicitly convert type 'string' to 'int'", style.Motif.Error, style.ResponseFont, style.ResponseSize, style.ResponseWeight));
        page.Children.Add(new Border { Height = lh * 2 });

        _preview.Child = new PaperPanel(style) { Child = page };
    }

    // ---- the form ------------------------------------------------------------------------------------------------

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) };

    private static FrameworkElement Row(string label, params FrameworkElement[] editors) => Row(label, null, editors);

    private static FrameworkElement Row(string label, FrameworkElement editor, string tip) => Row(label, tip, [editor]);

    private static FrameworkElement Row(string label, string? tip, FrameworkElement[] editors)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var text = new TextBlock { Text = label, Width = 110, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
        DockPanel.SetDock(text, Dock.Left);
        row.Children.Add(text);
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var e in editors) line.Children.Add(e);
        row.Children.Add(line);
        if (tip is not null) row.ToolTip = tip;
        return row;
    }

    private FrameworkElement Text(string value, Action<string> set)
    {
        var box = new TextBox { Text = value, Width = 240 };
        box.TextChanged += (_, _) =>
                           {
                               set(box.Text.Trim());
                               Preview();
                           };
        return box;
    }

    private FrameworkElement Check(string label, bool value, Action<bool> set)
    {
        var box = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 0, 12, 0) };
        box.Click += (_, _) =>
                     {
                         set(box.IsChecked == true);
                         Preview();
                     };
        return box;
    }

    /// <summary>The swatches offered for any colour: the project palette, then paper and ink tones.</summary>
    private static readonly string[] Swatches =
    [
        "#FF9999", "#FF3333", "#FFAF25", "#FFFF33", "#99FF99", "#99FFFF", "#66B2FF", "#3333FF", "#7F00FF", "#FF00FF", "#FF0080",
        "#FFFFFF", "#FCFBF5", "#FFF6B3", "#BCD4EC", "#E58A8C", "#8C96A3", "#2A4D9B", "#0B6E4F", "#1F2933", "#161616", "#050505", "#123E73", "#000000"
    ];

    /// <summary>A colour: its hex (empty for none, when <paramref name="optional" />), a swatch, and a menu of ready colours.</summary>
    private FrameworkElement ColorBox(string? value, Action<string?> set, bool optional = true)
    {
        var box    = new TextBox { Text = value ?? string.Empty, Width = 90, ToolTip = optional ? "#RRGGBB, or empty for none" : "#RRGGBB" };
        var swatch = new Border { Width = 22, Height = 20, BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray, Margin = new Thickness(6, 0, 4, 0) };

        void Show()
        {
            var color = PaperTheme.Color(box.Text);
            swatch.Background = color is { } c ? new SolidColorBrush(c) : Brushes.Transparent;
            if (color is null && box.Text.Trim().Length > 0)
            {
                _problem.Text = $"\"{box.Text.Trim()}\" is not a colour (#RRGGBB).";
                return;
            }

            if (color is null && !optional)
            {
                _problem.Text = "This colour is needed.";
                return;
            }

            _problem.Text = string.Empty;
            set(color is { } v ? PaperTheme.Hex(v) : null);
            Preview();
        }

        box.TextChanged += (_, _) => Show();

        var pick = new Button { Content = "▾", Width = 22, ToolTip = "Ready colours" };
        pick.Click += (_, _) =>
                      {
                          var menu = new ContextMenu { PlacementTarget = pick };
                          var grid = new WrapPanel { Width = 12 * 24 };
                          foreach (string hex in Swatches)
                          {
                              var chip = new Button { Width = 22, Height = 22, Margin = new Thickness(1), Background = new SolidColorBrush(PaperTheme.Color(hex)!.Value), ToolTip = hex };
                              chip.Click += (_, _) =>
                                            {
                                                box.Text = hex;
                                                menu.IsOpen = false;
                                            };
                              grid.Children.Add(chip);
                          }

                          menu.Items.Add(new MenuItem { Header = grid, StaysOpenOnClick = true });
                          if (optional)
                          {
                              var none = new MenuItem { Header = "None" };
                              none.Click += (_, _) => box.Text = string.Empty;
                              menu.Items.Add(none);
                          }

                          menu.IsOpen = true;
                      };

        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(box);
        line.Children.Add(swatch);
        line.Children.Add(pick);
        Show();
        return line;
    }

    private FrameworkElement FontBox()
    {
        var box = new ComboBox { IsEditable = true, Width = 240, Text = _theme.ResponseFont };
        foreach (var family in new[] { "Comic Code", "Comic Sans MS", "Ink Free", "Segoe Print", "Segoe Script", "Lucida Handwriting", "Cascadia Mono", "Consolas", "Segoe UI" }
                              .Concat(Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(f => f)).Distinct())
            box.Items.Add(family);
        box.Text = _theme.ResponseFont;
        void Changed()
        {
            _theme.ResponseFont = box.Text.Trim();
            Preview();
        }

        box.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(Changed);
        box.LostKeyboardFocus += (_, _) => Changed();
        box.KeyUp += (_, _) => Changed();
        return box;
    }

    private static Button Button(string text, string tip, Action click)
    {
        var button = new Button { Content = text, ToolTip = tip, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(6, 0, 0, 0), MinWidth = 80 };
        button.Click += (_, _) => click();
        return button;
    }

    // ---- keeping it --------------------------------------------------------------------------------------------

    private bool Valid()
    {
        if (_problem.Text.Length > 0) return false;
        if (_theme.Name.Length > 0) return true;

        _problem.Text = "Give the paper a name.";
        return false;
    }

    private void Save()
    {
        if (!Valid()) return;

        PaperThemes.Save(_theme);
        SavedKey = _theme.Key;
        Close();
    }

    private void SaveAsNew()
    {
        if (!Valid()) return;

        string? name = PromptDialog.Ask("New Paper", "What to call the new paper:", "Save", PaperThemes.FreeName(_theme.Name + " (mine)"));
        if (string.IsNullOrWhiteSpace(name)) return;

        SavedKey = PaperThemes.SaveAsNew(_theme, name.Trim());
        Close();
    }

    private void Reset()
    {
        PaperThemes.Reset(_theme.Key);
        SavedKey = _theme.Key;
        Close();
    }

    private void Delete()
    {
        if (MessageBox.Show(this, $"Delete the paper {_theme.Name}? Notebooks written on it go back to the usual one.", "Delete Paper", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        PaperThemes.Delete(_theme.Key);
        SavedKey = string.Empty;
        Close();
    }
}
