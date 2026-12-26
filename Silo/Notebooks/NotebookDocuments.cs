using System.Text;
using Microsoft.Win32;
using Silo.Model;
using Silo.TextEditing;
using Silo.Ui.Documents;
using Silo.Ui.Windows;

namespace Silo.Notebooks;

/// <summary>Opening notebooks in document tabs: from the Silo, from files, new ones; one tab per notebook.</summary>
public static class NotebookDocuments
{
    private static readonly List<NotebookView> Views = [];

    private static DocumentTabs? Tabs => (Application.Current?.MainWindow as MainWindow)?.Documents;

    /// <summary>The notebooks open now.</summary>
    public static IReadOnlyList<NotebookView> Open => Views.ToList();

    public static void Show(NotebookSource source, bool pin = true)
    {
        if (Tabs is not { } tabs)
        {
            App.Status("Notebooks need the main window");
            return;
        }

        tabs.Open(source.Key, source.Title, () =>
                                            {
                                                var view = new NotebookView(source);
                                                Views.Add(view);
                                                return view;
                                            }, Released, pin);
    }

    private static void Released(UIElement element)
    {
        if (element is not NotebookView view) return;

        view.Release();
        Views.Remove(view);
    }

    /// <summary>The tab of a notebook that was renamed or saved somewhere else follows it.</summary>
    internal static void Rekey(NotebookView view, string oldKey)
    {
        if (Tabs is not { } tabs || oldKey == view.Source.Key) return;
        tabs.Rekey(oldKey, view.Source.Key);
        tabs.Rename(view.Source.Key, view.DocumentTitle);
    }

    /// <summary>Opens the Silo's notebook called <paramref name="name" />.</summary>
    public static void OpenStored(OpenSilo silo, string name) => Show(new StoredNotebookSource(silo, name));

    /// <summary>A new notebook: in the active Silo when there is one that can keep it, otherwise one to save as a file.</summary>
    public static void New(string? language = null)
    {
        if (App.Instance?.ActiveSilo is { IsWritable: true } silo && SiloDocuments.StoreOf(silo) is not null)
        {
            string name = SiloDocuments.NewName(silo, SiloDocumentKind.Notebooks);
            var source = new StoredNotebookSource(silo, name);
            // kept at once, so it is listed (and found again) even before anything is typed
            source.Save(Notebook.New(name, language));
            Show(source);
            return;
        }

        Show(new UntitledNotebookSource("Untitled notebook"));
    }

    /// <summary>The active Silo's most recent notebook, or a new one when it has none (a Notebook mode's home).</summary>
    public static void OpenLatestOrNew()
    {
        if (App.Instance?.ActiveSilo is { } silo && SiloDocuments.List(silo, SiloDocumentKind.Notebooks).FirstOrDefault() is { } latest)
            OpenStored(silo, latest.Name);
        else
            New();
    }

    public static void OpenFile(string path) => Show(new FileNotebookSource(path));

    public static void OpenFileDialog()
    {
        var dialog = new OpenFileDialog { Title = "Open a notebook", Filter = "Jupyter notebooks (*.ipynb)|*.ipynb|All files (*.*)|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(Application.Current?.MainWindow) == true) OpenFile(dialog.FileName);
    }

    /// <summary>A Silo is closing: its notebooks' tabs go (asking about unsaved changes is the tab's).</summary>
    public static void CloseFor(OpenSilo silo)
    {
        foreach (var view in Views.Where(v => ReferenceEquals(v.Source.Silo, silo)).ToList()) Tabs?.Close(view.Source.Key);
    }

    /// <summary>Copies a stored notebook into a new one called "<c>name copy</c>".</summary>
    public static void Duplicate(OpenSilo silo, string name)
    {
        if (SiloDocuments.Load(silo, SiloDocumentKind.Notebooks, name) is not { } data) return;

        string copy = SiloDocuments.NewName(silo, SiloDocumentKind.Notebooks, name + " copy");
        var notebook = Ipynb.Read(data, copy);
        notebook.Name = copy;
        SiloDocuments.Save(silo, SiloDocumentKind.Notebooks, copy, Ipynb.Write(notebook));
        OpenStored(silo, copy);
    }

    /// <summary>Asks for a new name, and renames the stored notebook (and its open tab).</summary>
    public static void Rename(OpenSilo silo, string name)
    {
        if (Views.FirstOrDefault(v => v.Source is StoredNotebookSource s && ReferenceEquals(s.Silo, silo) && s.Name == name) is { } open)
        {
            App.Status("Rename it from its tab (the toolbar's Rename...)");
            Tabs?.Open(open.Source.Key, open.DocumentTitle, () => open);
            return;
        }

        string? newName = PromptDialog.Ask("Rename Notebook", "The notebook's new name:", "Rename", name)?.Trim();
        if (newName is null || newName == name) return;
        if (SiloDocuments.Problem(newName) is { } problem) App.Status(problem);
        else if (!SiloDocuments.Rename(silo, SiloDocumentKind.Notebooks, name, newName)) App.Status($"There is already a notebook called {newName}");
    }

    public static void Delete(OpenSilo silo, string name)
    {
        if (MessageBox.Show(Application.Current?.MainWindow!, $"Delete the notebook {name} from {silo.Name}?", "Delete Notebook", MessageBoxButton.OKCancel,
                            MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        foreach (var view in Views.Where(v => v.Source is StoredNotebookSource s && ReferenceEquals(s.Silo, silo) && s.Name == name).ToList())
            Tabs?.Close(view.Source.Key);
        SiloDocuments.Delete(silo, SiloDocumentKind.Notebooks, name);
    }

    /// <summary>A new notebook made of a script: the script as its one code cell (a playground, a script file).</summary>
    public static void FromCode(string name, string language, string code)
    {
        var notebook = Notebook.New(name, language);
        notebook.Cells[^1].Source = code;
        if (App.Instance?.ActiveSilo is { IsWritable: true } silo && SiloDocuments.StoreOf(silo) is not null)
        {
            string unique = SiloDocuments.Exists(silo, SiloDocumentKind.Notebooks, name) ? SiloDocuments.NewName(silo, SiloDocumentKind.Notebooks, name) : name;
            notebook.Name = unique;
            notebook.Cells[0].Source = "# " + unique;
            SiloDocuments.Save(silo, SiloDocumentKind.Notebooks, unique, Ipynb.Write(notebook));
            OpenStored(silo, unique);
            return;
        }

        App.Status("Open a Silo to keep notebooks in it");
    }
}

/// <summary>Opening playgrounds in document tabs.</summary>
public static class PlaygroundDocuments
{
    private static readonly List<PlaygroundView> Views = [];

    private static DocumentTabs? Tabs => (Application.Current?.MainWindow as MainWindow)?.Documents;

    internal static string KeyOf(OpenSilo? silo, string name) => $"playground:{TextEditors.SiloKey(silo)}:{name.ToUpperInvariant()}";

    public static void Show(OpenSilo? silo, Playground playground)
    {
        if (Tabs is not { } tabs)
        {
            App.Status("Playgrounds need the main window");
            return;
        }

        tabs.Open(KeyOf(silo, playground.Name), playground.Name, () =>
                                                                 {
                                                                     var view = new PlaygroundView(silo, playground);
                                                                     Views.Add(view);
                                                                     return view;
                                                                 }, Released, true);
    }

    private static void Released(UIElement element)
    {
        if (element is not PlaygroundView view) return;

        view.Release();
        Views.Remove(view);
    }

    internal static void Rekey(PlaygroundView view, string oldKey, string newKey)
    {
        if (Tabs is not { } tabs || oldKey == newKey) return;
        tabs.Rekey(oldKey, newKey);
        tabs.Rename(newKey, view.DocumentTitle);
    }

    public static void OpenStored(OpenSilo silo, string name)
    {
        string? data = SiloDocuments.Load(silo, SiloDocumentKind.Playgrounds, name);
        Show(silo, data is null ? new Playground { Name = name } : Playground.FromJson(data, name));
    }

    /// <summary>A new playground in <paramref name="language" />, with a small example to run.</summary>
    public static void New(string? language = null, string? code = null)
    {
        language ??= NotebookLanguages.Default;
        var silo = App.Instance?.ActiveSilo is { IsWritable: true } s && SiloDocuments.StoreOf(s) is not null ? s : null;
        string name = silo is null ? "Untitled playground" : SiloDocuments.NewName(silo, SiloDocumentKind.Playgrounds, (NotebookLanguages.Find(language)?.DisplayName ?? "") + " Playground");
        var playground = new Playground { Name = name, Language = language, Code = code ?? Playground.Sample(language) };
        if (silo is not null) SiloDocuments.Save(silo, SiloDocumentKind.Playgrounds, name, playground.ToJson());
        Show(silo, playground);
    }

    /// <summary>The active Silo's most recent playground, or a new one (a Playground mode's home).</summary>
    public static void OpenLatestOrNew()
    {
        if (App.Instance?.ActiveSilo is { } silo && SiloDocuments.List(silo, SiloDocumentKind.Playgrounds).FirstOrDefault() is { } latest)
            OpenStored(silo, latest.Name);
        else
            New();
    }

    public static void CloseFor(OpenSilo silo)
    {
        foreach (var view in Views.Where(v => ReferenceEquals(v.Silo, silo)).ToList()) Tabs?.Close(view.Key);
    }

    public static void Delete(OpenSilo silo, string name)
    {
        if (MessageBox.Show(Application.Current?.MainWindow!, $"Delete the playground {name} from {silo.Name}?", "Delete Playground", MessageBoxButton.OKCancel,
                            MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        foreach (var view in Views.Where(v => ReferenceEquals(v.Silo, silo) && v.Playground.Name == name).ToList()) Tabs?.Close(view.Key);
        SiloDocuments.Delete(silo, SiloDocumentKind.Playgrounds, name);
    }

    public static void Rename(OpenSilo silo, string name)
    {
        string? newName = PromptDialog.Ask("Rename Playground", "The playground's new name:", "Rename", name)?.Trim();
        if (newName is null || newName == name) return;
        if (SiloDocuments.Problem(newName) is { } problem)
        {
            App.Status(problem);
            return;
        }

        if (!SiloDocuments.Rename(silo, SiloDocumentKind.Playgrounds, name, newName))
        {
            App.Status($"There is already a playground called {newName}");
            return;
        }

        foreach (var view in Views.Where(v => ReferenceEquals(v.Silo, silo) && v.Playground.Name == name).ToList()) view.Renamed(newName);
    }
}

/// <summary>A notebook as Markdown: the text cells as they are, each code cell fenced with its language, its output under it.</summary>
public static class NotebookMarkdown
{
    public static string Write(Notebook notebook)
    {
        var text = new StringBuilder();
        foreach (var cell in notebook.Cells)
        {
            if (cell.Kind == CellKind.Markdown)
            {
                // pasted pictures travel inside the file, as data: URLs
                string source = cell.Source.TrimEnd();
                foreach (var (name, attachment) in cell.Attachments)
                    source = source.Replace("(attachment:" + name + ")", $"(data:{attachment.Mime};base64,{Convert.ToBase64String(attachment.Data)})", StringComparison.Ordinal);
                text.AppendLine(source).AppendLine();
                continue;
            }

            string fence = notebook.LanguageOf(cell) switch { "csharp" => "csharp", "fsharp" => "fsharp", "powershell" => "powershell", "sql" => "sql", var other => other };
            text.AppendLine("```" + fence).AppendLine(cell.Source.TrimEnd()).AppendLine("```").AppendLine();
            foreach (var output in cell.Outputs)
            {
                if (output.Kind == OutputKind.Table && output.Columns is { Count: > 0 } columns)
                {
                    text.AppendLine("| " + string.Join(" | ", columns.Select(Escape)) + " |");
                    text.AppendLine("|" + string.Concat(columns.Select(_ => " --- |")));
                    foreach (var row in output.Rows ?? []) text.AppendLine("| " + string.Join(" | ", row.Select(Escape)) + " |");
                }
                else
                {
                    text.AppendLine("```text").AppendLine(output.Text.TrimEnd()).AppendLine("```");
                }

                text.AppendLine();
            }
        }

        return text.ToString();
    }

    private static string Escape(string cell) => cell.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
