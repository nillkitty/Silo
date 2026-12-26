using System.Windows.Controls;
using Microsoft.Win32;
using Silo.Model;

namespace Silo.Silx;

/// <summary>The Publish to Silx dialog: what goes into the .silx and how it starts.</summary>
public static class SilxPublishDialog
{
    /// <summary>Shows the dialog on a copy of <paramref name="current" />. True (with the edited settings) when the person chose Publish.</summary>
    public static bool Edit(OpenSilo silo, SilxPublishSettings current, out SilxPublishSettings result)
    {
        var s = SilxPublishSettings.FromJson(current.ToJson()) ?? SilxPublishSettings.DefaultFor(silo);
        result = current;

        var title       = Text(s.Title);
        var author      = Text(s.Author ?? "");
        var description = Text(s.Description ?? "");
        var output      = Text(s.OutputPath);

        var includeDoc = new CheckBox { Content = "Include the Silo", IsChecked = s.IncludeDocument, Margin = new Thickness(0, 4, 0, 0) };
        var openDoc = new CheckBox
                      {
                          Content = "Open it in Silo's main window when the Silx runs", IsChecked = s.OpenDocument, Margin = new Thickness(18, 4, 0, 0)
                      };
        includeDoc.Click += (_, _) => openDoc.IsEnabled = includeDoc.IsChecked == true;
        openDoc.IsEnabled = s.IncludeDocument;

        var kind = new ComboBox { ItemsSource = Enum.GetValues<SilxExperienceKind>(), SelectedItem = s.Experience.Kind, MinWidth = 140 };
        var content      = Text(s.ContentFolder ?? "");
        var entry        = Text(s.Experience.Entry);
        var width        = Text(s.Experience.Width.ToString(), 70);
        var height       = Text(s.Experience.Height.ToString(), 70);
        var background   = Text(s.Experience.Background, 100);
        var escapeCloses = new CheckBox { Content = "Escape closes it (turn off for a game that uses Escape)", IsChecked = s.Experience.EscapeCloses };
        var expTitle     = Text(s.Experience.Title ?? "");

        var code      = Text(s.CodeFolder ?? "");
        var entryType = Text(s.EntryType ?? "");

        var grid = new Grid { Margin = new Thickness(14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int row = 0;

        void Heading(string text)
        {
            Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, row == 0 ? 0 : 14, 0, 4) }, null);
        }

        void Add(UIElement left, UIElement? right)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(left, row);
            if (right is null) Grid.SetColumnSpan(left, 2);
            grid.Children.Add(left);
            if (right is not null)
            {
                Grid.SetRow(right, row);
                Grid.SetColumn(right, 1);
                grid.Children.Add(right);
            }

            row++;
        }

        void Field(string label, UIElement control) =>
            Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 10, 3) }, control);

        Heading("Silx");
        Field("Title:", title);
        Field("Author:", author);
        Field("Description:", description);
        Field("Save as:", WithButton(output, "Browse...", () =>
                                                         {
                                                             var dlg = new SaveFileDialog
                                                                       {
                                                                           Filter   = "Silo executable (*.silx)|*.silx",
                                                                           FileName = Path.GetFileName(SilxPublishSettings.Absolute(silo, output.Text) ?? s.Title + ".silx"),
                                                                           InitialDirectory = Path.GetDirectoryName(SilxPublishSettings.Absolute(silo, output.Text) ?? silo.FilePath)
                                                                       };
                                                             if (dlg.ShowDialog() == true) output.Text = SilxPublishSettings.Relative(silo, dlg.FileName);
                                                         }));
        Add(includeDoc, null);
        Add(openDoc, null);

        Heading("Experience");
        Field("Show:", kind);
        Field("Content folder:", WithButton(content, "Browse...", () => PickFolder(silo, content, "The folder with the page, game or demo")));
        Field("Start file:", entry);
        var size = new StackPanel { Orientation = Orientation.Horizontal };
        size.Children.Add(width);
        size.Children.Add(new TextBlock { Text = " × ", VerticalAlignment = VerticalAlignment.Center });
        size.Children.Add(height);
        size.Children.Add(new TextBlock { Text = "   background ", VerticalAlignment = VerticalAlignment.Center });
        size.Children.Add(background);
        Field("Size:", size);
        Field("Window title:", expTitle);
        Add(escapeCloses, null);
        Add(new TextBlock
            {
                Text = "Lightbox: a box over the dimmed screen, for a demo. Window: an ordinary window. Fullscreen: the whole screen (F11 toggles), for a game. " +
                       "The start file is usually index.html; an image, a video or a .drawio diagram works too. The page can use window.silx (close, setFullscreen, openDocument, setTitle).",
                TextWrapping = TextWrapping.Wrap, Opacity = 0.7, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0)
            }, null);

        Heading("Program code (optional)");
        Field("Code folder:", WithButton(code, "Browse...", () => PickFolder(silo, code, "The folder with the .dll files")));
        Field("Entry type:", entryType);
        Add(new TextBlock
            {
                Text = "A class implementing Silo.Silx.ISilxEntry takes over the start: it decides whether the Silo opens and what is shown. " +
                       "It only runs once the person running the Silx agrees.",
                TextWrapping = TextWrapping.Wrap, Opacity = 0.7, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0)
            }, null);

        void UpdateEnabled()
        {
            bool on = kind.SelectedItem is SilxExperienceKind k && k != SilxExperienceKind.None;
            foreach (var c in new UIElement[] { content, entry, width, height, background, expTitle, escapeCloses }) c.IsEnabled = on;
        }

        kind.SelectionChanged += (_, _) => UpdateEnabled();
        UpdateEnabled();

        var publish = new Button { Content = "Publish", IsDefault = true, Padding = new Thickness(16, 3, 16, 3), Margin = new Thickness(0, 0, 6, 0) };
        var cancel  = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(16, 3, 16, 3) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(publish);
        buttons.Children.Add(cancel);
        Add(buttons, null);

        var window = new Window
                     {
                         Title                 = $"Publish {silo.Name} to Silx",
                         Content               = new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                         Width                 = 640,
                         SizeToContent         = SizeToContent.Height,
                         MaxHeight             = SystemParameters.WorkArea.Height - 40,
                         ResizeMode            = ResizeMode.CanResizeWithGrip,
                         WindowStartupLocation = WindowStartupLocation.CenterOwner,
                         ShowInTaskbar         = false,
                         Owner                 = Application.Current?.MainWindow
                     };

        SilxPublishSettings? edited = null;
        publish.Click += (_, _) =>
                         {
                             var e = SilxPublishSettings.FromJson(s.ToJson())!;
                             e.Title           = title.Text.Trim();
                             e.Author          = Blank(author.Text);
                             e.Description     = Blank(description.Text);
                             e.OutputPath      = output.Text.Trim();
                             e.IncludeDocument = includeDoc.IsChecked == true;
                             e.OpenDocument    = openDoc.IsChecked == true;
                             e.ContentFolder   = Blank(content.Text);
                             e.CodeFolder      = Blank(code.Text);
                             e.EntryType       = Blank(entryType.Text);
                             e.Experience = new SilxExperience
                                            {
                                                Kind         = kind.SelectedItem is SilxExperienceKind k ? k : SilxExperienceKind.None,
                                                Entry        = Blank(entry.Text) ?? "index.html",
                                                Title        = Blank(expTitle.Text),
                                                Width        = int.TryParse(width.Text, out int w) ? Math.Clamp(w, 160, 8000) : 960,
                                                Height       = int.TryParse(height.Text, out int h) ? Math.Clamp(h, 120, 8000) : 600,
                                                Background   = Blank(background.Text) ?? "#000000",
                                                EscapeCloses = escapeCloses.IsChecked == true
                                            };
                             if (e.OutputPath.Length > 0 && !e.OutputPath.EndsWith(SilxPackage.Extension, StringComparison.OrdinalIgnoreCase))
                                 e.OutputPath += SilxPackage.Extension;

                             if (SilxPublisher.Validate(silo, e) is { } problem)
                             {
                                 MessageBox.Show(window, problem, "Publish to Silx", MessageBoxButton.OK, MessageBoxImage.Warning);
                                 return;
                             }

                             edited              = e;
                             window.DialogResult = true;
                         };

        title.Focus();
        if (window.ShowDialog() != true || edited is null) return false;

        result = edited;
        return true;
    }

    private static TextBox Text(string value, double width = double.NaN) =>
        new() { Text = value, Width = width, MinWidth = double.IsNaN(width) ? 260 : 0, Margin = new Thickness(0, 3, 0, 3) };

    private static string? Blank(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static UIElement WithButton(TextBox box, string label, Action click)
    {
        var panel  = new DockPanel();
        var button = new Button { Content = label, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(6, 3, 0, 3) };
        button.Click += (_, _) => click();
        DockPanel.SetDock(button, Dock.Right);
        panel.Children.Add(button);
        panel.Children.Add(box);
        return panel;
    }

    private static void PickFolder(OpenSilo silo, TextBox box, string title)
    {
        var dlg = new OpenFolderDialog { Title = title, InitialDirectory = SilxPublishSettings.Absolute(silo, box.Text) ?? Path.GetDirectoryName(silo.FilePath) };
        if (dlg.ShowDialog() == true) box.Text = SilxPublishSettings.Relative(silo, dlg.FolderName);
    }
}
