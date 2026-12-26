using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Silo.Notebooks;

/// <summary>What a cell holds: text to read, or code to run.</summary>
public enum CellKind
{
    Markdown,
    Code
}

/// <summary>What a piece of a cell's output is.</summary>
public enum OutputKind
{
    /// <summary>Text the code wrote.</summary>
    Text,

    /// <summary>The value the code came to.</summary>
    Value,

    /// <summary>A table (rows and columns).</summary>
    Table,

    Warning,

    Error
}

/// <summary>One piece of a cell's output. A table carries its columns and rows (as text); anything else is text.</summary>
public sealed record CellOutput(OutputKind Kind, string Text, IReadOnlyList<string>? Columns = null, IReadOnlyList<IReadOnlyList<string>>? Rows = null)
{
    /// <summary>The most rows a table output keeps (and saves): a notebook is not where a whole table lives.</summary>
    public const int MaxRows = 500;
}

/// <summary>A cell of a notebook: Markdown text, or code in a language (<see cref="NotebookLanguages" />) with what it last output.</summary>
public sealed class NotebookCell
{
    public NotebookCell(CellKind kind, string source = "", string? language = null)
    {
        Kind     = kind;
        Source   = source;
        Language = language;
    }

    /// <summary>Jupyter's cell id: kept as read, made for a new cell.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public CellKind Kind { get; set; }

    /// <summary>The language of a code cell (<c>csharp</c>, <c>sql</c>...); null for the notebook's own.</summary>
    public string? Language { get; set; }

    public string Source { get; set; }

    /// <summary>What the cell output when it last ran.</summary>
    public List<CellOutput> Outputs { get; } = [];

    /// <summary>Which run of the notebook last ran the cell ([3]); null for one that has not run.</summary>
    public int? ExecutionCount { get; set; }

    /// <summary>The metadata of the cell as it was read, kept so what other tools put there survives a save.</summary>
    internal JObject? Metadata { get; set; }

    /// <summary>
    ///     Files a Markdown cell carries (pasted images), by name: its text shows one as <c>![](attachment:name)</c>. Kept in the
    ///     notebook as Jupyter keeps them (the cell's <c>attachments</c>).
    /// </summary>
    public Dictionary<string, CellAttachment> Attachments { get; } = new(StringComparer.Ordinal);
}

/// <summary>A file a cell carries: its MIME type and its bytes.</summary>
public sealed record CellAttachment(string Mime, byte[] Data);

/// <summary>
///     A notebook: cells of text and code, run in order into a shared state per language (a variable a C# cell makes is there for
///     the next C# cell; a table a SQL cell makes, for the next SQL cell). Kept as a Jupyter notebook (<see cref="Ipynb" />), so
///     a notebook moves between Silo, Jupyter and VS Code.
/// </summary>
public sealed class Notebook
{
    public string Name { get; set; } = "Notebook";

    /// <summary>The language of a code cell that does not name its own.</summary>
    public string Language { get; set; } = NotebookLanguages.Default;

    public List<NotebookCell> Cells { get; } = [];

    /// <summary>The paper it is written on (<see cref="NotebookMotif" />); null for the one that suits the app's theme.</summary>
    public string? Motif { get; set; }

    /// <summary>Whether responses are written out as if by hand (<see cref="OutputView" />).</summary>
    public bool Ghostwriter { get; set; } = true;

    /// <summary>The font code and text are written in, whatever the paper; null for the usual one.</summary>
    public string? CodeFont { get; set; }

    /// <summary>The font responses are written in, whatever the paper; null for the paper's hand.</summary>
    public string? ResponseFont { get; set; }

    /// <summary>Whether responses are written in bold (they are, unless the person turns it off).</summary>
    public bool ResponseBold { get; set; } = true;

    /// <summary>The notebook's metadata as read, kept for a save (Silo writes its own parts over it).</summary>
    internal JObject? Metadata { get; set; }

    /// <summary>The language a cell runs in.</summary>
    public string LanguageOf(NotebookCell cell) => cell.Language ?? Language;

    /// <summary>A new notebook to start with: a heading and an empty code cell.</summary>
    public static Notebook New(string name, string? language = null)
    {
        var notebook = new Notebook { Name = name, Language = language ?? NotebookLanguages.Default };
        notebook.Cells.Add(new NotebookCell(CellKind.Markdown, "# " + name));
        notebook.Cells.Add(new NotebookCell(CellKind.Code));
        return notebook;
    }
}

/// <summary>
///     Reads and writes notebooks as Jupyter's <c>.ipynb</c> (nbformat 4): cells with their source, outputs and execution count, a
///     cell's own language in <c>metadata.silo.language</c> (the way Polyglot notebooks keep it), the notebook's in its
///     <c>kernelspec</c>. A table output is written as text Jupyter can show, and as <c>application/vnd.silo.table+json</c> for Silo.
/// </summary>
public static class Ipynb
{
    private const string TableMime = "application/vnd.silo.table+json";

    public static string Write(Notebook notebook)
    {
        var metadata = notebook.Metadata?.DeepClone() as JObject ?? new JObject();
        var language = NotebookLanguages.Find(notebook.Language);
        metadata["kernelspec"] = new JObject
                                 {
                                     ["name"]         = "silo-" + notebook.Language,
                                     ["display_name"] = "Silo (" + (language?.DisplayName ?? notebook.Language) + ")",
                                     ["language"]     = language?.JupyterName ?? notebook.Language
                                 };
        metadata["language_info"] = new JObject { ["name"] = language?.JupyterName ?? notebook.Language };
        var silo = new JObject { ["name"] = notebook.Name, ["language"] = notebook.Language, ["motif"] = notebook.Motif, ["ghostwriter"] = notebook.Ghostwriter };
        if (notebook.CodeFont is { } codeFont) silo["codeFont"]             = codeFont;
        if (notebook.ResponseFont is { } responseFont) silo["responseFont"] = responseFont;
        if (!notebook.ResponseBold) silo["responseBold"]                    = false;
        metadata["silo"] = silo;

        var cells = new JArray();
        foreach (var cell in notebook.Cells)
        {
            var cellMeta = cell.Metadata?.DeepClone() as JObject ?? new JObject();
            var o = new JObject
                    {
                        ["cell_type"] = cell.Kind == CellKind.Markdown ? "markdown" : "code",
                        ["id"]        = cell.Id,
                        ["metadata"]  = cellMeta,
                        ["source"]    = Lines(cell.Source)
                    };
            if (cell.Kind == CellKind.Markdown && cell.Attachments.Count > 0)
                o["attachments"] = new JObject(cell.Attachments.Select(a => new JProperty(a.Key, new JObject { [a.Value.Mime] = Convert.ToBase64String(a.Value.Data) })));

            if (cell.Kind == CellKind.Code)
            {
                if (cell.Language is { } own) cellMeta["silo"] = new JObject { ["language"] = own };
                o["execution_count"] = cell.ExecutionCount is { } n ? n : JValue.CreateNull();
                o["outputs"]         = new JArray(cell.Outputs.Select(output => WriteOutput(output, cell.ExecutionCount)));
            }

            cells.Add(o);
        }

        var root = new JObject { ["cells"] = cells, ["metadata"] = metadata, ["nbformat"] = 4, ["nbformat_minor"] = 5 };
        return root.ToString(Formatting.Indented);
    }

    private static JObject WriteOutput(CellOutput output, int? count)
    {
        switch (output.Kind)
        {
            case OutputKind.Text:
            case OutputKind.Warning:
                return new JObject { ["output_type"] = "stream", ["name"] = output.Kind == OutputKind.Text ? "stdout" : "stderr", ["text"] = Lines(output.Text) };

            case OutputKind.Error:
                return new JObject
                       {
                           ["output_type"] = "error", ["ename"] = "Error", ["evalue"] = output.Text,
                           ["traceback"]   = new JArray(output.Text.Split('\n').Select(l => l.TrimEnd('\r')))
                       };

            default:
                var data = new JObject { ["text/plain"] = Lines(output.Text) };
                if (output.Kind == OutputKind.Table && output.Columns is not null)
                    data[TableMime] = new JObject
                                      {
                                          ["columns"] = new JArray(output.Columns),
                                          ["rows"]    = new JArray((output.Rows ?? []).Select(r => new JArray(r)))
                                      };
                return new JObject
                       {
                           ["output_type"] = "execute_result", ["execution_count"] = count is { } n ? n : JValue.CreateNull(),
                           ["data"]        = data, ["metadata"] = new JObject()
                       };
        }
    }

    /// <exception cref="JsonException">The text is not a notebook.</exception>
    public static Notebook Read(string json, string? name = null)
    {
        var root = JObject.Parse(json);
        if (root["cells"] is not JArray cells) throw new JsonException("This is not a notebook: it has no cells.");

        var metadata = root["metadata"] as JObject ?? new JObject();
        var notebook = new Notebook
                       {
                           Metadata = metadata,
                           Name     = (string?)metadata.SelectToken("silo.name") ?? name ?? "Notebook",
                           Language = (string?)metadata.SelectToken("silo.language")
                                      ?? NotebookLanguages.FromJupyter((string?)metadata.SelectToken("kernelspec.language") ?? (string?)metadata.SelectToken("language_info.name"))
                                      ?? NotebookLanguages.Default,
                           Motif       = (string?)metadata.SelectToken("silo.motif"),
                           Ghostwriter  = (bool?)metadata.SelectToken("silo.ghostwriter") ?? true,
                           CodeFont     = (string?)metadata.SelectToken("silo.codeFont"),
                           ResponseFont = (string?)metadata.SelectToken("silo.responseFont"),
                           ResponseBold = (bool?)metadata.SelectToken("silo.responseBold") ?? true
                       };

        foreach (var c in cells.OfType<JObject>())
        {
            string type = (string?)c["cell_type"] ?? "code";
            if (type == "raw") type = "markdown"; // shown as text: Silo has no raw cells
            var cell = new NotebookCell(type == "markdown" ? CellKind.Markdown : CellKind.Code, Text(c["source"]))
                       {
                           Metadata       = c["metadata"] as JObject,
                           ExecutionCount = c["execution_count"]?.Type == JTokenType.Integer ? (int)c["execution_count"]! : null
                       };
            if ((string?)c["id"] is { Length: > 0 } id) cell.Id = id;
            cell.Language = (string?)c.SelectToken("metadata.silo.language")
                            ?? NotebookLanguages.FromJupyter((string?)c.SelectToken("metadata.dotnet_interactive.language") ??
                                                             (string?)c.SelectToken("metadata.polyglot_notebook.kernelName"));
            if (cell.Language == notebook.Language) cell.Language = null;

            if (c["attachments"] is JObject attachments)
                foreach (var attachment in attachments.Properties())
                    if (attachment.Value is JObject bundle && bundle.Properties().FirstOrDefault() is { } first)
                        try
                        {
                            cell.Attachments[attachment.Name] = new CellAttachment(first.Name, Convert.FromBase64String(Text(first.Value)));
                        }
                        catch (FormatException)
                        {
                            // not base64: left out
                        }

            if (c["outputs"] is JArray outputs)
                foreach (var output in outputs.OfType<JObject>())
                    if (ReadOutput(output) is { } read)
                        cell.Outputs.Add(read);

            notebook.Cells.Add(cell);
        }

        return notebook;
    }

    private static CellOutput? ReadOutput(JObject output)
    {
        switch ((string?)output["output_type"])
        {
            case "stream":
                return new CellOutput((string?)output["name"] == "stderr" ? OutputKind.Warning : OutputKind.Text, Text(output["text"]).TrimEnd('\n'));
            case "error":
                var trace = output["traceback"] is JArray t && t.Count > 0 ? string.Join("\n", t.Select(l => (string?)l)) : null;
                return new CellOutput(OutputKind.Error, trace ?? $"{(string?)output["ename"]}: {(string?)output["evalue"]}");
            case "execute_result":
            case "display_data":
                if (output.SelectToken("data") is not JObject data) return null;
                if (data[TableMime] is JObject table)
                {
                    var columns = (table["columns"] as JArray)?.Select(c => (string?)c ?? "").ToList() ?? [];
                    var rows = (table["rows"] as JArray)?.OfType<JArray>().Select(r => (IReadOnlyList<string>)r.Select(c => (string?)c ?? "").ToList()).ToList() ?? [];
                    return new CellOutput(OutputKind.Table, Text(data["text/plain"]), columns, rows);
                }

                return data["text/plain"] is { } plain ? new CellOutput(OutputKind.Value, Text(plain)) : new CellOutput(OutputKind.Value, "(" + string.Join(", ", data.Properties().Select(p => p.Name)) + ")");
            default:
                return null;
        }
    }

    /// <summary>Jupyter keeps text as a list of lines, each with its line break; a single string is allowed too.</summary>
    private static string Text(JToken? token) => token switch
                                                 {
                                                     JArray lines => string.Concat(lines.Select(l => (string?)l)),
                                                     null         => string.Empty,
                                                     _            => (string?)token ?? string.Empty
                                                 };

    private static JArray Lines(string text)
    {
        var parts = text.Replace("\r\n", "\n").Split('\n');
        var array = new JArray();
        for (int i = 0; i < parts.Length; i++)
        {
            if (i == parts.Length - 1 && parts[i].Length == 0) break;
            array.Add(i < parts.Length - 1 ? parts[i] + "\n" : parts[i]);
        }

        return array;
    }
}
