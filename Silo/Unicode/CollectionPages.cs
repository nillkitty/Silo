namespace Silo.Unicode;

/// <summary>One page of the Unicode Lab's collection: a name and its characters (in their groups). A palette made of the collection gets a tab for each.</summary>
public sealed class CollectionPage
{
    public string Name { get; set; } = "Page 1";

    public List<CollectedCharacter> Items { get; set; } = [];
}

/// <summary>The collection as it is kept in the Silo: its pages, in order, and the one shown.</summary>
public sealed class CollectionBook
{
    public List<CollectionPage> Pages { get; set; } = [];

    /// <summary>The page shown (an index into <see cref="Pages" />).</summary>
    public int Current { get; set; }

    /// <summary>The page shown; there is always one once <see cref="CollectionPages.Normalize" /> ran.</summary>
    public CollectionPage Page() => Pages[Math.Clamp(Current, 0, Pages.Count - 1)];
}

/// <summary>The rules for the collection's pages.</summary>
public static class CollectionPages
{
    /// <summary>A collection with one empty page.</summary>
    public static CollectionBook NewBook() => new() { Pages = [new CollectionPage()] };

    /// <summary>A book of one page holding what was kept before the collection had pages.</summary>
    public static CollectionBook FromLegacy(IEnumerable<CollectedCharacter> items) => new() { Pages = [new CollectionPage { Items = items.ToList() }] };

    /// <summary>Makes a book read from storage whole: at least one page, every page named and with a list, a current page that exists.</summary>
    public static CollectionBook Normalize(CollectionBook? book)
    {
        book       ??= NewBook();
        book.Pages ??= [];
        book.Pages.RemoveAll(p => p is null);
        var names = new List<string>();
        foreach (var page in book.Pages)
        {
            page.Items ??= [];
            page.Items.RemoveAll(c => c is null);
            page.Name = PaletteRules.UniqueName(names, string.IsNullOrWhiteSpace(page.Name) ? NextName(names) : page.Name, "Page");
            names.Add(page.Name);
        }

        if (book.Pages.Count == 0) book.Pages.Add(new CollectionPage());
        book.Current = Math.Clamp(book.Current, 0, book.Pages.Count - 1);
        return book;
    }

    /// <summary>The name for a new page: <c>Page 2</c>, <c>Page 3</c>... (the first number no page has).</summary>
    public static string NextName(IEnumerable<string> existing)
    {
        var taken = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        for (int n = 1;; n++)
            if (!taken.Contains($"Page {n}"))
                return $"Page {n}";
    }

    /// <summary>Moves page <paramref name="from" /> to <paramref name="to" />, keeping the page shown the same page; returns whether it moved.</summary>
    public static bool MovePage(CollectionBook book, int from, int to)
    {
        if (from < 0 || from >= book.Pages.Count || to < 0 || to >= book.Pages.Count || from == to) return false;

        var shown = book.Page();
        var page  = book.Pages[from];
        book.Pages.RemoveAt(from);
        book.Pages.Insert(to, page);
        book.Current = book.Pages.IndexOf(shown);
        return true;
    }
}
