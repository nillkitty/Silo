using System.IO;
using Microsoft.Win32;

namespace Silo.Labs.Schemas;

// The Schema Lab's protocols (SchemaProtocol.cs): a draft whose constructors and functions are a protocol, written as TL or in the
// Telefrag.Storage dialect, its ids hashed by the rules of its Protocol construct.
public sealed partial class SchemaLabSession
{
    /// <summary>The draft's protocol as TL (in its own dialect).</summary>
    public string Tl => TlText.Write(_draft);

    /// <summary>The draft's protocol as C#.</summary>
    public string ProtocolCSharp => TlText.CSharp(_draft);

    /// <summary>Whether the draft is (or has) a protocol.</summary>
    public bool IsProtocol => _draft.Items.Any(i => i.Kind is ConstructKind.Protocol or ConstructKind.Constructor or ConstructKind.Function);

    /// <summary>
    ///     Reads TL (or a Telefrag.Storage schema export) into the draft. A draft that has no protocol rules yet gets them, in the dialect
    ///     the text is in (semicolons or section headers: TL; neither: Telefrag.Storage). Returns what happened, in a sentence.
    /// </summary>
    public string ImportTl(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "There is no TL to read.";

        if (!_draft.Of(ConstructKind.Protocol).Any())
        {
            bool tl = text.Contains(';') || text.Contains("---types---") || text.Contains("---functions---");
            var rules = _draft.Add(ConstructKind.Protocol, "Protocol");
            ProtocolRules.Apply(rules, tl ? ProtocolRules.TlStyle : ProtocolRules.StorageStyle);
            if (System.Text.RegularExpressions.Regex.Match(text, @"(?i)layer\s*[:=]?\s*(\d+)") is { Success: true } layer) rules.Set("layer", layer.Groups[1].Value);
        }

        int before   = _draft.Count;
        var problems = TlText.Read(text, _draft, ProtocolRules.Of(_draft));
        int added    = _draft.Count - before;

        _selected = _draft.Items.LastOrDefault(i => i.IsCombinator())?.Ref ?? _selected;
        Touched(true);
        RaiseSelection();

        string said = $"Read {added} combinator(s)" + (problems.Count == 0 ? "." : $"; {problems.Count} line(s) could not be read: {string.Join("; ", problems.Take(3))}{(problems.Count > 3 ? " ..." : string.Empty)}");
        Status = said;
        return said;
    }

    private void ImportTlFile()
    {
        var dialog = new OpenFileDialog { Title = "Read a protocol schema", Filter = "TL schemas (*.tl;*.tlschema;*.txt)|*.tl;*.tlschema;*.txt|All files (*.*)|*.*", CheckFileExists = true };
        if (dialog.ShowDialog() != true) return;

        try
        {
            ImportTl(File.ReadAllText(dialog.FileName));
        }
        catch (IOException ex)
        {
            Status = "The file could not be read: " + ex.Message;
        }
    }

    private void PasteTl()
    {
        try
        {
            ImportTl(Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty);
        }
        catch (Exception ex)
        {
            Status = "The clipboard could not be read: " + ex.Message;
        }
    }

    private void SaveTl()
    {
        var dialog = new SaveFileDialog { Title = "Save the protocol", Filter = "TL schema (*.tl)|*.tl|All files (*.*)|*.*", FileName = _draft.Name + ".tl", AddExtension = true };
        if (dialog.ShowDialog() != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, Tl);
            Status = "Saved " + Path.GetFileName(dialog.FileName);
        }
        catch (IOException ex)
        {
            Status = "The file could not be written: " + ex.Message;
        }
    }

    /// <summary>Writes a dialect's preset into the draft's protocol rules (making them when the draft has none).</summary>
    public void ApplyPreset(string style)
    {
        var rules = _draft.Of(ConstructKind.Protocol).FirstOrDefault() ?? _draft.Add(ConstructKind.Protocol, "Protocol");
        ProtocolRules.Apply(rules, style);
        _selected = rules.Ref;
        Touched(true);
        RaiseSelection();
        Status = $"The protocol follows {style} now.";
    }

    /// <summary>The id the draft's rules give a declaration (written as TL); what is hashed, and the id.</summary>
    public string HashOf(string declaration)
    {
        var scratch = new SchemaDraft();
        if (_draft.Of(ConstructKind.Protocol).FirstOrDefault() is { } rules) scratch.Items.Add(rules.Clone());
        var problems = TlText.Read(declaration.TrimEnd().TrimEnd(';') + (ProtocolRules.Of(scratch).Terminator.Length > 0 ? ";" : string.Empty), scratch, ProtocolRules.Of(scratch));
        var c = scratch.Items.FirstOrDefault(i => i.IsCombinator());
        if (c is null) return problems.FirstOrDefault() ?? "That is not a declaration (name params = Type).";

        c.Props.Remove("id"); // what the rules hash, whatever id was written
        var r = ProtocolRules.Of(scratch);
        return $"\"{ProtocolHash.HashInput(c, r)}\" hashes to {ProtocolHash.Computed(c, r)?.ToString("x8") ?? "nothing (the protocol's ids are not hashed)"}";
    }

    // ---- commands -----------------------------------------------------------------------------------------

    private IEnumerable<ProvidedCommand> ProtocolContextActions
    {
        get
        {
            yield return ProvidedCommand.From("import-tl", "_Import TL File...", ImportTlFile, "TbOpen", null, "Read a TL or Telefrag.Storage schema file into the draft");
            yield return ProvidedCommand.From("paste-tl", "Paste T_L", PasteTl, "TbPaste", null, "Read the TL on the clipboard into the draft");
            yield return ProvidedCommand.Submenu("preset", "Protocol _Rules",
                                                 [
                                                     ProvidedCommand.From("preset-tl", "_TL (MTProto)", () => ApplyPreset(ProtocolRules.TlStyle), null, null, "Ids are the CRC32 of name generics params = Type, brackets as spaces, ?true flags left out"),
                                                     ProvidedCommand.From("preset-storage", "Telefrag._Storage", () => ApplyPreset(ProtocolRules.StorageStyle), null, null, "Ids are the CRC32 of the storage type name (lower case) and the field types")
                                                 ], null, ConstructKind.Protocol.IconKey(), "Set the protocol's rules to a dialect's");
        }
    }

    private IEnumerable<ProvidedCommand> ProtocolValueActions
    {
        get
        {
            yield return ProvidedCommand.From("copy-tl", "Copy _TL", () => Copy(Tl, "TL"), "TbCopy", () => IsProtocol, "Put the protocol on the clipboard as TL");
            yield return ProvidedCommand.From("copy-tl-cs", "Copy Protocol C_#", () => Copy(ProtocolCSharp, "protocol C#"), "TbCopy", () => IsProtocol, "Put the protocol's types, constructors and functions on the clipboard as C#");
            yield return ProvidedCommand.From("save-tl", "Save as T_L File...", SaveTl, "TbExport", () => IsProtocol, "Write the protocol to a .tl file");
        }
    }

    private IReadOnlyList<LabTerminalCommand> ProtocolTerminal =>
    [
        new("tl", "tl                      the protocol as TL", _ => Done(IsProtocol ? Tl : "The draft has no protocol: add a constructor, or importtl.")),
        new("importtl", "importtl <tl>           read TL into the draft (several declarations: paste them)", call => Done(ImportTl(call.Rest))),
        new("hash", "hash <declaration>      what the protocol's rules hash a declaration to", call => Done(HashOf(call.Rest))),
        new("preset", "preset tl|storage       the protocol follows a dialect's rules", call => Done(PresetCommand(call.Rest))),
        new("tlcs", "tlcs                    the protocol as C#", _ => Done(ProtocolCSharp))
    ];

    private string PresetCommand(string? rest)
    {
        string style = (rest ?? string.Empty).Trim().ToLowerInvariant() switch
                       {
                           "storage" or "telefrag" or "telefrag.storage" => ProtocolRules.StorageStyle,
                           "tl" or "mtproto" or ""                       => ProtocolRules.TlStyle,
                           var other                                     => throw new InvalidOperationException($"\"{other}\" is not a dialect: tl or storage.")
                       };
        ApplyPreset(style);
        return Status;
    }
}
