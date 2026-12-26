using Silo.Connectors;
using Silo.DbModel.Global;
using Silo.Drawio.Options;
using Silo.Drawio.Mx;
using Silo.Drawio;
using Silo.Model;
using Silo.Notebooks;
using Silo.Providers.Data;
using Silo.Providers.Definitions;
using Silo.Storage;
using Silo.Tabular;
using Silo.TextEditing;
using Silo.Typing;
using Silo.Ui.Windows.Connecting;
using Typing;

namespace Silo.Scripting;

/// <summary>One item kept in a Silo, as <see cref="SiloItems.List" /> lists it.</summary>
/// <param name="Kind">What it is: one of <see cref="SiloItems.Kinds" /> (<c>enum</c>, <c>table</c>, <c>notebook</c>...).</param>
/// <param name="Name">Its name, which is what the other <see cref="SiloItems" /> members take.</param>
/// <param name="Id">Its number in the Silo, when it has one.</param>
/// <param name="Modified">When it last changed, when that is known.</param>
/// <param name="Value">The record itself (an <c>EnumRecord</c>, a <c>Diagram</c>, an <c>AuthoredTable</c>...), for more than the name.</param>
public sealed record SiloItem(string Kind, string Name, long? Id, DateTime? Modified, object? Value)
{
    public override string ToString() => $"{Kind,-11} {Name}";
}

/// <summary>
///     The items kept in a Silo, by kind, for create / read / update / delete from scripts, the Terminal and <c>silo action</c>.
///     A kind is a word (<see cref="Kinds" />); content is text: an enum's values one per line (<c>Label</c> or <c>Label = Value</c>),
///     a syntax's pattern, a table's sheet JSON, a diagram's draw.io XML, a script's or snippet's text, a notebook's .ipynb JSON,
///     a playground's code, a stored value's text. Every change is in the Silo at once and saved with it.
/// </summary>
public sealed class SiloItems
{
    private readonly OpenSilo? _silo;

    internal SiloItems(OpenSilo? silo) => _silo = silo;

    /// <summary>The kinds of item, as the other members take them.</summary>
    public static IReadOnlyList<string> Kinds { get; } =
        ["enum", "syntax", "table", "diagram", "connection", "binding", "notebook", "playground", "script", "snippet", "stored"];

    /// <summary>The Silo these items are in (the active one, unless another was asked for).</summary>
    public OpenSilo Silo => SiloApi.Require(_silo);

    /// <summary>Every item of a kind, or of every kind when <paramref name="kind" /> is null.</summary>
    public IReadOnlyList<SiloItem> List(string? kind = null)
    {
        return SiloApi.OnUi(() =>
                            {
                                var silo  = Silo;
                                var kinds = kind is null ? Kinds : [Normal(kind)];
                                return (IReadOnlyList<SiloItem>) kinds.SelectMany(k => ListOf(silo, k)).ToList();
                            });
    }

    /// <summary>The names of the items of a kind, for completion.</summary>
    public IReadOnlyList<string> Names(string kind) => List(kind).Select(i => i.Name).ToList();

    /// <summary>The item of this kind with this name (or number); null when there is none.</summary>
    public SiloItem? Get(string kind, string name)
    {
        var items = List(kind);
        return items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))
               ?? (long.TryParse(name, out long id) ? items.FirstOrDefault(i => i.Id == id) : null);
    }

    /// <summary>An item's content as text (see the class remarks for what that is for each kind).</summary>
    public string? Read(string kind, string name)
    {
        return SiloApi.OnUi(() =>
                            {
                                var item = Require(kind, name);
                                return item.Kind switch
                                       {
                                           "enum"       => string.Join(Environment.NewLine, ((EnumRecord) item.Value!).Values.Select(v => v.Value is null ? v.Name : $"{v.Name} = {v.Value}")),
                                           "syntax"     => ((SyntaxRecord) item.Value!).Pattern,
                                           "table"      => ((AuthoredTable) item.Value!).DataJson,
                                           "diagram"    => ((Diagram) item.Value!).Xml,
                                           "connection" => ((ConnectionRecord) item.Value!).SourceUri?.ToString(),
                                           "script" or "snippet" => TextOf(SiloDocuments.Load(Silo, DocKind(item.Kind), item.Name)),
                                           "playground" => SiloDocuments.Load(Silo, SiloDocumentKind.Playgrounds, item.Name) is { } json ? Playground.FromJson(json, item.Name).Code : null,
                                           "notebook"   => SiloDocuments.Load(Silo, SiloDocumentKind.Notebooks, item.Name),
                                           "stored"     => StoredText((StoredRecord) item.Value!),
                                           _            => item.Value?.ToString()
                                       };
                            });
    }

    /// <summary>
    ///     Makes an item. <paramref name="content" /> is what it starts with (empty when null); <paramref name="language" /> is the
    ///     language of a script, notebook or playground (<c>csharp</c>, <c>powershell</c>...). For a connection the content is its
    ///     address (a path or a URI).
    /// </summary>
    public SiloItem Create(string kind, string name, string? content = null, string? language = null)
    {
        return SiloApi.OnUi(() =>
                            {
                                string k    = Normal(kind);
                                var    silo = Writable();
                                if (Get(k, name) is not null) throw new InvalidOperationException($"There is already a {k} called '{name}'.");

                                switch (k)
                                {
                                    case "enum":
                                    {
                                        var store = Store<IEnumStore>(silo, k);
                                        var draft = Numbered(EnumRecord.Create(name.Trim()), ParseValues(content));
                                        store.SaveEnum(EnumRules.Require(draft, store.GetEnums().Select(e => e.Name)));
                                        DefinitionEvents.RaiseChanged();
                                        break;
                                    }
                                    case "syntax":
                                        Store<ISyntaxStore>(silo, k).SaveSyntax(new SyntaxRecord(0, name.Trim(), null, null, global::Silo.DbModel.Meta.SyntaxKind.Pattern, null, content ?? ".*", null));
                                        DefinitionEvents.RaiseChanged();
                                        break;
                                    case "table":
                                    {
                                        var table = new AuthoredTable { Name = name.Trim() };
                                        if (string.IsNullOrWhiteSpace(content)) table.WriteSheet(TableTemplate.PlainText.Build());
                                        else table.DataJson = SheetData.FromJson(content).ToJson();
                                        Store<ITableStore>(silo, k).SaveTable(table);
                                        TableEditors.RaiseChanged();
                                        break;
                                    }
                                    case "diagram":
                                        Store<IDiagramStore>(silo, k).SaveDiagram(new Diagram
                                                                                  {
                                                                                      Name = name.Trim(), Kind = "canvas", Profile = DrawioProfiles.Canvas,
                                                                                      Xml  = string.IsNullOrWhiteSpace(content) ? DrawioDocument.EmptyXml : content
                                                                                  });
                                        DiagramEvents.RaiseChanged();
                                        break;
                                    case "connection":
                                        Connect(silo, name.Trim(), content ?? throw new ArgumentException("A connection needs its address (a path or a URI) as its content."));
                                        break;
                                    case "notebook":
                                        SiloDocuments.Save(silo, SiloDocumentKind.Notebooks, name,
                                                           string.IsNullOrWhiteSpace(content) ? Ipynb.Write(Notebook.New(name, language)) : Ipynb.Write(Ipynb.Read(content, name)));
                                        break;
                                    case "playground":
                                        SiloDocuments.Save(silo, SiloDocumentKind.Playgrounds, name,
                                                           new Playground { Name = name, Language = language ?? NotebookLanguages.Default, Code = content ?? string.Empty }.ToJson());
                                        break;
                                    case "script" or "snippet":
                                        SiloDocuments.Save(silo, DocKind(k), name, StoredCodec.Serialize(new SiloTextDocument
                                                                                                         {
                                                                                                             Name     = name,
                                                                                                             Language = (language is null ? k == "script" ? TextLanguage.PowerShell : TextLanguage.PlainText : TextLanguageNames.Parse(language)).ToString(),
                                                                                                             Text     = content ?? string.Empty
                                                                                                         }));
                                        break;
                                    case "stored":
                                        SetStored(silo, name, content ?? string.Empty);
                                        break;
                                    default:
                                        throw new NotSupportedException($"A {k} cannot be made from a script; use its New menu entry.");
                                }

                                return Require(k, name);
                            });
    }

    /// <summary>Replaces an item's content (see the class remarks for what that is for each kind).</summary>
    public SiloItem Update(string kind, string name, string content)
    {
        return SiloApi.OnUi(() =>
                            {
                                var item = Require(kind, name);
                                var silo = Writable();
                                switch (item.Kind)
                                {
                                    case "enum":
                                    {
                                        var store   = Store<IEnumStore>(silo, item.Kind);
                                        var current = (EnumRecord) item.Value!;
                                        // values that keep their label keep their id, so what refers to them still does
                                        var values = ParseValues(content).Select(v => current.Values.FirstOrDefault(o => string.Equals(o.Name, v.Name, StringComparison.OrdinalIgnoreCase)) is { } old
                                                                                          ? v with { Id = old.Id, Description = old.Description }
                                                                                          : v).ToList();
                                        store.SaveEnum(EnumRules.Require(Numbered(current with { Values = [] }, values), store.GetEnums().Where(e => e.Id != current.Id).Select(e => e.Name)));
                                        DefinitionEvents.RaiseChanged();
                                        break;
                                    }
                                    case "syntax":
                                        Store<ISyntaxStore>(silo, item.Kind).SaveSyntax((SyntaxRecord) item.Value! with { Pattern = content });
                                        DefinitionEvents.RaiseChanged();
                                        break;
                                    case "table":
                                    {
                                        var table = ((AuthoredTable) item.Value!).Clone();
                                        table.DataJson = SheetData.FromJson(content).ToJson();
                                        table.Modified = DateTime.UtcNow;
                                        Store<ITableStore>(silo, item.Kind).SaveTable(table);
                                        TableEditors.RaiseChanged();
                                        break;
                                    }
                                    case "diagram":
                                    {
                                        var diagram = ((Diagram) item.Value!).Clone();
                                        diagram.Xml      = content;
                                        diagram.Modified = DateTime.UtcNow;
                                        Store<IDiagramStore>(silo, item.Kind).SaveDiagram(diagram);
                                        DiagramEvents.RaiseChanged();
                                        break;
                                    }
                                    case "notebook":
                                        SiloDocuments.Save(silo, SiloDocumentKind.Notebooks, item.Name, Ipynb.Write(Ipynb.Read(content, item.Name)));
                                        break;
                                    case "playground":
                                    {
                                        var playground = SiloDocuments.Load(silo, SiloDocumentKind.Playgrounds, item.Name) is { } json ? Playground.FromJson(json, item.Name) : new Playground { Name = item.Name };
                                        playground.Code = content;
                                        SiloDocuments.Save(silo, SiloDocumentKind.Playgrounds, item.Name, playground.ToJson());
                                        break;
                                    }
                                    case "script" or "snippet":
                                    {
                                        var kind2 = DocKind(item.Kind);
                                        var doc   = Doc(SiloDocuments.Load(silo, kind2, item.Name)) ?? new SiloTextDocument { Name = item.Name };
                                        doc.Text = content;
                                        SiloDocuments.Save(silo, kind2, item.Name, StoredCodec.Serialize(doc));
                                        break;
                                    }
                                    case "stored":
                                        SetStored(silo, item.Name, content);
                                        break;
                                    default:
                                        throw new NotSupportedException($"A {item.Kind} cannot be changed from a script; open it instead.");
                                }

                                return Require(item.Kind, item.Name);
                            });
    }

    /// <summary>Gives an item another name.</summary>
    public SiloItem Rename(string kind, string name, string newName)
    {
        return SiloApi.OnUi(() =>
                            {
                                var item = Require(kind, name);
                                var silo = Writable();
                                newName = newName.Trim();
                                if (newName.Length == 0) throw new ArgumentException("The new name is blank.");

                                switch (item.Kind)
                                {
                                    case "enum":
                                    {
                                        var store = Store<IEnumStore>(silo, item.Kind);
                                        var e     = (EnumRecord) item.Value!;
                                        store.SaveEnum(EnumRules.Require(e with { Name = newName }, store.GetEnums().Where(o => o.Id != e.Id).Select(o => o.Name)));
                                        DefinitionEvents.RaiseChanged();
                                        break;
                                    }
                                    case "syntax":
                                        Store<ISyntaxStore>(silo, item.Kind).SaveSyntax((SyntaxRecord) item.Value! with { Name = newName });
                                        DefinitionEvents.RaiseChanged();
                                        break;
                                    case "table":
                                    {
                                        var table = ((AuthoredTable) item.Value!).Clone();
                                        table.Name = newName;
                                        Store<ITableStore>(silo, item.Kind).SaveTable(table);
                                        TableEditors.RaiseChanged();
                                        break;
                                    }
                                    case "diagram":
                                    {
                                        var diagram = ((Diagram) item.Value!).Clone();
                                        diagram.Name = newName;
                                        Store<IDiagramStore>(silo, item.Kind).SaveDiagram(diagram);
                                        DiagramEvents.RaiseChanged();
                                        break;
                                    }
                                    case "notebook" or "playground" or "script" or "snippet":
                                        if (!SiloDocuments.Rename(silo, DocKind(item.Kind), item.Name, newName))
                                            throw new InvalidOperationException($"There is already a {item.Kind} called '{newName}'.");
                                        break;
                                    case "stored":
                                    {
                                        var r = (StoredRecord) item.Value!;
                                        var s = Store<IStoredStore>(silo, item.Kind);
                                        s.SetStored(newName, r.TypeName, r.Format, r.Data, r.Scope);
                                        s.DeleteStored(r.Key, r.Scope);
                                        Stored.RaiseChanged(newName, r.Scope, false);
                                        Stored.RaiseChanged(r.Key, r.Scope, true);
                                        break;
                                    }
                                    default:
                                        throw new NotSupportedException($"A {item.Kind} cannot be renamed from a script.");
                                }

                                return Require(item.Kind, newName);
                            });
    }

    /// <summary>Takes an item out of the Silo (no question is asked). False when there was none.</summary>
    public bool Delete(string kind, string name)
    {
        return SiloApi.Wait(SiloApi.OnUiAsync(async () =>
                                              {
                                                  if (Get(kind, name) is not { } item) return false;
                                                  var silo = Writable();
                                                  switch (item.Kind)
                                                  {
                                                      case "enum":
                                                          Store<IEnumStore>(silo, item.Kind).DeleteEnum((int) item.Id!);
                                                          DefinitionEvents.RaiseChanged();
                                                          break;
                                                      case "syntax":
                                                          Store<ISyntaxStore>(silo, item.Kind).DeleteSyntax((int) item.Id!);
                                                          DefinitionEvents.RaiseChanged();
                                                          break;
                                                      case "table":
                                                          Store<ITableStore>(silo, item.Kind).DeleteTable((int) item.Id!);
                                                          TableEditors.RaiseChanged();
                                                          break;
                                                      case "diagram":
                                                          Store<IDiagramStore>(silo, item.Kind).DeleteDiagram((int) item.Id!);
                                                          DiagramEvents.RaiseChanged();
                                                          break;
                                                      case "binding":
                                                          Store<IDataBindingStore>(silo, item.Kind).DeleteDataBinding((int) item.Id!);
                                                          break;
                                                      case "connection":
                                                          if (silo.ConnectionOfRecord(item.Id!.Value) is { } live) await silo.RemoveConnectionAsync(live);
                                                          else Store<IConnectionStore>(silo, item.Kind).ForgetConnection(item.Id!.Value);
                                                          break;
                                                      case "notebook" or "playground" or "script" or "snippet":
                                                          return SiloDocuments.Delete(silo, DocKind(item.Kind), item.Name);
                                                      case "stored":
                                                      {
                                                          var r = (StoredRecord) item.Value!;
                                                          if (!Store<IStoredStore>(silo, item.Kind).DeleteStored(r.Key, r.Scope)) return false;
                                                          Stored.RaiseChanged(r.Key, r.Scope, true);
                                                          break;
                                                      }
                                                  }

                                                  return true;
                                              }));
    }

    /// <summary>Opens an item the way double-clicking it in the Explorer does.</summary>
    public void Open(string kind, string name)
    {
        SiloApi.OnUi(() =>
                     {
                         var item = Require(kind, name);
                         var silo = Silo;
                         switch (item.Kind)
                         {
                             case "enum":       EnumEditorView.Open(silo, (int) item.Id!); break;
                             case "syntax":     DefinitionActions.EditSyntax(silo, (int) item.Id!); break;
                             case "table":      TableEditors.OpenExisting(silo, (int) item.Id!); break;
                             case "diagram":    DiagramActions.Open(silo, (int) item.Id!); break;
                             case "notebook":   NotebookDocuments.OpenStored(silo, item.Name); break;
                             case "playground": PlaygroundDocuments.OpenStored(silo, item.Name); break;
                             case "script" or "snippet": SiloTextDocuments.Open(silo, DocKind(item.Kind), item.Name); break;
                             default: throw new NotSupportedException($"A {item.Kind} has no view of its own to open; see it in the Explorer.");
                         }

                         return 0;
                     });
    }

    public override string ToString() => $"Items of {Silo.Name}";

    // ---- by kind ----------------------------------------------------------------------------------------------------

    private static IEnumerable<SiloItem> ListOf(OpenSilo silo, string kind)
    {
        var data = silo.Data;
        switch (kind)
        {
            case "enum" when data is IEnumStore s:
                return s.GetEnums().Select(e => new SiloItem(kind, e.Name, e.Id, null, e));
            case "syntax" when data is ISyntaxStore s:
                return s.GetSyntaxes().Select(e => new SiloItem(kind, e.Name, e.Id, null, e));
            case "table" when data is ITableStore s:
                return s.ListTables().Select(t => new SiloItem(kind, t.Name, t.Id, t.Modified, t));
            case "diagram" when data is IDiagramStore s:
                return s.ListDiagrams().Select(d => new SiloItem(kind, d.Name, d.Id, d.Modified, d));
            case "connection" when data is IConnectionStore s:
                return s.GetConnections().Select(c => new SiloItem(kind, string.IsNullOrWhiteSpace(c.DisplayName) ? c.SourceUri?.ToString() ?? "connection " + c.Id : c.DisplayName, c.Id, null, c));
            case "binding" when data is IDataBindingStore s:
                return s.ListDataBindings().Select(b => new SiloItem(kind, b.Name, b.Id, null, b));
            case "notebook" or "playground" or "script" or "snippet":
                return SiloDocuments.List(silo, DocKind(kind)).Select(d => new SiloItem(kind, d.Name, null, d.Modified, d));
            case "stored" when data is IStoredStore s:
                // what scripts keep: the personal values, and the shared ones that are not documents of another kind
                return s.ListStored().Where(r => r.Scope == StoredScope.Personal)
                        .Concat(s.ListStored(null, StoredScope.Shared).Where(r => r.Scope == StoredScope.Shared && !IsDocument(r.Key)))
                        .Select(r => new SiloItem(kind, r.Key, null, r.Modified, r));
            default:
                return [];
        }
    }

    private static bool IsDocument(string key) =>
        SiloDocumentKind.All.Any(k => key.StartsWith(k.Prefix, StringComparison.OrdinalIgnoreCase)) || key.StartsWith(SiloTextDocument.KeyPrefix, StringComparison.OrdinalIgnoreCase);

    private static SiloDocumentKind DocKind(string kind) => kind switch
                                                            {
                                                                "notebook"   => SiloDocumentKind.Notebooks,
                                                                "playground" => SiloDocumentKind.Playgrounds,
                                                                "script"     => SiloDocumentKind.Scripts,
                                                                _            => SiloDocumentKind.Snippets
                                                            };

    /// <summary>A kind as written by a person ("Enums", "Diagram", "text") as one of <see cref="Kinds" />.</summary>
    public static string Normal(string kind)
    {
        string k = kind.Trim().ToLowerInvariant();
        if (Kinds.Contains(k)) return k;
        if (k.EndsWith("es") && Kinds.Contains(k[..^2])) return k[..^2];
        if (k.EndsWith('s') && Kinds.Contains(k[..^1])) return k[..^1];
        return k switch
               {
                   "syntaxes"                     => "syntax",
                   "text" or "textsnippet"        => "snippet",
                   "databinding" or "databindings" => "binding",
                   "value" or "setting"           => "stored",
                   _                              => throw new ArgumentException($"There is no kind of item called '{kind}'. The kinds: {string.Join(", ", Kinds)}.")
               };
    }

    private SiloItem Require(string kind, string name) =>
        Get(Normal(kind), name) ?? throw new InvalidOperationException($"There is no {Normal(kind)} called '{name}' in {Silo.Name}.");

    private OpenSilo Writable()
    {
        var silo = Silo;
        if (!silo.IsWritable) throw new InvalidOperationException($"{silo.Name} is read-only.");
        return silo;
    }

    private static T Store<T>(OpenSilo silo, string kind) where T : class =>
        silo.Data as T ?? throw new NotSupportedException($"{silo.Name} cannot keep a {kind}.");

    private static List<EnumValueRecord> ParseValues(string? content)
    {
        var list = new List<EnumValueRecord>();
        foreach (string raw in (content ?? string.Empty).Split(['\r', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = raw.IndexOf('=');
            list.Add(eq < 0 ? new EnumValueRecord(0, raw, null) : new EnumValueRecord(0, raw[..eq].Trim(), raw[(eq + 1)..].Trim() is { Length: > 0 } v ? v : null));
        }

        return list;
    }

    /// <summary>The enum with these values, a value given without one numbered after those before it (as the editor's Add value does).</summary>
    private static EnumRecord Numbered(EnumRecord definition, IReadOnlyList<EnumValueRecord> values)
    {
        // the given ones first, so a label without a value does not take a number a later label asks for
        var given = values.Where(v => v.Value is not null).ToList();
        var draft = definition with { Values = given };
        var all   = new List<EnumValueRecord>();
        foreach (var v in values)
        {
            if (v.Value is null)
            {
                var numbered = v with { Value = EnumRules.SuggestNextValue(draft) };
                draft = draft with { Values = [.. draft.Values, numbered] };
                all.Add(numbered);
            }
            else all.Add(v);
        }

        return definition with { Values = all };
    }

    private static void Connect(OpenSilo silo, string name, string address)
    {
        var uri = Uri.TryCreate(address, UriKind.Absolute, out var u) ? u : new Uri(System.IO.Path.GetFullPath(address));
        var connectors = ConnectorCatalog.Connectors();
        var connector  = ConnectionRestore.FindConnector(uri, connectors) ?? throw new NotSupportedException($"No connector takes '{uri}'.");
        var connection = connector.CreateConnection(new ConnectionRequest(uri) { Connector = connector });
        silo.AddConnection(new ConnectionResult(connection, name, uri));
    }

    private static SiloTextDocument? Doc(string? data)
    {
        if (data is null) return null;
        try
        {
            return StoredCodec.Deserialize<SiloTextDocument>(data);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? TextOf(string? data) => Doc(data)?.Text;

    private static readonly string StringType = StoredCodec.TypeNameOf(typeof(string));

    private static string StoredText(StoredRecord r)
    {
        if (r.TypeName == StringType)
            try
            {
                return StoredCodec.Deserialize<string>(r.Data) ?? string.Empty;
            }
            catch (Exception)
            {
                // not JSON after all: the text as kept
            }

        return r.Data;
    }

    private static void SetStored(OpenSilo silo, string key, string text)
    {
        var store = Store<IStoredStore>(silo, "stored value");
        // a value a script keeps is the Silo's, like its documents: shared, unless it is already a personal one
        var scope = store.GetStored(key) is not null ? StoredScope.Personal : StoredScope.Shared;
        store.SetStored(key, StringType, StoredCodec.Json, StoredCodec.Serialize(text), scope);
        Stored.RaiseChanged(key, scope, false);
    }
}
