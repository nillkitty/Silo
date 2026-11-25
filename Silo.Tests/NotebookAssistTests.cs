using Silo.Notebooks;
using Silo.Providers.Script;
using Silo.Ui.Panes;

namespace Silo.Tests;

/// <summary>Completion, problems and quick info for notebook code, and <c>expr.*</c>.</summary>
public class NotebookAssistTests
{
    private static async Task<List<CellOutput>> Run(NotebookKernel kernel, string code, string language)
    {
        var outputs = new List<CellOutput>();
        await kernel.RunAsync(code, language, o =>
                                              {
                                                  lock (outputs) outputs.Add(o);
                                              });
        return outputs;
    }

    private static IEnumerable<string> Texts(CompletionSet set) => set.Entries.Select(e => e.Text);

    // ---- expr.* -----------------------------------------------------------------------------------------------------

    [Test]
    public async Task AValuesMembersAreShownWithTheirValues()
    {
        using var kernel = new NotebookKernel();
        var output = (await Run(kernel, "var when = new DateTime(2026, 11, 25);\nwhen.*", "csharp")).Single();

        Assert.Multiple(() =>
                        {
                            Assert.That(output.Kind, Is.EqualTo(OutputKind.Table));
                            Assert.That(output.Text, Does.StartWith("DateTime:"));
                            Assert.That(output.Rows!.Single(r => r[1] == "Year")[3], Is.EqualTo("2026"));
                            Assert.That(output.Rows!.Single(r => r[1] == "AddDays")[0], Is.EqualTo("Method"));
                            Assert.That(output.Rows!.Any(r => r[1] == "GetHashCode"), Is.False, "what every object has is left out");
                        });
    }

    [Test]
    public async Task ATypesNameShowsItsStaticMembers()
    {
        using var kernel = new NotebookKernel();
        var output = (await Run(kernel, "System.DateTime.*", "csharp")).Single();

        Assert.Multiple(() =>
                        {
                            Assert.That(output.Text, Does.StartWith("DateTime (static)"));
                            Assert.That(output.Rows!.Select(r => r[1]), Does.Contain("Now").And.Contain("Parse"));
                            Assert.That(output.Rows!.Select(r => r[1]), Does.Not.Contain("Year"));
                        });
    }

    [Test]
    public async Task PowerShellObjectsShowTheirOwnMembers()
    {
        using var kernel = new NotebookKernel();
        var custom = (await Run(kernel, "[pscustomobject]@{ Name = 'Bolt'; Qty = 5 }.*", "powershell")).Single();
        var type   = (await Run(kernel, "[datetime].*", "powershell")).Single();

        Assert.Multiple(() =>
                        {
                            Assert.That(custom.Rows!.Select(r => (r[1], r[3])), Does.Contain(("Name", "Bolt")).And.Contain(("Qty", "5")));
                            Assert.That(type.Rows!.Select(r => r[1]), Does.Contain("Now"));
                        });
    }

    [TestCase("x.*", "csharp", "x", false)]
    [TestCase("var y = 1;\n  y . * ;  ", "csharp", "y", false)]
    [TestCase("$p.*", "powershell", "$p", false)]
    [TestCase("x * y", "csharp", null, false)]
    [TestCase("SELECT t.* FROM t", "sql", null, false)]
    public void MemberQueriesAreTheLastLine(string code, string language, string? expression, bool isStatic)
    {
        var query = MemberQuery.Parse(code, language);
        Assert.That(query?.Expression, Is.EqualTo(expression));
        if (query is not null) Assert.That(query.Static, Is.EqualTo(isStatic));
    }

    // ---- C# ---------------------------------------------------------------------------------------------------------

    [Test]
    public async Task CSharpCompletesMembersAndWhatEarlierCellsMade()
    {
        using var kernel = new NotebookKernel();
        await Run(kernel, "var answer = 42; var word = \"hello\";", "csharp");
        var assist = kernel.Assist("csharp")!;

        const string member = "word.";
        var members = assist.Complete(member, member.Length);
        var names   = assist.Complete("ans", 3);
        var statics = assist.Complete("Math.", 5);

        Assert.Multiple(() =>
                        {
                            Assert.That(members.Start, Is.EqualTo(5));
                            Assert.That(Texts(members), Does.Contain("Length").And.Contain("ToUpper").And.Contain("Select"), "members and LINQ's extension methods");
                            Assert.That(Texts(names), Does.Contain("answer"));
                            Assert.That(names.Entries.First(e => e.Text == "answer").Kind, Is.EqualTo(CompletionKind.Variable));
                            Assert.That(Texts(statics), Does.Contain("Max").And.Contain("PI"));
                            Assert.That(Texts(statics), Does.Not.Contain("Length"));
                        });
    }

    [Test]
    public void CSharpFindsProblemsWithoutRunning()
    {
        using var kernel = new NotebookKernel();
        var assist = kernel.Assist("csharp")!;

        var issues = assist.Check("int x = \"text\";\nundefinedThing + 1");
        Assert.Multiple(() =>
                        {
                            Assert.That(issues.Select(i => i.Message), Has.Some.Contains("CS0029"));
                            Assert.That(issues.Select(i => i.Message), Has.Some.Contains("CS0103"));
                            Assert.That(issues.First(i => i.Message.Contains("CS0103")).Start, Is.EqualTo("int x = \"text\";\n".Length));
                            Assert.That(assist.Check("var fine = 1 + 1;"), Is.Empty);
                        });
    }

    [Test]
    public void CSharpSaysWhatANameIsAndWhichOverloadsACallTakes()
    {
        using var kernel = new NotebookKernel();
        var assist = kernel.Assist("csharp")!;

        const string call = "Math.Max(1, ";
        Assert.Multiple(() =>
                        {
                            Assert.That(assist.QuickInfo("var s = \"a\"; s.Length", 16), Does.Contain("int").And.Contain("Length"));
                            Assert.That(assist.Signatures(call, call.Length), Has.Some.Contains("Max(int"));
                            Assert.That(assist.IsTypeName("System.DateTime"), Is.True);
                            Assert.That(assist.IsTypeName("DateTime.Now"), Is.False);
                        });
    }

    // ---- SQL, PowerShell, F# ----------------------------------------------------------------------------------------

    [Test]
    public async Task SqlCompletesFromItsOwnCatalogAndChecksStatements()
    {
        using var kernel = new NotebookKernel();
        await Run(kernel, "CREATE TABLE parts AS SELECT 'Bolt' AS part_name, 5 AS qty;", "sql");
        var assist = kernel.Assist("sql")!;

        const string query = "SELECT * FROM pa";
        var tables = assist.Complete(query, query.Length);
        Assert.Multiple(() =>
                        {
                            Assert.That(Texts(tables), Does.Contain("parts"));
                            Assert.That(Texts(assist.Complete("SELECT part", 11)), Does.Contain("part_name"));
                            Assert.That(assist.Check("SELEC 1").Single().Severity, Is.EqualTo(ProblemSeverity.Error));
                            Assert.That(assist.Check("SELECT * FROM nowhere").Single().Message, Does.Contain("nowhere"));
                            Assert.That(assist.Check("SELECT qty FROM parts; SELECT 1"), Is.Empty);
                            Assert.That(assist.Check("CREATE TABLE later AS SELECT 1 AS a; SELECT a FROM later"), Is.Empty, "a table made earlier in the same code is not missing");
                        });
    }

    [Test]
    public void PowerShellCompletesCommandsAndFindsParseErrors()
    {
        using var kernel = new NotebookKernel();
        var assist = kernel.Assist("powershell")!;

        Assert.Multiple(() =>
                        {
                            Assert.That(Texts(assist.Complete("Get-ChildI", 10)), Does.Contain("Get-ChildItem"));
                            Assert.That(assist.Check("if ( {"), Is.Not.Empty);
                            Assert.That(assist.Check("Get-Date"), Is.Empty);
                        });
    }

    [Test]
    public void FSharpFindsTypeErrors()
    {
        using var kernel = new NotebookKernel();
        var assist = kernel.Assist("fsharp")!;

        Assert.Multiple(() =>
                        {
                            Assert.That(assist.Check("let x : int = \"text\""), Is.Not.Empty);
                            Assert.That(assist.Check("let y = 1 + 1"), Is.Empty);
                        });
    }
}
