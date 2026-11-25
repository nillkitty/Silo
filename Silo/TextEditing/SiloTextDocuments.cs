using Silo.Model;
using Silo.Notebooks;
using Silo.Storage;
using Silo.Ui.Windows;

namespace Silo.TextEditing;

/// <summary>
///     The scripts and text snippets kept in a Silo (<see cref="SiloDocumentKind.Scripts" />, <see cref="SiloDocumentKind.Snippets" />): each a
///     <see cref="SiloTextDocument" /> under its own prefix, so it has a folder of its own, opened in the text editor.
/// </summary>
public static class SiloTextDocuments
{
    /// <summary>Makes one, keeps it in the Silo at once (so it is listed even before anything is typed) and opens it.</summary>
    public static void New(OpenSilo silo, SiloDocumentKind kind, TextLanguage language, string? stem = null)
    {
        if (SiloDocuments.StoreOf(silo) is null)
        {
            App.Status($"{silo.Name} cannot keep a {kind.Noun}");
            return;
        }

        string name = SiloDocuments.NewName(silo, kind, stem);
        var    doc  = new SiloTextDocument { Name = name, Language = language.ToString(), Text = string.Empty };
        SiloDocuments.Save(silo, kind, name, StoredCodec.Serialize(doc));
        Open(silo, kind, name);
    }

    public static void Open(OpenSilo silo, SiloDocumentKind kind, string name)
    {
        if (SiloDocuments.StoreOf(silo) is { } store) TextEditors.Open(new StoredTextResource(store, kind.Prefix + name, StoredScope.Shared, silo));
    }

    /// <summary>The language it is written in; null when it cannot be read.</summary>
    public static TextLanguage? LanguageOf(OpenSilo silo, SiloDocumentKind kind, string name)
    {
        string? data = SiloDocuments.Load(silo, kind, name);
        if (data is null) return null;

        try
        {
            return TextLanguageNames.Parse(StoredCodec.Deserialize<SiloTextDocument>(data)?.Language);
        }
        catch (Exception)
        {
            return null; // damaged: its name and date say enough
        }
    }

    public static void Rename(OpenSilo silo, SiloDocumentKind kind, string name)
    {
        if (EditorOf(silo, kind, name) is { } open)
        {
            App.Status($"Close the {kind.Noun}'s tab to rename it");
            TextEditors.Reveal(open);
            return;
        }

        string? newName = PromptDialog.Ask($"Rename {kind.Title}", $"The {kind.Noun}'s new name:", "Rename", name)?.Trim();
        if (newName is null || newName == name) return;
        if (SiloDocuments.Problem(newName) is { } problem) App.Status(problem);
        else if (!SiloDocuments.Rename(silo, kind, name, newName)) App.Status($"There is already a {kind.Noun} called {newName}");
    }

    public static void Delete(OpenSilo silo, SiloDocumentKind kind, string name)
    {
        if (MessageBox.Show(Application.Current?.MainWindow!, $"Delete the {kind.Noun} {name} from {silo.Name}?", $"Delete {kind.Title}", MessageBoxButton.OKCancel,
                            MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        if (EditorOf(silo, kind, name) is { } open) (Application.Current?.MainWindow as MainWindow)?.Documents?.Close(open.Resource.Key);
        SiloDocuments.Delete(silo, kind, name);
    }

    private static TextEditorView? EditorOf(OpenSilo silo, SiloDocumentKind kind, string name) =>
        TextEditors.OpenEditors.FirstOrDefault(e => e.Resource is StoredTextResource s && ReferenceEquals(s.Silo, silo) &&
                                                    string.Equals(s.StoredKey, kind.Prefix + name, StringComparison.OrdinalIgnoreCase));
}
