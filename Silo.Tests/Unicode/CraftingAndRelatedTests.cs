using Silo.Unicode;

namespace Silo.Tests.Unicode;

public class GroupMoveTests
{
    private static List<(int Cp, string? Group)> Items(params (int, string?)[] items) => items.ToList();

    private static bool Move(List<(int Cp, string? Group)> list, string? group, GroupMove move) => GlyphGroups.MoveGroup(list, group, move, t => t.Group);

    [Test]
    public void A_group_moves_up_down_first_and_last_as_a_block()
    {
        var list = Items((1, "A"), (2, "A"), (3, "B"), (4, "C"), (5, "C"));

        Assert.That(Move(list, "C", GroupMove.Up), Is.True);
        Assert.That(list.Select(t => t.Cp), Is.EqualTo(new[] { 1, 2, 4, 5, 3 }));

        Assert.That(Move(list, "C", GroupMove.First), Is.True);
        Assert.That(list.Select(t => t.Cp), Is.EqualTo(new[] { 4, 5, 1, 2, 3 }));

        Assert.That(Move(list, "C", GroupMove.Down), Is.True);
        Assert.That(list.Select(t => t.Cp), Is.EqualTo(new[] { 1, 2, 4, 5, 3 }));

        Assert.That(Move(list, "A", GroupMove.Last), Is.True);
        Assert.That(list.Select(t => t.Cp), Is.EqualTo(new[] { 4, 5, 3, 1, 2 }));
    }

    [Test]
    public void A_group_already_at_the_end_does_not_move()
    {
        var list = Items((1, "A"), (2, "B"));

        Assert.That(Move(list, "A", GroupMove.Up), Is.False);
        Assert.That(Move(list, "B", GroupMove.Last), Is.False);
        Assert.That(GlyphGroups.CanMove(list.Count, i => list[i].Group, "A", GroupMove.First), Is.False);
        Assert.That(GlyphGroups.CanMove(list.Count, i => list[i].Group, "A", GroupMove.Down), Is.True);
        Assert.That(Move(list, "missing", GroupMove.First), Is.False);
    }

    [Test]
    public void The_ungrouped_characters_move_as_one_block_and_a_split_group_comes_together()
    {
        var list = Items((1, null), (2, "A"), (3, null), (4, "B"), (5, "A"));

        Assert.That(Move(list, null, GroupMove.Last), Is.True);
        Assert.That(list.Select(t => t.Cp), Is.EqualTo(new[] { 2, 5, 4, 1, 3 }));
    }
}

public class RelatedNamesTests
{
    [Test]
    public void Names_that_differ_by_paired_words_are_related()
    {
        Assert.That(RelatedNames.AreRelated("LEFTWARDS ARROW", "UPWARDS ARROW"), Is.True);
        Assert.That(RelatedNames.AreRelated("LATIN CAPITAL LETTER A", "LATIN SMALL LETTER A"), Is.True);
        Assert.That(RelatedNames.AreRelated("BLACK STAR", "WHITE STAR"), Is.True);
        Assert.That(RelatedNames.AreRelated("UPPER LEFT TRIANGLE", "LOWER RIGHT TRIANGLE"), Is.True);
        Assert.That(RelatedNames.AreRelated("LESS-THAN SIGN", "GREATER-THAN SIGN"), Is.True);
    }

    [Test]
    public void Names_without_a_paired_word_or_with_other_differences_are_not()
    {
        Assert.That(RelatedNames.Signature("ARROW"), Is.Null);
        Assert.That(RelatedNames.AreRelated("LATIN CAPITAL LETTER A", "LATIN CAPITAL LETTER B"), Is.False);
        Assert.That(RelatedNames.AreRelated("LEFTWARDS ARROW", "LEFTWARDS ARROW"), Is.False, "not related to itself");
        Assert.That(RelatedNames.AreRelated("LEFTWARDS ARROW", "LEFT ARROW"), Is.False, "LEFTWARDS and LEFT are different families");
    }

    [Test]
    public void The_database_finds_the_other_directions_of_an_arrow()
    {
        var related = UnicodeDatabase.Default.FindRelated(0x2190); // LEFTWARDS ARROW

        Assert.That(related, Does.Contain(0x2191).And.Contain(0x2192).And.Contain(0x2193));
        Assert.That(related, Does.Not.Contain(0x2190));
    }

    [Test]
    public void The_related_qualifier_lists_the_character_and_its_relatives()
    {
        var found = UnicodeDatabase.Default.Search(new UnicodeQuery { Text = "related:U+0041" });

        Assert.That(found, Does.Contain(0x41).And.Contain(0x61));
    }
}

public class CraftingCatalogTests
{
    [Test]
    public void A_flag_is_two_regional_indicators()
    {
        Assert.That(CraftingCatalog.Flag("jp"), Is.EqualTo(new[] { 0x1F1EF, 0x1F1F5 }));
        Assert.That(CraftingCatalog.Flag("J"), Is.Null);
        Assert.That(CraftingCatalog.Flag("J1"), Is.Null);
    }

    [Test]
    public void A_subdivision_flag_is_the_black_flag_tags_and_cancel()
    {
        Assert.That(CraftingCatalog.SubdivisionFlag("gb-eng"), Is.EqualTo(new[] { 0x1F3F4, 0xE0067, 0xE0062, 0xE0065, 0xE006E, 0xE0067, 0xE007F }));
        Assert.That(CraftingCatalog.SubdivisionFlag("x"), Is.Null);
    }

    [Test]
    public void Controls_have_short_labels()
    {
        Assert.That(CraftingCatalog.ShortFor(0x200D), Is.EqualTo("ZWJ"));
        Assert.That(CraftingCatalog.ShortFor(0xFE03), Is.EqualTo("VS4"));
        Assert.That(CraftingCatalog.ShortFor(0xE0100), Is.EqualTo("VS17"));
        Assert.That(CraftingCatalog.ShortFor(0xE0041), Is.EqualTo("tag A"));
        Assert.That(CraftingCatalog.ShortFor(0x41), Is.Null);
    }

    [Test]
    public void The_catalog_and_recipes_are_consistent()
    {
        Assert.That(CraftingCatalog.Controls.Select(c => c.CodePoint), Is.Unique);
        Assert.That(CraftingCatalog.Recipes.All(r => r.CodePoints.Length > 0 && r.CodePoints.All(v => v is >= 0 and <= CodePoint.MaxValue)), Is.True);
        Assert.That(CraftingCatalog.Recipes.First(r => r.Name == "Family").CodePoints, Does.Contain(CraftingCatalog.Zwj));
    }
}
