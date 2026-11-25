using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Media;
using Serilog;

namespace Silo.Drawio.Host;

/// <summary>
///     The main window's Font menu, shown while a diagram pane is active (<see cref="DrawioView.Active" />): the fonts used
///     last, then every installed font by first letter, each written in itself (symbol fonts are not: their names would be
///     pictures). Choosing one gives it to the selection in draw.io through the plugin, so a font name never has to be typed.
///     The recent fonts are kept in <c>%APPDATA%\Silo\diagram-fonts.json</c>.
/// </summary>
public static class DrawioFontMenu
{
    private const int RecentLimit = 10;

    private static readonly string RecentFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Silo", "diagram-fonts.json");

    /// <summary>The fonts draw.io offers itself (web fonts and its defaults), listed first after the recent ones.</summary>
    private static readonly string[] DrawioFonts = ["Helvetica", "Verdana", "Times New Roman", "Garamond", "Comic Sans MS", "Courier New", "Georgia", "Lucida Console", "Tahoma"];

    private static List<string>?       _recent;
    private static List<FontFamily>?   _installed;
    private static readonly Dictionary<string, bool> SymbolFonts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The fonts used last, newest first.</summary>
    public static IReadOnlyList<string> Recent => _recent ??= LoadRecent();

    /// <summary>The installed fonts, by name.</summary>
    private static List<FontFamily> Installed =>
        _installed ??= Fonts.SystemFontFamilies.GroupBy(NameOf, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                            .OrderBy(NameOf, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The top-level Font menu (its items are made each time it opens).</summary>
    public static MenuItem Create()
    {
        var menu = new MenuItem { Header = "F_ont" };
        menu.Items.Add(new MenuItem { Header = "(loading)", IsEnabled = false });
        menu.SubmenuOpened += (sender, e) =>
                              {
                                  if (!ReferenceEquals(e.OriginalSource, sender)) return;
                                  try
                                  {
                                      Fill(menu);
                                  }
                                  catch (Exception ex)
                                  {
                                      Log.Warning(ex, "Building the Font menu failed");
                                  }
                              };
        return menu;
    }

    private static void Fill(MenuItem menu)
    {
        menu.Items.Clear();
        var view    = DrawioView.Active;
        string? now = view?.SelectionFont;
        bool can    = view is { IsPluginReady: true };

        var header = new MenuItem
                     {
                         Header = !can ? "No diagram is active" : view!.HasSelection ? "Selection: " + (now is null ? "(mixed fonts)" : now.Length == 0 ? "(default)" : now) : "Select shapes to set their font",
                         IsEnabled = false
                     };
        menu.Items.Add(header);
        menu.Items.Add(Entry("_Default font", null, now == "", can));
        menu.Items.Add(new Separator());

        if (Recent.Count > 0)
        {
            menu.Items.Add(new MenuItem { Header = "Recent", IsEnabled = false, FontWeight = FontWeights.SemiBold });
            foreach (string name in Recent) menu.Items.Add(Entry(name, name, Same(name, now), can));
            menu.Items.Add(new Separator());
        }

        var drawio = new MenuItem { Header = "_draw.io fonts" };
        foreach (string name in DrawioFonts) drawio.Items.Add(Entry(name, name, Same(name, now), can));
        menu.Items.Add(drawio);
        menu.Items.Add(new Separator());

        // every installed font, by first letter; a letter's submenu is filled when it opens (rendering hundreds of fonts at once is slow)
        foreach (var group in Installed.GroupBy(f => Letter(NameOf(f))).OrderBy(g => g.Key == '#' ? 0 : 1).ThenBy(g => g.Key))
        {
            var families = group.ToList();
            var letter   = new MenuItem { Header = group.Key == '#' ? "0-9 / other" : "_" + group.Key + "  (" + families.Count + ")" };
            if (families.Any(f => Same(NameOf(f), now))) letter.FontWeight = FontWeights.Bold;
            letter.Items.Add(new MenuItem { Header = "(loading)", IsEnabled = false });
            letter.SubmenuOpened += (sender, e) =>
                                    {
                                        if (!ReferenceEquals(e.OriginalSource, sender)) return;
                                        letter.Items.Clear();
                                        foreach (var family in families) letter.Items.Add(Entry(NameOf(family), NameOf(family), Same(NameOf(family), now), can, family));
                                    };
            menu.Items.Add(letter);
        }
    }

    /// <summary>One font: its name in itself (unless it is a symbol font), checked when the selection has it.</summary>
    private static MenuItem Entry(string label, string? family, bool isChecked, bool enabled, FontFamily? font = null)
    {
        var text = new TextBlock { Text = label };
        if (family is not null)
        {
            font ??= Installed.FirstOrDefault(f => Same(NameOf(f), family));
            if (font is not null && !IsSymbolFont(font)) text.FontFamily = font;
            text.FontSize = 14;
        }

        var item = new MenuItem { Header = text, IsCheckable = false, IsChecked = isChecked, IsEnabled = enabled, ToolTip = family ?? "draw.io's default font" };
        item.Click += async (_, _) =>
                      {
                          if (DrawioView.Active is not { } view) return;
                          try
                          {
                              await view.SetSelectionFontAsync(family);
                              if (family is not null) Remember(family);
                          }
                          catch (Exception ex)
                          {
                              Log.Warning(ex, "Setting the diagram font {font} failed", family);
                              App.Status(ex.Message);
                          }
                      };
        return item;
    }

    private static void Remember(string family)
    {
        var list = Recent.Where(f => !Same(f, family)).Prepend(family).Take(RecentLimit).ToList();
        _recent = list;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecentFile)!);
            File.WriteAllText(RecentFile, JsonSerializer.Serialize(list));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Saving the recent diagram fonts to {file} failed", RecentFile);
        }
    }

    private static List<string> LoadRecent()
    {
        try
        {
            if (File.Exists(RecentFile) && JsonSerializer.Deserialize<List<string>>(File.ReadAllText(RecentFile)) is { } list)
                return list.Where(s => !string.IsNullOrWhiteSpace(s)).Take(RecentLimit).ToList();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Reading the recent diagram fonts {file} failed", RecentFile);
        }

        return [];
    }

    /// <summary>A font whose glyphs are pictures (Wingdings, Segoe MDL2 Assets, …): its name is not written in it.</summary>
    private static bool IsSymbolFont(FontFamily family)
    {
        string name = NameOf(family);
        if (SymbolFonts.TryGetValue(name, out bool known)) return known;

        bool symbol = name.Contains("Symbol", StringComparison.OrdinalIgnoreCase) || name.Contains("MDL2", StringComparison.OrdinalIgnoreCase) ||
                      name.Contains("Fluent Icons", StringComparison.OrdinalIgnoreCase) || name.Contains("Dings", StringComparison.OrdinalIgnoreCase) ||
                      name.Contains("Marlett", StringComparison.OrdinalIgnoreCase);
        if (!symbol)
        {
            try
            {
                var typeface = family.GetTypefaces().FirstOrDefault();
                symbol = typeface is not null && typeface.TryGetGlyphTypeface(out var glyphs) && glyphs.Symbol;
            }
            catch
            {
                symbol = true; // a font that cannot be read is not used to draw its name either
            }
        }

        SymbolFonts[name] = symbol;
        return symbol;
    }

    private static string NameOf(FontFamily family) =>
        family.FamilyNames.TryGetValue(System.Windows.Markup.XmlLanguage.GetLanguage("en-us"), out string? name) ? name : family.Source;

    private static char Letter(string name) => name.Length > 0 && char.IsLetter(name[0]) ? char.ToUpperInvariant(name[0]) : '#';

    private static bool Same(string a, string? b) => b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
