using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace Silo.Tools.FontTester;

/// <summary>One installed font family: its name, the files it comes from and when the first of them was installed.</summary>
public sealed class FontEntry : INotifyPropertyChanged
{
    private bool        _isSelected;
    private FontFamily? _family;

    public FontEntry(string name, IReadOnlyList<string> files, DateTime? installed)
    {
        Name      = name;
        Files     = files;
        Installed = installed;
    }

    public string                Name      { get; }
    public IReadOnlyList<string> Files     { get; }

    /// <summary>When the font was installed: the creation time of its oldest file (a file copied into the Fonts folder gets a new one). Null: no file found.</summary>
    public DateTime? Installed { get; }

    public string InstalledText => Installed?.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) ?? string.Empty;

    /// <summary>The file names (without folders), for the list's tooltip.</summary>
    public string FilesText => Files.Count == 0 ? "(no file found)" : string.Join(Environment.NewLine, Files);

    /// <summary>The family to draw with: by name when Windows knows it (the usual case), else straight from its file.</summary>
    public FontFamily Family => _family ??= FontCatalog.FamilyFor(this);

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
///     Reads the installed fonts: every file registered under <c>Software\Microsoft\Windows NT\CurrentVersion\Fonts</c> (the machine's,
///     in <c>%WINDIR%\Fonts</c>, and the person's own, usually in <c>%LOCALAPPDATA%\Microsoft\Windows\Fonts</c>), grouped by the families
///     each file holds, plus any family WPF knows that no registered file named.
/// </summary>
public static class FontCatalog
{
    private const string FontsKey = @"Software\Microsoft\Windows NT\CurrentVersion\Fonts";

    private static readonly XmlLanguage English = XmlLanguage.GetLanguage("en-us");

    /// <summary>The names of the families WPF can find by name alone.</summary>
    private static readonly Lazy<HashSet<string>> SystemNames =
        new(() => Fonts.SystemFontFamilies.Select(NameOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>Every installed family, by name. Slow (opens every font file): call it off the UI thread.</summary>
    public static List<FontEntry> Load()
    {
        var files = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in RegisteredFiles())
        {
            IEnumerable<FontFamily> families;
            try
            {
                families = Fonts.GetFontFamilies(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or UriFormatException)
            {
                continue;
            }

            foreach (var family in families)
            {
                string? name = NameOf(family);
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!files.TryGetValue(name, out var list)) files[name] = list = [];
                if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
            }
        }

        // families WPF can draw that no registered file named (fonts it finds some other way)
        foreach (var family in Fonts.SystemFontFamilies)
            if (NameOf(family) is { Length: > 0 } name && !files.ContainsKey(name))
                files[name] = [];

        return files.Select(p => new FontEntry(p.Key, p.Value, InstalledOf(p.Value)))
                    .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
    }

    /// <summary>The family to draw an entry with.</summary>
    internal static FontFamily FamilyFor(FontEntry entry)
    {
        if (SystemNames.Value.Contains(entry.Name) || entry.Files.Count == 0)
            return new FontFamily(entry.Name);

        // not in the system collection (a font installed just for the person, on some versions): load it from its file
        return new FontFamily(new Uri(entry.Files[0]), "./#" + entry.Name);
    }

    private static string? NameOf(FontFamily family)
    {
        if (family.FamilyNames.TryGetValue(English, out string? name)) return name;
        return family.FamilyNames.Values.FirstOrDefault() ?? family.Source;
    }

    private static DateTime? InstalledOf(List<string> files)
    {
        DateTime? first = null;
        foreach (string file in files)
        {
            try
            {
                var created = File.GetCreationTime(file);
                if (first is null || created < first) first = created;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return first;
    }

    /// <summary>The full paths of the font files registered for the machine and for the person (registered but missing files are left out).</summary>
    private static IEnumerable<string> RegisteredFiles()
    {
        string windowsFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string userFonts    = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
        var    seen         = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hive, folder) in new[] { (Registry.LocalMachine, windowsFonts), (Registry.CurrentUser, userFonts) })
        {
            using var key = hive.OpenSubKey(FontsKey);
            if (key is null) continue;

            foreach (string valueName in key.GetValueNames())
            {
                if (key.GetValue(valueName) is not string file || string.IsNullOrWhiteSpace(file)) continue;

                string path = Path.IsPathRooted(file) ? file : Path.Combine(folder, file);
                if (!File.Exists(path) && !Path.IsPathRooted(file)) path = Path.Combine(windowsFonts, file); // a user entry naming a machine font
                if (!File.Exists(path) || !seen.Add(path)) continue;
                if (Path.GetExtension(path).ToLowerInvariant() is ".fon" or ".fnt") continue; // bitmap fonts: WPF cannot draw them

                yield return path;
            }
        }
    }
}
