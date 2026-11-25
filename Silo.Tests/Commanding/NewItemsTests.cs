using Silo.Commanding;

namespace Silo.Tests.Commanding;

public class NewItemsTests
{
    private static string Id<T>() where T : NewItemType => "new." + typeof(T).FullName;

    private static IReadOnlyList<string> Ids(string location) => NewItems.Entries(null, location).Select(c => c.Id).ToList();

    [Test]
    public void Every_kind_is_found_by_its_type()
    {
        var found = NewItems.Types.Select(t => t.GetType()).ToList();
        var all = typeof(NewItemType).Assembly.GetTypes().Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(NewItemType))).ToList();

        Assert.That(found, Is.EquivalentTo(all));
        Assert.That(found, Does.Contain(typeof(NewNotebook)).And.Contain(typeof(NewScript)).And.Contain(typeof(NewTextSnippet)));
    }

    [Test]
    public void The_Silo_takes_every_kind()
    {
        Assert.That(Ids(NewLocations.Silo), Is.EquivalentTo(NewItems.Types.Select(t => "new." + t.Id)));
    }

    [TestCase(NewLocations.Notebooks, typeof(NewNotebook))]
    [TestCase(NewLocations.Playgrounds, typeof(NewPlayground))]
    [TestCase(NewLocations.Scripts, typeof(NewScript))]
    [TestCase(NewLocations.Snippets, typeof(NewTextSnippet))]
    [TestCase(NewLocations.Diagrams, typeof(NewDiagram))]
    [TestCase(NewLocations.Tables, typeof(NewTable))]
    [TestCase(NewLocations.Keypairs, typeof(NewKeypair))]
    public void A_folder_offers_only_what_goes_in_it(string location, Type kind)
    {
        Assert.That(Ids(location), Is.EqualTo(new[] { "new." + kind.FullName }));
    }

    [Test]
    public void Types_offers_enums_and_syntaxes()
    {
        Assert.That(Ids(NewLocations.Types), Is.EquivalentTo(new[] { Id<NewEnum>(), Id<NewSyntax>() }));
    }

    [Test]
    public void Headings_only_when_the_menu_mixes_categories()
    {
        Assert.That(NewItems.Entries(null, NewLocations.Silo).Select(c => c.Group), Does.Contain(NewCategories.Documents).And.Contain(NewCategories.Data));
        Assert.That(NewItems.Entries(null, NewLocations.Types).Select(c => c.Group), Is.All.Null);
    }

    [Test]
    public void No_menu_where_nothing_can_be_made()
    {
        Assert.That(NewItems.Menu(null, null), Is.Null);
        Assert.That(NewItems.Menu(null, "nowhere"), Is.Null);
        Assert.That(NewItems.Menu(null, NewLocations.Scripts)!.Children!.Select(c => c.Id), Is.EqualTo(new[] { Id<NewScript>() }));
    }
}
