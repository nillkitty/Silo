using System.Threading;
using Newtonsoft.Json.Linq;
using Silo.Contracts;
using Silo.Notebooks;

namespace Silo.Tests;

/// <summary>Notebooks kept as Jupyter files, the outputs code makes, the kernel that runs cells, and project modes.</summary>
public class NotebookTests
{
    // ---- .ipynb ---------------------------------------------------------------------------------------------------

    private static Notebook Sample()
    {
        var notebook = new Notebook { Name = "Sales", Language = "csharp" };
        notebook.Cells.Add(new NotebookCell(CellKind.Markdown, "# Sales\nWhat sold."));
        var code = new NotebookCell(CellKind.Code, "var x = 1;\nx + 1") { ExecutionCount = 3 };
        code.Outputs.Add(new CellOutput(OutputKind.Text, "hello"));
        code.Outputs.Add(new CellOutput(OutputKind.Value, "2"));
        notebook.Cells.Add(code);
        var sql = new NotebookCell(CellKind.Code, "SELECT 1 AS a", "sql") { ExecutionCount = 4 };
        sql.Outputs.Add(new CellOutput(OutputKind.Table, "a\n1\n(1 row)", ["a"], [["1"]]));
        sql.Outputs.Add(new CellOutput(OutputKind.Error, "boom"));
        notebook.Cells.Add(sql);
        return notebook;
    }

    [Test]
    public void ANotebookSurvivesBeingWrittenAndReadBack()
    {
        var back = Ipynb.Read(Ipynb.Write(Sample()));

        Assert.Multiple(() =>
                        {
                            Assert.That(back.Name, Is.EqualTo("Sales"));
                            Assert.That(back.Language, Is.EqualTo("csharp"));
                            Assert.That(back.Cells.Select(c => c.Kind), Is.EqualTo(new[] { CellKind.Markdown, CellKind.Code, CellKind.Code }));
                            Assert.That(back.Cells[0].Source, Is.EqualTo("# Sales\nWhat sold."));
                            Assert.That(back.Cells[1].Source, Is.EqualTo("var x = 1;\nx + 1"));
                            Assert.That(back.Cells[1].Language, Is.Null, "a cell in the notebook's language does not name it");
                            Assert.That(back.Cells[2].Language, Is.EqualTo("sql"));
                            Assert.That(back.Cells[1].ExecutionCount, Is.EqualTo(3));
                            Assert.That(back.Cells[1].Outputs.Select(o => (o.Kind, o.Text)), Is.EqualTo(new[] { (OutputKind.Text, "hello"), (OutputKind.Value, "2") }));
                            Assert.That(back.Cells[2].Outputs[0].Columns, Is.EqualTo(new[] { "a" }));
                            Assert.That(back.Cells[2].Outputs[0].Rows![0], Is.EqualTo(new[] { "1" }));
                            Assert.That(back.Cells[2].Outputs[1].Kind, Is.EqualTo(OutputKind.Error));
                        });
    }

    [Test]
    public void TheFileIsAJupyterNotebook()
    {
        var root = JObject.Parse(Ipynb.Write(Sample()));
        Assert.Multiple(() =>
                        {
                            Assert.That((int)root["nbformat"]!, Is.EqualTo(4));
                            Assert.That((string?)root.SelectToken("metadata.kernelspec.language"), Is.EqualTo("C#"));
                            Assert.That((string?)root.SelectToken("cells[1].cell_type"), Is.EqualTo("code"));
                            // source as lines, each but the last ending its line
                            Assert.That(root.SelectToken("cells[1].source")!.Select(t => (string?)t), Is.EqualTo(new[] { "var x = 1;\n", "x + 1" }));
                            Assert.That((string?)root.SelectToken("cells[1].outputs[0].output_type"), Is.EqualTo("stream"));
                            Assert.That((string?)root.SelectToken("cells[2].outputs[1].output_type"), Is.EqualTo("error"));
                        });
    }

    [Test]
    public void NotebooksFromOtherToolsAreRead()
    {
        // a Polyglot notebook: the language per cell in its own metadata, the source as one string, a raw cell
        const string json = """
                            {
                              "cells": [
                                { "cell_type": "code", "metadata": { "polyglot_notebook": { "kernelName": "pwsh" } }, "source": "Get-Date", "outputs": [], "execution_count": null },
                                { "cell_type": "raw", "metadata": {}, "source": ["raw text"] },
                                { "cell_type": "code", "metadata": {}, "source": ["print(1)"], "outputs": [ { "output_type": "display_data", "data": { "image/png": "..." } } ] }
                              ],
                              "metadata": { "kernelspec": { "name": "python3", "language": "python" } },
                              "nbformat": 4, "nbformat_minor": 5
                            }
                            """;
        var notebook = Ipynb.Read(json, "From Jupyter");

        Assert.Multiple(() =>
                        {
                            Assert.That(notebook.Name, Is.EqualTo("From Jupyter"));
                            Assert.That(notebook.Language, Is.EqualTo("python"));
                            Assert.That(notebook.LanguageOf(notebook.Cells[0]), Is.EqualTo("powershell"));
                            Assert.That(notebook.Cells[0].Source, Is.EqualTo("Get-Date"));
                            Assert.That(notebook.Cells[1].Kind, Is.EqualTo(CellKind.Markdown));
                            Assert.That(notebook.Cells[2].Outputs.Single().Text, Does.Contain("image/png"));
                        });
    }

    [Test]
    public void SomethingThatIsNotANotebookIsRefused()
    {
        Assert.Throws<Newtonsoft.Json.JsonException>(() => Ipynb.Read("""{ "name": "not a notebook" }"""));
    }

    [Test]
    public void ANotebookAsMarkdownFencesItsCodeAndTabulatesItsTables()
    {
        string md = NotebookMarkdown.Write(Sample());
        Assert.Multiple(() =>
                        {
                            Assert.That(md, Does.StartWith("# Sales"));
                            Assert.That(md, Does.Contain("```csharp\nvar x = 1;").Or.Contain("```csharp\r\nvar x = 1;"));
                            Assert.That(md, Does.Contain("```sql"));
                            Assert.That(md, Does.Contain("| a |"));
                        });
    }

    // ---- outputs ----------------------------------------------------------------------------------------------------

    private sealed record Part(string Name, int Qty);

    [Test]
    public void ObjectsOfOneTypeInARowAreOneTable()
    {
        var outputs = OutputFormatter.Format([new Part("Bolt", 5), new Part("Nut", 7), "done"]).ToList();
        Assert.Multiple(() =>
                        {
                            Assert.That(outputs, Has.Count.EqualTo(2));
                            Assert.That(outputs[0].Kind, Is.EqualTo(OutputKind.Table));
                            Assert.That(outputs[0].Columns, Is.EqualTo(new[] { "Name", "Qty" }));
                            Assert.That(outputs[0].Rows!.Select(r => r[0]), Is.EqualTo(new[] { "Bolt", "Nut" }));
                            Assert.That(outputs[1], Is.EqualTo(new CellOutput(OutputKind.Value, "done")));
                        });
    }

    [Test]
    public void ValuesAreShownByWhatTheyAre()
    {
        Assert.Multiple(() =>
                        {
                            Assert.That(OutputFormatter.Format(42).Kind, Is.EqualTo(OutputKind.Value));
                            Assert.That(OutputFormatter.Format(new[] { 1, 2, 3 }).Columns, Is.EqualTo(new[] { "Value" }));
                            Assert.That(OutputFormatter.Format(new Dictionary<string, int> { ["a"] = 1 }).Columns, Is.EqualTo(new[] { "Key", "Value" }));
                            Assert.That(OutputFormatter.Format(new { A = 1 }).Kind, Is.EqualTo(OutputKind.Value), "an anonymous object says what it is itself");
                            Assert.That(OutputFormatter.Format(Enumerable.Range(0, 2000)).Rows, Has.Count.EqualTo(CellOutput.MaxRows));
                            Assert.That(OutputFormatter.Format(Enumerable.Range(0, 2000)).Text, Does.Contain("first"));
                        });
    }

    // ---- the kernel -------------------------------------------------------------------------------------------------

    private static async Task<(bool Ok, List<CellOutput> Outputs)> Run(NotebookKernel kernel, string code, string language)
    {
        var outputs = new List<CellOutput>();
        var (ok, _) = await kernel.RunAsync(code, language, o =>
                                                            {
                                                                lock (outputs) outputs.Add(o);
                                                            });
        return (ok, outputs);
    }

    [Test]
    public async Task CellsBuildOnEachOther()
    {
        using var kernel = new NotebookKernel();
        var first  = await Run(kernel, "var answer = 40;", "csharp");
        var second = await Run(kernel, "answer + 2", "csharp");

        Assert.Multiple(() =>
                        {
                            Assert.That(first.Ok, Is.True);
                            Assert.That(second.Ok, Is.True);
                            Assert.That(second.Outputs.Single(), Is.EqualTo(new CellOutput(OutputKind.Value, "42")));
                            Assert.That(kernel.Started, Is.EquivalentTo(new[] { "csharp" }));
                        });
    }

    [Test]
    public async Task SqlCellsKeepTheirTablesAndShowThemOnce()
    {
        using var kernel = new NotebookKernel();
        await Run(kernel, "CREATE TABLE t AS SELECT * FROM range(3) r(n);", "sql");
        var (ok, outputs) = await Run(kernel, "SELECT n * 10 AS ten FROM t ORDER BY n;", "sql");

        Assert.Multiple(() =>
                        {
                            Assert.That(ok, Is.True);
                            Assert.That(outputs.Single().Kind, Is.EqualTo(OutputKind.Table), "the text DuckDB writes of the table is not shown as well");
                            Assert.That(outputs.Single().Rows!.Select(r => r[0]), Is.EqualTo(new[] { "0", "10", "20" }));
                        });
    }

    [Test]
    public async Task AFailureIsAnErrorOutput()
    {
        using var kernel = new NotebookKernel();
        var (ok, outputs) = await Run(kernel, "this is not C#", "csharp");
        Assert.Multiple(() =>
                        {
                            Assert.That(ok, Is.False);
                            Assert.That(outputs.Any(o => o.Kind == OutputKind.Error), Is.True);
                        });
    }

    [Test]
    public async Task ALanguageThatCannotRunSaysSo()
    {
        using var kernel = new NotebookKernel();
        var (ok, outputs) = await Run(kernel, "print(1)", "python");
        Assert.Multiple(() =>
                        {
                            Assert.That(ok, Is.False);
                            Assert.That(outputs.Single().Text, Does.Contain("cannot be run here"));
                        });
    }

    [Test]
    public async Task RestartForgetsEverything()
    {
        using var kernel = new NotebookKernel();
        await Run(kernel, "var gone = 1;", "csharp");
        kernel.Restart();
        var (ok, _) = await Run(kernel, "gone", "csharp");
        Assert.Multiple(() =>
                        {
                            Assert.That(ok, Is.False);
                            Assert.That(kernel.Started, Is.EquivalentTo(new[] { "csharp" }), "the language started again for the new run");
                        });
    }

    [Test]
    public async Task ARunCanBeStopped()
    {
        using var kernel = new NotebookKernel();
        // a loop that never looks at its token: it cannot stop itself, so it is left behind
        var running = Run(kernel, "var go = true; while (go) { System.Threading.Thread.Sleep(20); }", "csharp");
        await Task.Delay(1500);
        kernel.Stop();
        var finished = await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(15)));
        Assert.That(finished, Is.SameAs(running), "the run did not stop");
        Assert.Multiple(() =>
                        {
                            Assert.That(running.Result.Ok, Is.False);
                            Assert.That(kernel.IsBusy, Is.False);
                        });

        // and the language works again, afresh
        var after = await Run(kernel, "1 + 1", "csharp");
        Assert.That(after.Outputs.Single().Text, Is.EqualTo("2"));
    }

    [Test]
    public async Task GlobalsAreThereForCode()
    {
        using var kernel = new NotebookKernel();
        kernel.Globals["greeting"] = "hello";
        var (_, outputs) = await Run(kernel, "greeting.ToUpper()", "csharp");
        Assert.That(outputs.Single().Text, Is.EqualTo("HELLO"));
    }

    // ---- languages, modes -------------------------------------------------------------------------------------------

    [TestCase("C#", "csharp")]
    [TestCase(".net-fsharp", "fsharp")]
    [TestCase("pwsh", "powershell")]
    [TestCase("SQL", "sql")]
    [TestCase("python3", "python")]
    [TestCase("cobol", null)]
    public void LanguagesAreKnownByTheirJupyterNames(string name, string? id)
    {
        Assert.That(NotebookLanguages.FromJupyter(name), Is.EqualTo(id));
    }

    [Test]
    public void EveryModeSaysWhereEveryPanelGoes()
    {
        foreach (var mode in SiloProjectMode.All)
            Assert.That(mode.Panels.Keys, Is.EquivalentTo(Enum.GetValues<CommonPanel>().Where(p => p != CommonPanel.Terminal || mode.Panels.ContainsKey(p))),
                        $"the {mode.Name} mode leaves a panel unsaid");

        Assert.Multiple(() =>
                        {
                            Assert.That(SiloProjectMode.All.Select(m => m.Key), Is.Unique);
                            Assert.That(SiloProjectMode.Find("NOTEBOOK"), Is.SameAs(SiloProjectMode.Notebook));
                            Assert.That(SiloProjectMode.Find("nonsense"), Is.SameAs(SiloProjectMode.Default));
                            Assert.That(SiloProjectMode.Find(null), Is.SameAs(SiloProjectMode.Default));
                            Assert.That(SiloProjectMode.Notebook.RoleOf(CommonPanel.Current).IsShown(), Is.False, "a notebook is not covered by previews");
                            Assert.That(SiloProjectMode.Playground.RoleOf(CommonPanel.Toolbox).DockSide(), Is.EqualTo(PanelRole.DockLeft));
                            Assert.That((PanelRole.Visible | PanelRole.Disabled).IsShown(), Is.False);
                            Assert.That(new SiloProjectMode().RoleOf(CommonPanel.Servers), Is.EqualTo(PanelRole.Hidden));
                        });
    }

    [Test]
    public void APaperIsKeptAsItIs()
    {
        foreach (var motif in NotebookMotif.BuiltIn)
        {
            var back = PaperTheme.From(motif).ToMotif();
            Assert.That(back, Is.EqualTo(motif), motif.Name);
        }

        Assert.Multiple(() =>
                        {
                            Assert.That(PaperTheme.Color("#123456"), Is.EqualTo(System.Windows.Media.Color.FromRgb(0x12, 0x34, 0x56)));
                            Assert.That(PaperTheme.Color("abcdef"), Is.Not.Null, "the # may be left off");
                            Assert.That(PaperTheme.Color("red"), Is.EqualTo(System.Windows.Media.Colors.Red));
                            Assert.That(PaperTheme.Color("not a colour"), Is.Null);
                            Assert.That(PaperTheme.Color(""), Is.Null);
                        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void MarkdownIsDrawn()
    {
        var view = MarkdownView.Build("""
                                      # Title
                                      Some *emphasis*, **strong**, `code` and a [link](https://example.com).

                                      - [x] done
                                      - todo

                                      > quoted

                                      | a | b |
                                      |---|---|
                                      | 1 | 2 |

                                      ```
                                      code block
                                      ```
                                      ---
                                      """);
        var document = ((System.Windows.Controls.RichTextBox)view).Document;
        Assert.That(document.Blocks.Count, Is.GreaterThanOrEqualTo(6));
    }
}
