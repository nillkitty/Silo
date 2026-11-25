using System.Globalization;
using System.Windows.Media;
using Silo.Settings;

namespace Silo.Notebooks;

/// <summary>A paper as it is kept: <see cref="NotebookMotif" />'s properties, colours as hex (<c>#RRGGBB</c>; empty for none).</summary>
public sealed class PaperTheme
{
    public string  Key          { get; set; } = string.Empty;
    public string  Name         { get; set; } = string.Empty;
    public string  Description  { get; set; } = string.Empty;
    public string  Paper        { get; set; } = "#FFFFFF";
    public string? Stripe       { get; set; }
    public string? Rule         { get; set; }
    public string? Grid         { get; set; }
    public string? Margin       { get; set; }
    public bool    MarginDashed { get; set; }
    public bool    MarginDouble { get; set; }
    public string  Ink          { get; set; } = "#000000";
    public string  Response     { get; set; } = "#2A4D9B";
    public string  Muted        { get; set; } = "#808080";
    public string  Error        { get; set; } = "#C62828";
    public string  ResponseFont { get; set; } = "Segoe Print";
    public bool    Dark         { get; set; }

    public static PaperTheme From(NotebookMotif m) => new()
                                                      {
                                                          Key   = m.Key, Name = m.Name, Description = m.Description, Paper = Hex(m.Paper), Stripe = Hex(m.Stripe), Rule = Hex(m.Rule),
                                                          Grid  = Hex(m.Grid), Margin = Hex(m.Margin), MarginDashed = m.MarginDashed, MarginDouble = m.MarginDouble, Ink = Hex(m.Ink),
                                                          Response = Hex(m.Response), Muted = Hex(m.Muted), Error = Hex(m.Error), ResponseFont = m.ResponseFont, Dark = m.Dark
                                                      };

    public NotebookMotif ToMotif() => new(Key, Name, Description, Color(Paper) ?? Colors.White, Color(Stripe), Color(Rule), Color(Grid), Color(Margin), MarginDashed, MarginDouble,
                                          Color(Ink) ?? Colors.Black, Color(Response) ?? Colors.Blue, Color(Muted) ?? Colors.Gray, Color(Error) ?? Colors.Red,
                                          string.IsNullOrWhiteSpace(ResponseFont) ? "Segoe Print" : ResponseFont, Dark);

    public PaperTheme Clone() => (PaperTheme)MemberwiseClone();

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static string? Hex(Color? c) => c is { } v ? Hex(v) : null;

    /// <summary>A colour as written (<c>#RRGGBB</c>, <c>RRGGBB</c>, a name WPF knows); null for none, or for what is not a colour.</summary>
    public static Color? Color(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        string t = text.Trim();
        if (t.Length == 6 && t.All(Uri.IsHexDigit)) t = "#" + t;
        try
        {
            return ColorConverter.ConvertFromString(t) is Color c ? System.Windows.Media.Color.FromRgb(c.R, c.G, c.B) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>What is kept of the papers: the built-in ones as tweaked (by key), and the person's own.</summary>
public sealed class PaperThemeSettings
{
    public Dictionary<string, PaperTheme> Tweaked { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<PaperTheme>               Own     { get; set; } = [];
}

/// <summary>
///     The papers notebooks are written on: the built-in ones (<see cref="NotebookMotif.BuiltIn" />) as the person tweaked them, and the
///     person's own. Kept in <c>%APPDATA%\Silo\notebook-papers.json</c>: they follow the person, not the Silo.
/// </summary>
public static class PaperThemes
{
    private static readonly SettingsFile<PaperThemeSettings> Store = new("notebook-papers.json");

    /// <summary>Raised after a paper was saved, reset or deleted (open notebooks draw theirs again).</summary>
    public static event Action? Changed;

    /// <summary>Every paper, built-in (tweaked) first, then the person's own by name.</summary>
    public static IReadOnlyList<NotebookMotif> All
    {
        get
        {
            var settings = Store.Value;
            var list = NotebookMotif.BuiltIn.Select(b => settings.Tweaked.TryGetValue(b.Key, out var t) ? t.ToMotif() with { Key = b.Key } : b).ToList();
            list.AddRange(settings.Own.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase).Select(o => o.ToMotif()));
            return list;
        }
    }

    public static bool IsBuiltIn(string key) => NotebookMotif.BuiltIn.Any(b => string.Equals(b.Key, key, StringComparison.OrdinalIgnoreCase));

    public static bool IsTweaked(string key) => Store.Value.Tweaked.ContainsKey(key);

    /// <summary>Saves the paper: a built-in one as tweaked, the person's own (a new one when its key is not known yet).</summary>
    public static void Save(PaperTheme theme)
    {
        Store.Update(s =>
                     {
                         if (IsBuiltIn(theme.Key))
                         {
                             s.Tweaked[theme.Key] = theme.Clone();
                             return;
                         }

                         s.Own.RemoveAll(o => string.Equals(o.Key, theme.Key, StringComparison.OrdinalIgnoreCase));
                         s.Own.Add(theme.Clone());
                     });
        Changed?.Invoke();
    }

    /// <summary>A new paper of the person's own, made from <paramref name="from" /> and called <paramref name="name" />; its key.</summary>
    public static string SaveAsNew(PaperTheme from, string name)
    {
        var theme = from.Clone();
        theme.Key  = "own-" + Guid.NewGuid().ToString("N")[..8];
        theme.Name = name;
        Save(theme);
        return theme.Key;
    }

    /// <summary>Takes a built-in paper back to how it comes (forgets the tweaks).</summary>
    public static void Reset(string key)
    {
        Store.Update(s => s.Tweaked.Remove(key));
        Changed?.Invoke();
    }

    /// <summary>Deletes one of the person's own papers (a built-in one cannot be deleted, only reset).</summary>
    public static void Delete(string key)
    {
        Store.Update(s => s.Own.RemoveAll(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase)));
        Changed?.Invoke();
    }

    /// <summary>A name no paper has yet: "<paramref name="stem" />", "<paramref name="stem" /> 2"...</summary>
    public static string FreeName(string stem)
    {
        var names = All.Select(m => m.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        if (!names.Contains(stem)) return stem;
        for (int i = 2;; i++)
            if (!names.Contains(stem + " " + i.ToString(CultureInfo.CurrentCulture)))
                return stem + " " + i.ToString(CultureInfo.CurrentCulture);
    }
}
