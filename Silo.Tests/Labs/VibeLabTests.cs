using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Silo.Labs.Vibe;

namespace Silo.Tests.Labs;

public class VibeLabTests
{
    [TestCase("PST file viewer", "PSTFileViewer")]
    [TestCase("Open PST as Read-Only", "OpenPSTAsReadOnly")]
    [TestCase("Save EML As…", "SaveEMLAs")]
    [TestCase("3d view", "_3dView")]
    public void Identifier_from_display_text(string text, string expected)
    {
        Assert.That(VibeNames.Identifier(text), Is.EqualTo(expected));
    }

    [TestCase("PSTFile", "PST File")]
    [TestCase("emailControl", "Email Control")]
    [TestCase("MainWindow", "Main Window")]
    public void Display_from_identifier(string name, string expected)
    {
        Assert.That(VibeNames.Display(name), Is.EqualTo(expected));
    }

    [Test]
    public void Unique_names_get_a_number()
    {
        var p = new VibeProject();
        p.Things.Add(new VibeThing { Name = "Window" });
        p.Things.Add(new VibeThing { Name = "Window2" });
        Assert.That(p.UniqueName("window"), Is.EqualTo("Window3"));
        Assert.That(p.UniqueName("Pane"), Is.EqualTo("Pane"));
    }

    [Test]
    public void Tags_replace_or_add_and_remove()
    {
        Assert.That(VibeLabSession.ApplyTags(["a", "b"], "c, d"), Is.EqualTo(new[] { "c", "d" }));
        Assert.That(VibeLabSession.ApplyTags(["a", "b"], "-a, +e"), Is.EqualTo(new[] { "b", "e" }));
    }

    [Test]
    public void Levels_need_more_points_each_time()
    {
        Assert.That(VibeLabSession.LevelOf(0).Level, Is.EqualTo(1));
        Assert.That(VibeLabSession.LevelOf(100).Level, Is.EqualTo(2));
        Assert.That(VibeLabSession.LevelOf(299).Level, Is.EqualTo(2));
        Assert.That(VibeLabSession.LevelOf(300).Level, Is.EqualTo(3));
        Assert.That(VibeLabSession.LevelOf(200).Progress, Is.EqualTo(0.5).Within(1e-9));
    }

    [Test]
    public void Spec_merges_things_parents_and_links()
    {
        var p = new VibeProject();
        const string answer = """
                              Here you go:
                              { "name": "Notes", "description": "A note app.",
                                "things": [ { "name": "MainWindow", "mode": "Gui", "kind": "Window" },
                                            { "name": "FileMenu", "displayName": "File", "mode": "menus", "kind": "submenu", "parent": "MainWindow", "do": "open\nsave" },
                                            { "name": "Odd", "mode": "Nope", "kind": "Nope" } ],
                                "links": [ { "from": "MainWindow", "to": "FileMenu", "label": "has menu" }, { "from": "X", "to": "Y" } ] }
                              """;
        int added = VibeSpec.Merge(p, answer);

        Assert.That(added, Is.EqualTo(3));
        Assert.That(p.Name, Is.EqualTo("Notes"));
        var menu = p.FindByName("FileMenu")!;
        Assert.That(menu.Kind, Is.EqualTo("Submenu"));
        Assert.That(menu.Mode, Is.EqualTo(VibeMode.Menus));
        Assert.That(menu.Parent, Is.EqualTo(p.FindByName("MainWindow")!.Id));
        Assert.That(menu.DoLines, Is.EqualTo(new[] { "open", "save" }));
        Assert.That(p.FindByName("Odd")!.Kind, Is.EqualTo(VibeCatalog.Of(VibeMode.Gui).Kinds[0].Name));
        Assert.That(p.Links, Has.Count.EqualTo(1));

        // merging again adds nothing that exists
        Assert.That(VibeSpec.Merge(p, answer), Is.EqualTo(0));
    }

    [Test]
    public void Spec_without_json_is_a_format_error()
    {
        Assert.Throws<FormatException>(() => VibeSpec.Merge(new VibeProject(), "no json here"));
    }

    [Test]
    public void Claude_json_result_is_read()
    {
        const string output = """{"type":"result","subtype":"success","is_error":false,"duration_ms":4200,"result":"Done.","session_id":"abc","total_cost_usd":0.12,"usage":{"input_tokens":100,"output_tokens":50,"cache_read_input_tokens":1000}}""";
        var result = VibeRunner.Read(output, string.Empty, 0, 9);
        Assert.That(result.Ok, Is.True);
        Assert.That(result.Text, Is.EqualTo("Done."));
        Assert.That(result.SessionId, Is.EqualTo("abc"));
        Assert.That(result.Tokens, Is.EqualTo(1150));
        Assert.That(result.Seconds, Is.EqualTo(4.2).Within(1e-9));
        Assert.That(result.CostUsd, Is.EqualTo(0.12).Within(1e-9));

        var plain = VibeRunner.Read("not json", "boom", 1, 2);
        Assert.That(plain.Ok, Is.False);
        Assert.That(plain.Text, Is.EqualTo("not json"));
    }

    [Test]
    public void Prompt_carries_intent_and_relations()
    {
        var p   = VibeSamples.PstViewer();
        var pst = p.FindByName("PSTFile")!;
        pst.Fix = "NullReferenceException at PstReader.Open";
        string prompt = VibePrompt.ForThing(p, pst);

        Assert.That(prompt, Does.Contain("# Project: PstViewer"));
        Assert.That(prompt, Does.Contain("DO: implement saving & loading"));
        Assert.That(prompt, Does.Contain("DON'T: don't use a closed source"));
        Assert.That(prompt, Does.Contain("PSTFile is an archive of PstMessages"));
        Assert.That(prompt, Does.Contain("NullReferenceException"));
        Assert.That(prompt, Does.Contain("Work scope"));
    }

    [Test]
    public void Sample_names_are_unique_and_links_resolve()
    {
        var p = VibeSamples.PstViewer();
        Assert.That(p.Things.Select(t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count(), Is.EqualTo(p.Things.Count));
        Assert.That(p.Links.All(l => p.Find(l.From) is not null && p.Find(l.To) is not null));
        Assert.That(p.ChildrenOf(p.FindByName("FileMenu")!.Id).Count(), Is.EqualTo(4));
    }

    [Test]
    public void Every_icon_of_the_catalog_is_in_the_icon_set()
    {
        string resources = Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Silo", "Resources");
        if (!Directory.Exists(resources)) Assert.Ignore("Silo/Resources is not next to the test sources.");

        var keys = Directory.GetFiles(resources, "*.xaml").SelectMany(f => Regex.Matches(File.ReadAllText(f), "x:Key=\"([^\"]+)\"").Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.That(VibeCatalog.AllIconKeys().Where(k => !keys.Contains(k)), Is.Empty);
    }

    [Test]
    public void Goals_come_from_the_description_cues_and_things()
    {
        var p = new VibeProject { Description = "An app.\n- opens files\n[x] saves files" };
        p.Cues.Add(new VibeCue { Kind = VibeCueKind.Requirement, Text = "runs offline" });
        p.Cues.Add(new VibeCue { Kind = VibeCueKind.Ignore, Text = "not a goal" });
        var done = new VibeThing { Name = "Done", Status = VibeStatus.Resolved, Do = "a\nb" };
        var open = new VibeThing { Name = "Open", Kind = "Window" };
        p.Things.Add(done);
        p.Things.Add(open);

        var goals = VibeGoals.Of(p);
        Assert.That(goals.Select(g => g.Text).Take(5), Is.EquivalentTo(new[] { "opens files", "saves files", "runs offline", "a", "b" }));
        Assert.That(goals.Single(g => g.Key == VibeGoals.ConcreteKey).Text, Does.StartWith("Every concrete thing exists (1 of 2"));
        Assert.That(goals.Count(g => g.Met), Is.EqualTo(3));

        p.MetGoals.Add("desc:opens files");
        Assert.That(VibeGoals.Progress(p), Is.EqualTo(4 / 6.0).Within(1e-9));

        // an abstract thing is not expected to exist: with it marked so, every concrete thing is built
        open.Abstract = true;
        Assert.That(VibeGoals.Of(p).Single(g => g.Key == VibeGoals.ConcreteKey).Met, Is.True);
    }

    [Test]
    public void The_stream_shows_each_step_and_counts_tokens()
    {
        var stats = new VibeRunStats();
        var steps = new List<VibeActivity>();
        string[] lines =
        [
            """{"type":"system","subtype":"init","model":"claude-opus-5-5"}""",
            """{"type":"assistant","message":{"id":"m1","content":[{"type":"thinking","thinking":"Plan the reader"}],"usage":{"input_tokens":100,"output_tokens":20,"cache_read_input_tokens":1000}}}""",
            """{"type":"assistant","message":{"id":"m1","content":[{"type":"tool_use","name":"Edit","input":{"file_path":"C:/src/PstReader.cs"}}],"usage":{"input_tokens":100,"output_tokens":20,"cache_read_input_tokens":1000}}}""",
            """{"type":"user","message":{"content":[{"type":"tool_result","is_error":true,"content":"boom"}]}}""",
            """{"type":"result","subtype":"success","is_error":false,"result":"Built it","session_id":"s1","total_cost_usd":0.25,"usage":{"input_tokens":100,"output_tokens":20}}"""
        ];
        VibeRunResult? result = null;
        foreach (string line in lines) result = VibeRunner.Step(line, stats, steps.Add, 3) ?? result;

        Assert.That(steps.Select(s => s.Kind), Is.EqualTo(new[] { VibeActivity.Start, VibeActivity.Thinking, VibeActivity.Tool, VibeActivity.Error, VibeActivity.Result }));
        Assert.That(steps[2].Text, Is.EqualTo("Edit PstReader.cs"));
        Assert.That(stats.Turns, Is.EqualTo(1));
        Assert.That(stats.Total, Is.EqualTo(1120));
        Assert.That(stats.Model, Is.EqualTo("claude-opus-5-5"));
        Assert.That(result!.Ok && result.Text == "Built it" && result.SessionId == "s1", Is.True);
        Assert.That(stats.CostUsd, Is.EqualTo(0.25));
        Assert.That(stats.Estimate(0, 0), Is.Null);
        Assert.That(stats.Estimate(10, 50), Is.EqualTo((100 * 10 + 1000 * 1.0 + 20 * 50) / 1_000_000.0).Within(1e-12));
    }

    [Test]
    public void The_prompt_explains_why_the_code_is_behind_the_design()
    {
        var p      = VibeSamples.PstViewer();
        var pst    = p.FindByName("PSTFile")!;
        string prompt = VibePrompt.ForThing(p, pst, Path.GetTempPath());
        Assert.That(prompt, Does.Contain("ahead of the code on purpose"));
        Assert.That(prompt, Does.Contain("← this task"));
    }

    private static string Here([CallerFilePath] string path = "") => path;
}
