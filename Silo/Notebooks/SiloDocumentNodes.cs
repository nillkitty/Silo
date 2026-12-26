using System.Globalization;
using Newtonsoft.Json;
using Silo.Commanding;
using Silo.Contracts.Core;
using Silo.Design;
using Silo.Model;
using Silo.TextEditing;
using Silo.ViewModel;

namespace Silo.Notebooks;

/// <summary>The Notebooks, Playgrounds, Scripts or Text Snippets folder of a Silo in the Explorer: what it holds; its New menu adds to it.</summary>
public sealed class SiloDocumentsFolder(OpenSilo silo, SiloDocumentKind kind, Uri uri) : INodeDetails, ICommandProvider, INewItemContainer
{
    public IconRef? Icon        => IconRef.FromKey(kind.IconKey);
    public string   Name        => kind.Plural;
    public string   TypeName    => "Folder";
    public Uri      Uri         => uri;
    public string?  NewLocation => kind.Location;

    public IEnumerable<(string Name, string Value)> GetDetails()
    {
        var entries = SiloDocuments.List(silo, kind);
        yield return (Name, entries.Count.ToString(CultureInfo.CurrentCulture));
        if (entries.FirstOrDefault() is { } latest) yield return ("Last saved", $"{latest.Name}, {latest.Modified.ToLocalTime():g}");
    }

    public IEnumerable<ProvidedCommand> GetCommands()
    {
        // new ones come from the folder's New menu (Commanding/StockNewItems.cs)
        if (kind == SiloDocumentKind.Notebooks)
            yield return ProvidedCommand.From("notebooks.open", "_Open Notebook File...", NotebookDocuments.OpenFileDialog, null, null, "Open a Jupyter notebook (.ipynb)");

        if (kind.IsText) yield break;

        yield return ProvidedCommand.From("dashboard.open", "Open the _Dashboard", Projects.DashboardView.Open, NotebookIcons.Dashboard, null,
                                          "The Silo's home page: its project mode, notebooks and playgrounds");
    }
}

/// <summary>A notebook, playground, script or text snippet of a Silo in the Explorer: double-click opens it; rename, duplicate and delete from its menu.</summary>
public sealed class SiloDocumentItem(OpenSilo silo, SiloDocumentEntry entry, Uri uri) : INodeDetails, INodeActivation, ICommandProvider, IRealmed
{
    /// <summary>What kind of document it is (and so the prefix of the key it is stored under).</summary>
    public SiloDocumentKind DocumentKind => entry.Kind;

    /// <summary>Kept in the Silo's own database, in its <c>Stored</c> table.</summary>
    public Realm Realm => Realm.Global;

    private bool Notebook => entry.Kind == SiloDocumentKind.Notebooks;

    public IconRef? Icon     => IconRef.FromKey(entry.Kind.IconKey);
    public string   Name     => entry.Name;
    public string   TypeName => entry.Kind.Title;
    public Uri      Uri      => uri;

    public void Activate()
    {
        if (entry.Kind.IsText) SiloTextDocuments.Open(silo, entry.Kind, entry.Name);
        else if (Notebook) NotebookDocuments.OpenStored(silo, entry.Name);
        else PlaygroundDocuments.OpenStored(silo, entry.Name);
    }

    private void Rename()
    {
        if (entry.Kind.IsText) SiloTextDocuments.Rename(silo, entry.Kind, entry.Name);
        else if (Notebook) NotebookDocuments.Rename(silo, entry.Name);
        else PlaygroundDocuments.Rename(silo, entry.Name);
    }

    private void Delete()
    {
        if (entry.Kind.IsText) SiloTextDocuments.Delete(silo, entry.Kind, entry.Name);
        else if (Notebook) NotebookDocuments.Delete(silo, entry.Name);
        else PlaygroundDocuments.Delete(silo, entry.Name);
    }

    public IEnumerable<(string Name, string Value)> GetDetails()
    {
        yield return ("Name", entry.Name);
        yield return ("Saved", entry.Modified.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));

        if (entry.Kind.IsText)
        {
            if (SiloTextDocuments.LanguageOf(silo, entry.Kind, entry.Name) is { } language) yield return ("Language", language.DisplayName());
            yield break;
        }

        // what is in it, read now (only when it is selected)
        string? data = SiloDocuments.Load(silo, entry.Kind, entry.Name);
        if (data is null) yield break;

        if (Notebook)
        {
            Notebook? notebook = null;
            try
            {
                notebook = Ipynb.Read(data, entry.Name);
            }
            catch (JsonException)
            {
                // a damaged notebook: its name and date say enough
            }

            if (notebook is null) yield break;

            var code = notebook.Cells.Where(c => c.Kind == CellKind.Code).ToList();
            yield return ("Cells", $"{notebook.Cells.Count} ({code.Count} code, {notebook.Cells.Count - code.Count} text)");
            yield return ("Languages", string.Join(", ", code.Select(notebook.LanguageOf).Distinct().Select(id => NotebookLanguages.Find(id)?.DisplayName ?? id)));
        }
        else
        {
            var playground = Playground.FromJson(data, entry.Name);
            yield return ("Language", NotebookLanguages.Find(playground.Language)?.DisplayName ?? playground.Language);
            yield return ("Lines", playground.Code.Split('\n').Length.ToString(CultureInfo.CurrentCulture));
            yield return ("Auto-run", playground.AutoRun ? "On" : "Off");
        }
    }

    public IEnumerable<ProvidedCommand> GetCommands()
    {
        yield return ProvidedCommand.From("silodoc.open", "_Open", Activate, Icon?.Key, null, $"Open the {entry.Kind.Noun}") with { IsDefault = true };
        yield return ProvidedCommand.From("silodoc.rename", "_Rename...", Rename, null, () => silo.IsWritable, $"Give the {entry.Kind.Noun} another name", placement: CommandPlacement.Menu);
        if (Notebook)
            yield return ProvidedCommand.From("silodoc.duplicate", "D_uplicate", () => NotebookDocuments.Duplicate(silo, entry.Name), null, () => silo.IsWritable,
                                              "A copy of the notebook, to try something on", placement: CommandPlacement.Menu);
        yield return ProvidedCommand.From("silodoc.delete", "_Delete", Delete, null, () => silo.IsWritable, $"Delete the {entry.Kind.Noun} from the Silo", placement: CommandPlacement.Menu);
    }
}
