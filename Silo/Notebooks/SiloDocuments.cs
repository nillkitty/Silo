using System.IO;
using Newtonsoft.Json;
using Silo.Commanding;
using Silo.Model;
using Silo.Providers.Data;
using Silo.Storage;
using Silo.TextEditing;

namespace Silo.Notebooks;

/// <summary>A kind of document a Silo keeps by name in its <c>Stored</c> table: notebooks, playgrounds, scripts, text snippets.</summary>
/// <param name="Prefix">What the key starts with (<c>notebook:</c>).</param>
/// <param name="TypeName">The type name the value is stored with.</param>
/// <param name="Noun">What one is called ("notebook"), for messages.</param>
/// <param name="Location">Where it sits in the Silo, for the New menu (<see cref="NewLocations" />).</param>
/// <param name="IconKey">Its icon, and its folder's.</param>
/// <param name="Name">Its name in title case, when that is not simply the noun's first letter raised ("Text Snippet").</param>
public sealed record SiloDocumentKind(string Prefix, string TypeName, string Noun, string Location, string IconKey, string? Name = null)
{
    public static readonly SiloDocumentKind Notebooks   = new("notebook:",   "Silo.Notebook",   "notebook",   NewLocations.Notebooks,   NotebookIcons.Notebook);
    public static readonly SiloDocumentKind Playgrounds = new("playground:", "Silo.Playground", "playground", NewLocations.Playgrounds, NotebookIcons.Playground);

    /// <summary>A script kept in the Silo: a <see cref="SiloTextDocument" /> in a script language, edited in the text editor.</summary>
    public static readonly SiloDocumentKind Scripts = new("script:", SiloTextDocument.TypeName, "script", NewLocations.Scripts, "SourceCode");

    /// <summary>A piece of text kept in the Silo: a plain-text <see cref="SiloTextDocument" />, edited in the text editor.</summary>
    public static readonly SiloDocumentKind Snippets = new("snippet:", SiloTextDocument.TypeName, "text snippet", NewLocations.Snippets, "Document", "Text Snippet");

    /// <summary>Every kind, in the order their folders are listed.</summary>
    public static IReadOnlyList<SiloDocumentKind> All { get; } = [Notebooks, Playgrounds, Scripts, Snippets];

    /// <summary>"Notebook" (for "Notebook 3").</summary>
    public string Title => Name ?? char.ToUpperInvariant(Noun[0]) + Noun[1..];

    /// <summary>What its folder is called ("Notebooks").</summary>
    public string Plural => Title + "s";

    /// <summary>Whether it is a <see cref="SiloTextDocument" />, opened in the text editor.</summary>
    public bool IsText => TypeName == SiloTextDocument.TypeName;
}

/// <summary>One document of a kind, as listed: its name and when it was last saved.</summary>
public sealed record SiloDocumentEntry(SiloDocumentKind Kind, string Name, DateTime Modified);

/// <summary>
///     The notebooks and playgrounds kept in a Silo: shared by everyone who opens it (<see cref="StoredScope.Shared" />), one row each
///     under <c>notebook:&lt;name&gt;</c> or <c>playground:&lt;name&gt;</c>. Saving one changes the Silo (it is saved with it).
/// </summary>
public static class SiloDocuments
{
    public static IStoredStore? StoreOf(OpenSilo? silo) => silo?.Data as IStoredStore;

    /// <summary>The documents of <paramref name="kind" /> in the Silo, most recently saved first.</summary>
    public static IReadOnlyList<SiloDocumentEntry> List(OpenSilo? silo, SiloDocumentKind kind)
    {
        if (StoreOf(silo) is not { } store) return [];

        try
        {
            return store.ListStored(kind.Prefix, StoredScope.Shared)
                        .Where(r => r.Key.Length > kind.Prefix.Length)
                        .Select(r => new SiloDocumentEntry(kind, r.Key[kind.Prefix.Length..], r.Modified))
                        .OrderByDescending(e => e.Modified)
                        .ToList();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Listing the {Kind}s failed", kind.Noun);
            return [];
        }
    }

    public static bool Exists(OpenSilo? silo, SiloDocumentKind kind, string name) =>
        StoreOf(silo)?.GetStored(kind.Prefix + name, StoredScope.Shared) is not null;

    /// <summary>What is kept under the name; null when nothing is.</summary>
    public static string? Load(OpenSilo? silo, SiloDocumentKind kind, string name) =>
        StoreOf(silo)?.GetStored(kind.Prefix + name, StoredScope.Shared)?.Data;

    /// <exception cref="InvalidOperationException">The Silo cannot keep it (none is open, or it is read-only).</exception>
    public static void Save(OpenSilo? silo, SiloDocumentKind kind, string name, string data)
    {
        if (StoreOf(silo) is not { } store) throw new InvalidOperationException($"There is no Silo to keep the {kind.Noun} in.");
        if (silo is { IsWritable: false }) throw new InvalidOperationException($"{silo.Name} is read-only: the {kind.Noun} cannot be saved in it.");

        store.SetStored(kind.Prefix + name, kind.TypeName, StoredCodec.Json, data, StoredScope.Shared);
        Stored.RaiseChanged(kind.Prefix + name, StoredScope.Shared, false);
    }

    public static bool Delete(OpenSilo? silo, SiloDocumentKind kind, string name)
    {
        if (StoreOf(silo) is not { } store || !store.DeleteStored(kind.Prefix + name, StoredScope.Shared)) return false;

        Stored.RaiseChanged(kind.Prefix + name, StoredScope.Shared, true);
        return true;
    }

    /// <summary>Gives a document another name (false when the new name is taken, or there is nothing under the old one).</summary>
    public static bool Rename(OpenSilo? silo, SiloDocumentKind kind, string name, string newName)
    {
        if (string.Equals(name, newName, StringComparison.Ordinal)) return true;
        if (Load(silo, kind, name) is not { } data || (Exists(silo, kind, newName) && !string.Equals(name, newName, StringComparison.OrdinalIgnoreCase))) return false;

        if (string.Equals(name, newName, StringComparison.OrdinalIgnoreCase)) Delete(silo, kind, name); // a change of case only: the key compares without it
        Save(silo, kind, newName, data);
        Delete(silo, kind, name);
        return true;
    }

    /// <summary>A name no document of the kind has yet: "<paramref name="stem" /> 1", "<paramref name="stem" /> 2"...</summary>
    public static string NewName(OpenSilo? silo, SiloDocumentKind kind, string? stem = null)
    {
        stem ??= kind.Title;
        var taken = List(silo, kind).Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 1;; i++)
            if (!taken.Contains($"{stem} {i}"))
                return $"{stem} {i}";
    }

    /// <summary>Whether <paramref name="name" /> can name a document (not blank, no control characters).</summary>
    public static string? Problem(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "A name is needed" : name.Any(char.IsControl) ? "A name cannot hold control characters" : null;
}

/// <summary>Where a notebook comes from and is saved to: the Silo, a file, or nowhere yet.</summary>
public abstract class NotebookSource
{
    /// <summary>The tab key: one tab per notebook.</summary>
    public abstract string Key { get; }

    public abstract string Title { get; }

    /// <summary>Where it is, in words, for the status line and tooltips.</summary>
    public abstract string Location { get; }

    public virtual bool      CanSave   => true;
    public virtual bool      CanRename => false;
    public virtual OpenSilo? Silo      => null;

    public abstract Notebook Load();

    public abstract void Save(Notebook notebook);

    /// <summary>Gives it another name (only when <see cref="CanRename" />); false when the name is taken.</summary>
    public virtual bool Rename(string name) => false;
}

/// <summary>A notebook kept in a Silo (<see cref="SiloDocuments" />).</summary>
public sealed class StoredNotebookSource(OpenSilo silo, string name) : NotebookSource
{
    public string Name { get; private set; } = name;

    public override string    Key       => $"notebook:{TextEditors.SiloKey(silo)}:{Name.ToUpperInvariant()}";
    public override string    Title     => Name;
    public override string    Location  => $"Notebook in {silo.Name}";
    public override bool      CanSave   => silo.IsWritable;
    public override bool      CanRename => silo.IsWritable;
    public override OpenSilo? Silo      => silo;

    public override Notebook Load()
    {
        string? data = SiloDocuments.Load(silo, SiloDocumentKind.Notebooks, Name);
        var notebook = data is null ? Notebook.New(Name) : Ipynb.Read(data, Name);
        notebook.Name = Name;
        return notebook;
    }

    public override void Save(Notebook notebook)
    {
        notebook.Name = Name;
        SiloDocuments.Save(silo, SiloDocumentKind.Notebooks, Name, Ipynb.Write(notebook));
    }

    public override bool Rename(string name)
    {
        if (!SiloDocuments.Exists(silo, SiloDocumentKind.Notebooks, Name))
        {
            Name = name; // never saved: the next save is under the new name
            return true;
        }

        if (!SiloDocuments.Rename(silo, SiloDocumentKind.Notebooks, Name, name)) return false;
        Name = name;
        return true;
    }
}

/// <summary>A notebook in an <c>.ipynb</c> file.</summary>
public sealed class FileNotebookSource(string path) : NotebookSource
{
    public string Path { get; } = System.IO.Path.GetFullPath(path);

    public override string Key      => "notebook:file:" + Path.ToUpperInvariant();
    public override string Title    => System.IO.Path.GetFileName(Path);
    public override string Location => Path;

    public override Notebook Load() =>
        File.Exists(Path) ? Ipynb.Read(File.ReadAllText(Path), System.IO.Path.GetFileNameWithoutExtension(Path)) : Notebook.New(System.IO.Path.GetFileNameWithoutExtension(Path));

    public override void Save(Notebook notebook)
    {
        // through a file beside it, so a failed write does not leave half a notebook
        string temp = Path + ".saving";
        File.WriteAllText(temp, Ipynb.Write(notebook));
        File.Move(temp, Path, true);
    }
}

/// <summary>A notebook not kept anywhere yet: saving it asks where (a file).</summary>
public sealed class UntitledNotebookSource(string name) : NotebookSource
{
    private readonly string _key = "notebook:untitled:" + Guid.NewGuid().ToString("N");

    public override string Key      => _key;
    public override string Title    => name;
    public override string Location => "Not saved yet";
    public override bool   CanSave  => false;

    public override Notebook Load() => Notebook.New(name);

    public override void Save(Notebook notebook) => throw new InvalidOperationException("This notebook is not kept anywhere yet: save it as a file.");
}

/// <summary>A playground: code in one language that runs afresh each time, kept in a Silo as JSON.</summary>
public sealed class Playground
{
    public string Name     { get; set; } = "Playground";
    public string Language { get; set; } = NotebookLanguages.Default;
    public string Code     { get; set; } = string.Empty;

    /// <summary>Whether it runs by itself a moment after typing stops.</summary>
    public bool AutoRun { get; set; } = true;

    public string ToJson() => JsonConvert.SerializeObject(this, Formatting.Indented);

    public static Playground FromJson(string json, string name)
    {
        var playground = JsonConvert.DeserializeObject<Playground>(json) ?? new Playground();
        playground.Name = name;
        return playground;
    }

    /// <summary>What a new playground starts with, so it shows what it does on the first run.</summary>
    public static string Sample(string language) => language switch
                                                    {
                                                        "sql"        => "SELECT range AS n, n * n AS square\nFROM range(1, 11);",
                                                        "powershell" => "Get-Process | Sort-Object CPU -Descending | Select-Object -First 10 Name, Id, CPU",
                                                        "fsharp"     => "[ for n in 1 .. 10 -> n, n * n ]",
                                                        _            => "Enumerable.Range(1, 10).Select(n => new { n, Square = n * n })"
                                                    };
}
