using Silo.Unicode;

namespace Silo.Tests.Unicode;

public class CollectionPagesTests
{
    private static CollectedCharacter C(int cp, string? group = null) => new(new CodePoint(cp), Group: group);

    [Test]
    public void A_book_read_from_storage_is_made_whole()
    {
        var book = CollectionPages.Normalize(new CollectionBook { Pages = [new CollectionPage { Name = "", Items = null! }, new CollectionPage { Name = "Page 1" }], Current = 9 });

        Assert.That(book.Pages.Select(p => p.Name), Is.Unique);
        Assert.That(book.Pages.All(p => p.Items is not null), Is.True);
        Assert.That(book.Current, Is.EqualTo(1));
        Assert.That(CollectionPages.Normalize(null).Pages, Has.Count.EqualTo(1));
    }

    [Test]
    public void The_old_single_collection_becomes_the_first_page()
    {
        var book = CollectionPages.FromLegacy([C(0x41), C(0x42)]);

        Assert.That(book.Pages, Has.Count.EqualTo(1));
        Assert.That(book.Page().Items.Select(c => c.CodePoint.Value), Is.EqualTo(new[] { 0x41, 0x42 }));
    }

    [Test]
    public void A_new_page_takes_the_first_free_number()
    {
        Assert.That(CollectionPages.NextName(["Page 1", "Page 3"]), Is.EqualTo("Page 2"));
    }

    [Test]
    public void Moving_a_page_keeps_the_page_shown()
    {
        var book = new CollectionBook { Pages = [new CollectionPage { Name = "A" }, new CollectionPage { Name = "B" }, new CollectionPage { Name = "C" }], Current = 1 };

        Assert.That(CollectionPages.MovePage(book, 2, 0), Is.True);
        Assert.That(book.Pages.Select(p => p.Name), Is.EqualTo(new[] { "C", "A", "B" }));
        Assert.That(book.Page().Name, Is.EqualTo("B"));
        Assert.That(CollectionPages.MovePage(book, 0, 0), Is.False);
    }

    [Test]
    public void Each_page_with_characters_becomes_a_palette_tab_with_its_groups()
    {
        var pages = new[]
                    {
                        new CollectionPage { Name = "Arrows", Items = [C(0x2190, "Left"), C(0x2192, "Right"), C(0x2190)] },
                        new CollectionPage { Name = "Empty" },
                        new CollectionPage { Name = "Arrows", Items = [C(0x41)] }
                    };

        var tabs = PaletteRules.PagesFromCollectionPages(pages, p => p.Name == "Arrows" ? ["Left"] : []);

        Assert.That(tabs.Select(t => t.Name), Is.EqualTo(new[] { "Arrows", "Arrows 2" }));
        Assert.That(tabs[0].CodePoints, Is.EqualTo(new[] { 0x2190, 0x2192 }));
        Assert.That(tabs[0].GroupOf(0x2192), Is.EqualTo("Right"));
        Assert.That(tabs[0].Collapsed, Is.EqualTo(new[] { "Left" }));
    }
}
