using System.IO;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;
using Newtonsoft.Json;
using Silo.Commanding;
using Silo.Contracts.Core;
using Silo.Platform;
using Silo.Settings;
using Silo.Theming;
using PromptDialog = Silo.Ui.Windows.PromptDialog;
using ThemeMode = Silo.Theming.ThemeMode;
using UserSettings = Silo.Settings.UserSettings;

namespace Silo.Views.SettingsPanes;

// Settings ▸ User Settings ▸ Display Preferences and Personalization: the person's own, in %APPDATA%\Silo.

/// <summary>Settings ▸ User Settings ▸ Display Preferences: what is shown, for everyone and (from those levels up) for authors and developers.</summary>
public sealed class DisplayPreferencesPane() : SettingsPane("Display Preferences", SettingsAudience.Any)
{
    protected override bool FollowsActiveSilo => false;

    private static void Set(Action<DisplayPreferences> change) => UserSettings.Display.Update(change);

    protected override void Build(Panel body)
    {
        var s = UserSettings.Display.Value;

        body.Children.Add(Heading("Normal", 0));
        body.Children.Add(Check("Show object full names", s.ShowFullNames, v => Set(x => x.ShowFullNames = v), 12,
                                "Show an object's full name (with its path or qualifier) rather than its short one."));
        body.Children.Add(Check("Always show Copy as URI", s.AlwaysShowCopyAsUri, v => Set(x => x.AlwaysShowCopyAsUri = v), 12));
        body.Children.Add(Check("Always show Copy Name",   s.AlwaysShowCopyName,  v => Set(x => x.AlwaysShowCopyName  = v), 12));

        if (SettingsAudience.Author.IsShown())
        {
            var authoring = UserSettings.Authoring.Value;
            body.Children.Add(Heading("Authoring", 10));
            body.Children.Add(Check("Show authoring tooltips   (Ctrl+Shift)", authoring.Tooltips,
                                    v => UserSettings.Authoring.Update(x => x.Tooltips = v), 12));
            body.Children.Add(Check("Show authoring menu   (Ctrl+Right Click)", authoring.ContextMenu,
                                    v => UserSettings.Authoring.Update(x => x.ContextMenu = v), 12));
            body.Children.Add(Check("Show object type names",          s.ShowObjectTypeNames,        v => Set(x => x.ShowObjectTypeNames        = v), 12));
            body.Children.Add(Check("Show data binding indicator",     s.ShowDataBindingIndicator,   v => Set(x => x.ShowDataBindingIndicator   = v), 12));
            body.Children.Add(Check("Show bindable adornments",        s.ShowBindableAdornments,     v => Set(x => x.ShowBindableAdornments     = v), 12));
            body.Children.Add(Check("Show action binding indicator",   s.ShowActionBindingIndicator, v => Set(x => x.ShowActionBindingIndicator = v), 12));
        }

        if (SettingsAudience.Developer.IsShown())
        {
            var developer = UserSettings.Developer.Value;
            body.Children.Add(Heading("Developer", 10));
            body.Children.Add(Check("Show developer tooltips   (Alt+Ctrl)", developer.Tooltips,
                                    v => UserSettings.Developer.Update(x => x.Tooltips = v), 12));
            body.Children.Add(Check("Show developer menu   (Ctrl+Right Click, Developer level)", developer.ContextMenu,
                                    v => UserSettings.Developer.Update(x => x.ContextMenu = v), 12));
        }
    }
}

/// <summary>
///     Settings ▸ User Settings ▸ Personalization: the font and colours of the app's parts, the theme, which window
///     arrangements are kept, units, the programs files open with, Silo's folders, the defaults of a new Silo, where the
///     preferences are kept, and the most-recently-used list.
/// </summary>
public sealed class PersonalizationPane() : SettingsPane("Personalization", SettingsAudience.Any)
{
    private const double LabelWidth = 190;

    // the colours a swatch offers before Custom...
    private static readonly (string Name, string Hex)[] Palette =
    [
        ("Red", "#D9415A"), ("Orange", "#F07A3A"), ("Amber", "#F0A030"), ("Green", "#4CAF6A"), ("Teal", "#2BA39B"), ("Blue", "#5B8DEF"),
        ("Purple", "#8E6CD9"), ("Pink", "#E0457B"), ("Brown", "#8D6E63"), ("Grey", "#8A8F98"), ("Black", "#202124"), ("White", "#FFFFFF")
    ];

    private static readonly string[] ItemKinds =
        ["Silo", "Global", "Temp", "World-...", "Universal", "Metaverse", "Not Saved", "Not Saved, from Online", "Not Saved, from Clipboard", "External File"];

    // the kinds shown indented under Silo
    private static readonly HashSet<string> SiloScopes = ["Global", "Temp", "World-...", "Universal", "Metaverse"];

    private static readonly string[] ValueKinds = ["Scalar", "Linear", "Columnar", "Tabular", "Multitabular", "Object", "Tree"];

    private static readonly string[] FontWeightNames = ["Thin", "ExtraLight", "Light", "Normal", "Medium", "SemiBold", "Bold", "ExtraBold", "Black"];
    private static readonly string[] FontStyleNames  = ["Normal", "Italic", "Oblique"];

    private static readonly Lazy<IReadOnlyList<(string Name, string Path)>> KnownPrograms = new(FindPrograms);

    public override double PreferredWidth => 640;

    protected override bool FollowsActiveSilo => true;

    private static PersonalizationSettings Prefs => UserSettings.Personalization.Value;

    private static void Set(Action<PersonalizationSettings> change) => UserSettings.Personalization.Update(change);

    protected override void Build(Panel body)
    {
        var s = Prefs;

        BuildProfile(body, s);

        body.Children.Add(Heading("App ▸ View ▸ Theme", 14));
        body.Children.Add(Radio("theme", "Use dark theme",         AppTheme.Instance.Mode == ThemeMode.Dark,   () => AppTheme.Instance.SetMode(ThemeMode.Dark)));
        body.Children.Add(Radio("theme", "Use light theme",        AppTheme.Instance.Mode == ThemeMode.Light,  () => AppTheme.Instance.SetMode(ThemeMode.Light)));
        body.Children.Add(Radio("theme", "Sync with system theme", AppTheme.Instance.Mode == ThemeMode.System, () => AppTheme.Instance.SetMode(ThemeMode.System)));

        body.Children.Add(Heading("App ▸ View ▸ Layouts", 14));
        body.Children.Add(Check("Save window position",                         s.SaveWindowPosition, v => Set(x => x.SaveWindowPosition = v), 12,
                                "Open each window where, and as big as, it was left."));
        body.Children.Add(Check("Save window max/minimized state",              s.SaveWindowState,    v => Set(x => x.SaveWindowState    = v), 12));
        body.Children.Add(Check("Save window pane layouts",                     s.SavePaneLayouts,    v => Set(x => x.SavePaneLayouts    = v), 12,
                                "Put the panes of the main window and of each Lab back as they were arranged."));
        body.Children.Add(Check("Save pane floating/pop-out status and position", s.SaveFloatingPanes, v => Set(x => x.SaveFloatingPanes = v), 12));
        body.Children.Add(Check("Force all windows on-screen",                  s.ForceOnScreen,      v => Set(x => x.ForceOnScreen      = v), 12,
                                "Bring back on-screen a window that was left on a monitor that is gone."));

        body.Children.Add(Heading("App ▸ Labs ▸ Lab Prefs", 14));
        body.Children.Add(Note("Each Lab keeps its own preferences, in its Lab menu.", 12));

        BuildUnits(body, s.Units);
        BuildExternalApps(body, s.ExternalApps);
        BuildPaths(body, s);
        BuildArchitecture(body, s);
        BuildRecent(body);
    }

    // ---- Profile ▸ Display Preferences -----------------------------------------------------------

    private static void BuildProfile(Panel body, PersonalizationSettings s)
    {
        var p = s.Profile;
        body.Children.Add(Heading("Profile ▸ Display Preferences", 0));

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var targets = new StackPanel();
        targets.Children.Add(Heading("Apply to", 0));
        foreach (string target in DisplayProfile.Targets)
        {
            string t = target;
            targets.Children.Add(Check(t, p.AppliesTo(t), v => Set(x => x.Profile.SetAppliesTo(t, v))));
        }

        grid.Children.Add(targets);

        var settings = new StackPanel();
        settings.Children.Add(Heading("Settings", 0));

        var faces = Combo(Fonts.SystemFontFamilies.Select(f => f.Source).Order(StringComparer.CurrentCultureIgnoreCase), p.FontFace,
                          v => Set(x => x.Profile.FontFace = v), 200);
        faces.IsEditable = true;
        settings.Children.Add(Overridden("Font face:", p.UseFontFace, v => Set(x => x.Profile.UseFontFace = v), faces));

        var size = NumberBox((int)Math.Round(p.FontSize), 6, 48, v => Set(x => x.Profile.FontSize = v));
        settings.Children.Add(Overridden("Font size:", p.UseFontSize, v => Set(x => x.Profile.UseFontSize = v), size));

        settings.Children.Add(Overridden("Font weight:", p.UseFontWeight, v => Set(x => x.Profile.UseFontWeight = v),
                                         Combo(FontWeightNames, p.FontWeight, v => Set(x => x.Profile.FontWeight = v), 120)));
        settings.Children.Add(Overridden("Font style:", p.UseFontStyle, v => Set(x => x.Profile.UseFontStyle = v),
                                         Combo(FontStyleNames, p.FontStyle, v => Set(x => x.Profile.FontStyle = v), 120)));
        settings.Children.Add(Overridden("Default color:", p.UseForeground, v => Set(x => x.Profile.UseForeground = v),
                                         Swatch(p.Foreground, v => Set(x => x.Profile.Foreground = v))));
        settings.Children.Add(Overridden("Background color:", p.UseBackground, v => Set(x => x.Profile.UseBackground = v),
                                         Swatch(p.Background, v => Set(x => x.Profile.Background = v))));
        Grid.SetColumn(settings, 1);
        grid.Children.Add(settings);
        body.Children.Add(grid);

        body.Children.Add(Heading("Colors", 6));
        var colors = new Grid();
        colors.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        colors.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var items = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        items.Children.Add(Heading("Items", 0));
        foreach (string kind in ItemKinds) items.Children.Add(ColorRow(s, kind, SiloScopes.Contains(kind) ? 16 : 0));
        colors.Children.Add(items);

        var values = new StackPanel();
        values.Children.Add(Heading("Values", 0));
        foreach (string kind in ValueKinds) values.Children.Add(ColorRow(s, kind, 0));
        Grid.SetColumn(values, 1);
        colors.Children.Add(values);
        body.Children.Add(colors);
    }

    /// <summary>A setting that is used only while its box is ticked: the box, its name, and the control (enabled with the box).</summary>
    private static Grid Overridden(string label, bool on, Action<bool> set, FrameworkElement control)
    {
        var box = Check(label, on, set);
        box.Width = 130;
        DependOn(box, control);

        var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(box);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    private static StackPanel ColorRow(PersonalizationSettings s, string kind, double indent)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(indent, 1, 0, 1) };
        row.Children.Add(Swatch(s.Colors.GetValueOrDefault(kind, string.Empty), v => Set(x =>
                                                                                           {
                                                                                               if (string.IsNullOrEmpty(v)) x.Colors.Remove(kind);
                                                                                               else x.Colors[kind] = v;
                                                                                           }), false));
        row.Children.Add(new TextBlock { Text = kind, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    /// <summary>
    ///     A colour: a swatch button that drops down the palette, Custom... (a <c>#RRGGBB</c>) and Default (the theme's).
    ///     <paramref name="set" /> gets the colour, empty for Default.
    /// </summary>
    private static Button Swatch(string hex, Action<string> set, bool withText = true)
    {
        var fill = new Border { Width = 14, Height = 14, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2) };
        fill.SetResourceReference(Border.BorderBrushProperty, "Theme.BorderStrong");
        var text = new TextBlock { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

        void Show(string value)
        {
            if (TryBrush(value) is { } brush) fill.Background = brush;
            else fill.SetResourceReference(Border.BackgroundProperty, "Theme.Surface");
            text.Text = string.IsNullOrEmpty(value) ? "Default" : value.ToUpperInvariant();
        }

        var face = new StackPanel { Orientation = Orientation.Horizontal };
        face.Children.Add(fill);
        if (withText) face.Children.Add(text);

        var button = new Button
                     {
                         Content = face, Padding = new Thickness(4, 1, 6, 1), HorizontalAlignment = HorizontalAlignment.Left,
                         ToolTip = "Choose a colour"
                     };
        Show(hex);

        void Choose(string value)
        {
            Show(value);
            set(value);
            button.ToolTip = string.IsNullOrEmpty(value) ? "The theme's colour" : value.ToUpperInvariant();
        }

        button.Click += (_, _) =>
                        {
                            var menu = new ContextMenu { PlacementTarget = button };
                            menu.Items.Add(MenuEntry("Default", null, () => Choose(string.Empty)));
                            menu.Items.Add(new Separator());
                            foreach (var (name, value) in Palette) menu.Items.Add(MenuEntry(name, value, () => Choose(value)));
                            menu.Items.Add(new Separator());
                            menu.Items.Add(MenuEntry("Custom…", null, () =>
                                                                      {
                                                                          if (PromptDialog.Ask("Colour", "The colour as #RRGGBB:", "OK", text.Text.StartsWith('#') ? text.Text : "#") is not { } typed) return;

                                                                          string value = typed.Trim();
                                                                          if (!value.StartsWith('#')) value = "#" + value;
                                                                          if (TryBrush(value) is null)
                                                                          {
                                                                              App.Alert($"\"{typed}\" is not a colour: write it as #RRGGBB.", "Colour");
                                                                              return;
                                                                          }

                                                                          Choose(value);
                                                                      }));
                            menu.IsOpen = true;
                        };
        return button;
    }

    private static MenuItem MenuEntry(string header, string? hex, Action click)
    {
        var item = new MenuItem { Header = header };
        if (hex is not null && TryBrush(hex) is { } brush)
            item.Icon = new Border { Width = 12, Height = 12, Background = brush, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
        item.Click += (_, _) => click();
        return item;
    }

    private static SolidColorBrush? TryBrush(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;

        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // ---- App ▸ User Prefs ▸ Units ------------------------------------------------------------------

    private static void BuildUnits(Panel body, UnitSettings units)
    {
        body.Children.Add(Heading("App ▸ User Prefs ▸ Units", 14));
        foreach (var quantity in UnitSettings.Quantities)
        {
            var q = quantity;
            if (q.Per is null)
            {
                body.Children.Add(Row(q.Name, Combo(q.Options, units.Get(q), v => Set(x => x.Units.Set(q, v)), 240), LabelWidth));
                continue;
            }

            // a rate: a distance per a time, and the symbol they make
            var symbol = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            void ShowSymbol() => symbol.Text = UnitSettings.RateSymbol(Prefs.Units.Get(q), Prefs.Units.GetPer(q), q.Squared);

            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(Combo(q.Options, units.Get(q), v =>
                                                             {
                                                                 Set(x => x.Units.Set(q, v));
                                                                 ShowSymbol();
                                                             }, 120));
            line.Children.Add(new TextBlock { Text = "/", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) });
            line.Children.Add(Combo(q.Per, units.GetPer(q), v =>
                                                            {
                                                                Set(x => x.Units.SetPer(q, v));
                                                                ShowSymbol();
                                                            }, 90));
            line.Children.Add(symbol);
            ShowSymbol();
            body.Children.Add(Row(q.Name, line, LabelWidth));
        }
    }

    // ---- App ▸ User Prefs ▸ External Apps ----------------------------------------------------------

    private static void BuildExternalApps(Panel body, ExternalAppSettings apps)
    {
        body.Children.Add(Heading("App ▸ User Prefs ▸ External Apps", 14));
        body.Children.Add(Note("The program a file opens with when Silo opens it outside the app."));

        string? group = null;
        foreach (var kind in ExternalAppSettings.Kinds)
        {
            if (kind.Group != group)
            {
                group = kind.Group;
                body.Children.Add(new TextBlock { Text = group, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 2) });
            }

            body.Children.Add(Row(kind.Name, ProgramPicker(kind, apps.Programs.GetValueOrDefault(kind.Name)), LabelWidth));
        }
    }

    /// <summary>The program a kind of file opens with: Windows' default, a program found on this computer, or one the person picks.</summary>
    private static ComboBox ProgramPicker(ExternalAppKind kind, string? chosen)
    {
        var combo = new ComboBox { Width = 240, HorizontalAlignment = HorizontalAlignment.Left };

        string byDefault = FileAssociations.DefaultAppName(kind.Extension) is { } app ? $"Default ({app})" : "Default (none)";
        combo.Items.Add(new ComboBoxItem { Content = byDefault, Tag = null, ToolTip = $"What Windows opens {kind.Extension} files with" });

        var programs = KnownPrograms.Value.ToList();
        if (!string.IsNullOrEmpty(chosen) && !programs.Any(p => SamePath(p.Path, chosen)))
            programs.Add((FileAssociations.ProgramName(chosen), chosen));
        foreach (var (name, path) in programs) combo.Items.Add(new ComboBoxItem { Content = name, Tag = path, ToolTip = path });

        const string choose = "\0choose";
        combo.Items.Add(new ComboBoxItem { Content = "Choose a program…", Tag = choose });

        int Index(string? path) => path is null ? 0 : combo.Items.OfType<ComboBoxItem>().ToList().FindIndex(i => i.Tag is string t && SamePath(t, path));
        combo.SelectedIndex = Math.Max(Index(chosen), 0);

        int current = combo.SelectedIndex;
        combo.SelectionChanged += (_, _) =>
                                  {
                                      if (combo.SelectedItem is not ComboBoxItem { Tag: var tag } || combo.SelectedIndex == current) return;

                                      string? path = tag as string;
                                      if (path == choose)
                                      {
                                          var dialog = new OpenFileDialog { Title = $"Open {kind.Name} with", Filter = "Programs (*.exe)|*.exe" };
                                          if (dialog.ShowDialog() != true)
                                          {
                                              combo.SelectedIndex = current;
                                              return;
                                          }

                                          path = dialog.FileName;
                                          if (Index(path) is var at and > 0)
                                              combo.SelectedIndex = at;
                                          else
                                          {
                                              var item = new ComboBoxItem { Content = FileAssociations.ProgramName(path), Tag = path, ToolTip = path };
                                              combo.Items.Insert(combo.Items.Count - 1, item);
                                              combo.SelectedItem = item;
                                          }
                                      }

                                      current = combo.SelectedIndex;
                                      Set(x =>
                                          {
                                              if (path is null) x.ExternalApps.Programs.Remove(kind.Name);
                                              else x.ExternalApps.Programs[kind.Name] = path;
                                          });
                                  };
        return combo;
    }

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The editors worth offering that are on this computer.</summary>
    private static IReadOnlyList<(string Name, string Path)> FindPrograms()
    {
        var found = new List<(string, string)>();
        void Add(string name, string? path)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path) && !found.Any(f => SamePath(f.Item2, path))) found.Add((name, path));
        }

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string local   = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string files   = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        Add("Notepad", Path.Combine(windows, "notepad.exe"));
        Add("VS Code", Path.Combine(local, "Programs", "Microsoft VS Code", "Code.exe"));
        Add("VS Code", Path.Combine(files, "Microsoft VS Code", "Code.exe"));

        // Visual Studio: Program Files\Microsoft Visual Studio\<version>\<edition>\Common7\IDE\devenv.exe, newest first
        try
        {
            string vs = Path.Combine(files, "Microsoft Visual Studio");
            if (Directory.Exists(vs))
                foreach (string version in Directory.GetDirectories(vs).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                foreach (string edition in Directory.GetDirectories(version))
                    Add($"Visual Studio {Path.GetFileName(version)}", Path.Combine(edition, "Common7", "IDE", "devenv.exe"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a folder that cannot be listed: no Visual Studio to offer
        }

        Add("Excel", FileAssociations.DefaultAppPath(".xlsx") is { } excel && excel.EndsWith("EXCEL.EXE", StringComparison.OrdinalIgnoreCase) ? excel : null);
        return found;
    }

    // ---- App ▸ User Prefs ▸ System Paths -----------------------------------------------------------

    private static void BuildPaths(Panel body, PersonalizationSettings s)
    {
        body.Children.Add(Heading("App ▸ User Prefs ▸ System Paths", 14));
        foreach (var place in PersonalizationSettings.Paths)
        {
            var p = place;

            var folders = new StackPanel();
            foreach (string path in new[] { p.UserPath, p.MachinePath }.OfType<string>())
            {
                string full = SystemPath.Expand(path);
                var link = new Hyperlink(new System.Windows.Documents.Run(path)) { ToolTip = Directory.Exists(full) ? $"Open {full}" : $"{full} (not there yet)" };
                link.Click += (_, _) => Run("Open folder", () => new ShellExecutor().Reveal(Directory.Exists(full) ? full : Path.GetDirectoryName(full) ?? full));
                folders.Children.Add(new TextBlock(link) { Margin = new Thickness(0, 1, 0, 1) });
            }

            var box = Check(p.Name, s.IsPathOn(p.Name), v => Set(x => x.SetPathOn(p.Name, v)));
            box.VerticalAlignment = VerticalAlignment.Top;

            var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(box);
            Grid.SetColumn(folders, 1);
            row.Children.Add(folders);
            body.Children.Add(row);
        }
    }

    // ---- App ▸ User Prefs ▸ Silo Architecture Prefs -------------------------------------------------

    private void BuildArchitecture(Panel body, PersonalizationSettings s)
    {
        body.Children.Add(Heading("App ▸ User Prefs ▸ Silo Architecture Prefs", 14));

        var templates = new List<string> { DefaultNewSiloDialog.BlankName };
        try
        {
            templates.AddRange(SiloTemplateCatalog.Load().Select(t => t.Name).Where(n => !string.IsNullOrWhiteSpace(n)));
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "The Silo templates could not be listed");
        }

        if (!templates.Contains(s.DefaultTemplate, StringComparer.OrdinalIgnoreCase)) templates.Add(s.DefaultTemplate);

        body.Children.Add(Defaulted("Default New Silo Template", s.UseDefaultTemplate, v => Set(x => x.UseDefaultTemplate = v),
                                    Combo(templates.Distinct(StringComparer.OrdinalIgnoreCase), s.DefaultTemplate, v => Set(x => x.DefaultTemplate = v), 200)));
        body.Children.Add(Defaulted("Default Silo File Format", s.UseDefaultFileFormat, v => Set(x => x.UseDefaultFileFormat = v),
                                    Combo(PersonalizationSettings.FileFormats, s.DefaultFileFormat, v => Set(x => x.DefaultFileFormat = v), 120)));

        var threshold = new StackPanel { Orientation = Orientation.Horizontal };
        threshold.Children.Add(NumberBox(s.ScalingThresholdMb, 1, 100_000, v => Set(x => x.ScalingThresholdMb = v)));
        threshold.Children.Add(new TextBlock { Text = "MB", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(Defaulted("File Format Scaling Threshold", s.UseScalingThreshold, v => Set(x => x.UseScalingThreshold = v), threshold));

        // where these preferences are kept: copies in the active Silo
        var silo = UserSettings.SiloPersonalization;
        body.Children.Add(Heading("Silo ▸ User Prefs", 12));
        body.Children.Add(Note(!silo.IsAvailable ? "No Silo is open."
                               : silo.Exists     ? "The open Silo holds a copy of your preferences (only you see it)."
                                                 : "The open Silo holds no copy of your preferences."));
        body.Children.Add(Buttons(MakeButton("Copy prefs to Silo", silo.IsWritable ? () => CopyTo(silo, "Your preferences were copied into the Silo.") : null,
                                             "Open a Silo you can change first."),
                                  MakeButton("Take prefs from Silo", silo.Exists ? () => TakeFrom(silo) : null, "The open Silo holds no copy of your preferences.")));

        var defaults = UserSettings.SiloDefaultPersonalization;
        body.Children.Add(Heading("Silo ▸ Default User Prefs", 12));
        body.Children.Add(Note(!defaults.IsAvailable ? "No Silo is open."
                               : defaults.Exists     ? "The open Silo has default preferences for everyone who opens it."
                                                     : "The open Silo has no default preferences."));
        body.Children.Add(Buttons(MakeButton("Make prefs the Silo's default", defaults.IsWritable ? () => CopyTo(defaults, "Your preferences are now the Silo's defaults.") : null,
                                             "Open a Silo you can change first."),
                                  MakeButton("Take the Silo's default", defaults.Exists ? () => TakeFrom(defaults) : null, "The open Silo has no default preferences."),
                                  MakeButton("Reset to app defaults", ResetToAppDefaults)));
    }

    /// <summary>A setting that is used only while its box is ticked, in the label column of the pane.</summary>
    private static Grid Defaulted(string label, bool on, Action<bool> set, FrameworkElement control)
    {
        var box = Check(label, on, set);
        DependOn(box, control);
        control.HorizontalAlignment = HorizontalAlignment.Left;
        control.VerticalAlignment   = VerticalAlignment.Center;

        var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth + 40) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(box);
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    private static StackPanel Buttons(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        foreach (var b in buttons)
        {
            b.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(b);
        }

        return row;
    }

    private void CopyTo(SiloSettings<PersonalizationSettings> where, string done)
    {
        where.Set(Clone(Prefs));
        App.Status(done);
        Rebuild();
    }

    private void TakeFrom(SiloSettings<PersonalizationSettings> where)
    {
        if (MessageBox.Show("Replace your preferences with the ones kept in the Silo?", "Personalization", MessageBoxButton.OKCancel,
                            MessageBoxImage.Question) != MessageBoxResult.OK) return;

        Replace(where.Load());
        Rebuild();
    }

    private void ResetToAppDefaults()
    {
        if (MessageBox.Show("Put every preference on this page back to the app's defaults?", "Personalization", MessageBoxButton.OKCancel,
                            MessageBoxImage.Question) != MessageBoxResult.OK) return;

        Replace(new PersonalizationSettings());
        Rebuild();
    }

    private static readonly JsonSerializerSettings CopyJson = new() { ObjectCreationHandling = ObjectCreationHandling.Replace };

    private static PersonalizationSettings Clone(PersonalizationSettings value) =>
        JsonConvert.DeserializeObject<PersonalizationSettings>(JsonConvert.SerializeObject(value), CopyJson) ?? new PersonalizationSettings();

    private static void Replace(PersonalizationSettings value)
    {
        string json = JsonConvert.SerializeObject(value);
        Set(x => JsonConvert.PopulateObject(json, x, CopyJson));
    }

    // ---- Profile ▸ Most Recently Used ---------------------------------------------------------------

    private void BuildRecent(Panel body)
    {
        body.Children.Add(Heading("Profile ▸ Most Recently Used", 14));

        var list = PairList(120, "Silo", "Where", 140);
        foreach (var entry in RecentSilos.Instance.Items) list.Items.Add(new SettingsPair(entry.Name, entry.Target, entry));

        body.Children.Add(WithButtons(list,
                                      MakeButton("Remove", () =>
                                                           {
                                                               foreach (var pair in list.SelectedItems.OfType<SettingsPair>().ToList())
                                                                   if (pair.Tag is RecentSilo entry) RecentSilos.Instance.Remove(entry);
                                                               Rebuild();
                                                           }, toolTip: "Take the selected Silos off the list (the files are not touched)."),
                                      MakeButton("Remove missing", () =>
                                                                   {
                                                                       foreach (var entry in RecentSilos.Instance.Items.Where(e => !e.Exists).ToList())
                                                                           RecentSilos.Instance.Remove(entry);
                                                                       Rebuild();
                                                                   }, toolTip: "Take off the list the Silos whose files are no longer there."),
                                      MakeButton("Wipe", () =>
                                                         {
                                                             if (MessageBox.Show("Empty the list of recently used Silos? The files are not touched.", "Most Recently Used",
                                                                                 MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

                                                             RecentSilos.Instance.Clear();
                                                             Rebuild();
                                                         }, toolTip: "Empty the list.")));
    }

    // ---- building blocks ------------------------------------------------------------------------

    private static RadioButton Radio(string group, string text, bool value, Action set)
    {
        var radio = new RadioButton { Content = text, GroupName = group, IsChecked = value, Margin = new Thickness(12, 2, 0, 2) };
        radio.Checked += (_, _) => set();
        return radio;
    }

    /// <summary>A drop-down list of <paramref name="options" /> that calls <paramref name="set" /> when another one is picked.</summary>
    private static ComboBox Combo(IEnumerable<string> options, string value, Action<string> set, double width)
    {
        var combo = new ComboBox { Width = width, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (string option in options) combo.Items.Add(option);
        combo.SelectedItem = combo.Items.Contains(value) ? value : null;
        if (combo.SelectedItem is null && combo.Items.Count > 0) combo.SelectedIndex = 0;

        combo.SelectionChanged += (_, _) =>
                                  {
                                      if (combo.SelectedItem is string chosen) set(chosen);
                                  };
        combo.LostKeyboardFocus += (_, _) =>
                                   {
                                       // an editable list (font faces): what was typed, when it is one of the options
                                       if (combo.IsEditable && combo.Items.Contains(combo.Text)) set(combo.Text);
                                   };
        return combo;
    }
}
