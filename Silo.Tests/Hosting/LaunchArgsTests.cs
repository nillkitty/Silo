using Silo.Hosting;

namespace Silo.Tests.Hosting;

public class LaunchArgsTests
{
    [Test]
    public void A_path_with_no_switches_is_the_target()
    {
        var a = LaunchArgs.Parse([@"C:\data\mine.silo"]);

        Assert.That(a.Target, Is.EqualTo(@"C:\data\mine.silo"));
        Assert.That(a.Solo || a.Draw || a.NoRun || a.IsUrl, Is.False);
    }

    [TestCase("/DRAW")]
    [TestCase("/draw")]
    [TestCase("-draw")]
    [TestCase("--draw")]
    public void The_draw_switch_is_recognised_in_any_form_and_is_not_the_target(string sw)
    {
        var a = LaunchArgs.Parse([sw, "diagram.drawio"]);

        Assert.That(a.Draw, Is.True);
        Assert.That(a.Target, Is.EqualTo("diagram.drawio"));
    }

    [Test]
    public void Draw_alone_has_no_target()
    {
        var a = LaunchArgs.Parse(["/DRAW"]);

        Assert.That(a.Draw, Is.True);
        Assert.That(a.Target, Is.Null);
    }

    [Test]
    public void NoRun_is_a_switch_and_the_silx_is_the_target()
    {
        var a = LaunchArgs.Parse(["/NORUN", "game.silx"]);

        Assert.That(a.NoRun, Is.True);
        Assert.That(a.Target, Is.EqualTo("game.silx"));
    }

    [TestCase("silo:lab/web", true)]
    [TestCase("silo:///main", true)]
    [TestCase("SILO:tool/unicodeexplorer", true)]
    [TestCase(@"C:\silo\x.silo", false)]
    [TestCase("silo.silo", false)]
    [TestCase("https://example.com/x.silo", false)]
    [TestCase(null, false)]
    public void Silo_addresses_are_told_from_paths(string? target, bool expected)
    {
        Assert.That(LaunchArgs.IsSiloAddress(target), Is.EqualTo(expected));
    }
}
