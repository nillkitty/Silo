using System.Globalization;
using Silo.DbModel.Meta;
using Silo.Providers.Data;
using Silo.Providers.Definitions;

namespace Silo.Labs.Schemas;

public enum SchemaSeverity
{
    Error,
    Warning,
    Info
}

/// <summary>One thing found wrong (or worth knowing) about the draft; <see cref="Kind" /> and <see cref="Name" /> say which construct, when one.</summary>
public sealed record SchemaProblem(SchemaSeverity Severity, ConstructKind? Kind, string? Name, string Text)
{
    public string Where => Kind is null ? "draft" : $"{Kind.Value.Title().ToLowerInvariant()} {Name}";
}

/// <summary>
///     What the Silo already has that a draft refers to or must not repeat. It is what the checks and promotion compare with; a
///     Silo that cannot list something (it has no class store) leaves that list empty.
/// </summary>
public sealed class SchemaSnapshot
{
    public static SchemaSnapshot Empty { get; } = new();

    public IReadOnlyList<EnumRecord>   Enums   { get; init; } = [];
    public IReadOnlyList<SyntaxRecord> Syntaxes { get; init; } = [];

    /// <summary>Names of the classes in the metaverse, and which of them are auxiliary.</summary>
    public IReadOnlyList<string> Classes { get; init; } = [];

    public IReadOnlySet<string> AuxiliaryClasses { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Attributes { get; init; } = [];

    /// <summary>The type relations the Silo has: subject, target, relation.</summary>
    public IReadOnlyList<(string Subject, string Target, TypeRelation Relation)> Hierarchy { get; init; } = [];

    /// <summary>Names of the types the local world already has (the target of a world promotion).</summary>
    public IReadOnlyList<string> LocalWorldTypes { get; init; } = [];

    public IReadOnlyList<string> Units         { get; init; } = [];
    public IReadOnlyList<string> UnitRelations { get; init; } = [];

    public bool HasEnum(string name)   => Enums.Any(e => Is(e.Name, name));
    public bool HasSyntax(string name) => Syntaxes.Any(s => Is(s.Name, name) || (s.Alias is not null && Is(s.Alias, name)));
    public bool HasClass(string name)  => Classes.Any(c => Is(c, name));
    public bool HasAttribute(string name) => Attributes.Any(a => Is(a, name));

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Draft constructs as the Silo's own definition records (so the Silo's rules can judge them).</summary>
public static class SchemaRecords
{
    public static EnumRecord ToEnum(SchemaConstruct c)
    {
        var type  = Enum.TryParse(c.Get("type", nameof(EnumType.Integral)), true, out EnumType t) ? t : EnumType.Integral;
        var flags = ParseFlags<EnumFlags>(c.List("flags"));
        var rec   = new EnumRecord(0, c.Name, c.Has("description") ? c.Get("description") : null, type, flags, []);

        // a value left blank gets the next sensible one, as the Enums window offers
        var values = new List<EnumValueRecord>();
        foreach (var v in c.Values)
        {
            string? value = v.Value;
            if (string.IsNullOrWhiteSpace(value)) value = EnumRules.SuggestNextValue(rec with { Values = values });
            values.Add(new EnumValueRecord(0, v.Name ?? string.Empty, value, v.Description));
        }

        return rec with { Values = values };
    }

    public static SyntaxRecord ToSyntax(SchemaConstruct c)
    {
        var kind = Enum.TryParse(c.Get("kind", nameof(SyntaxKind.Pattern)), true, out SyntaxKind k) ? k : SyntaxKind.Pattern;
        return new SyntaxRecord(0, c.Name, c.Has("alias") ? c.Get("alias") : null, c.Has("description") ? c.Get("description") : null, kind,
                                c.Has("parser") ? c.Get("parser") : null, c.Has("pattern") ? c.Get("pattern") : null, c.Has("example") ? c.Get("example") : null);
    }

    /// <summary>An enum of the Silo as a draft construct (to edit a copy of it).</summary>
    public static SchemaConstruct FromEnum(EnumRecord e)
    {
        var c = new SchemaConstruct { Kind = ConstructKind.Enum, Name = e.Name };
        c.Set("type", e.Type.ToString());
        c.Set("flags", string.Join(", ", SchemaProps.EnumFlagNames.Where(n => Enum.TryParse(n, out EnumFlags f) && (e.Flags & f) != 0)));
        c.Set("description", e.Description);
        c.Values = e.Values.Select(v => new SchemaValue { Name = v.Name, Value = v.Value, Description = v.Description }).ToList();
        return c;
    }

    /// <summary>A syntax of the Silo as a draft construct (to edit a copy of it).</summary>
    public static SchemaConstruct FromSyntax(SyntaxRecord s)
    {
        var c = new SchemaConstruct { Kind = ConstructKind.Syntax, Name = s.Name };
        c.Set("kind", s.Kind.ToString());
        c.Set("pattern", s.Pattern);
        c.Set("parser", s.Parser);
        c.Set("alias", s.Alias);
        c.Set("example", s.Example);
        c.Set("description", s.Description);
        return c;
    }

    public static MvAttributeFlags AttributeFlags(SchemaConstruct c) => ParseFlags<MvAttributeFlags>(c.List("flags"));

    public static TEnum ParseFlags<TEnum>(IEnumerable<string> names) where TEnum : struct, Enum
    {
        long bits = 0;
        foreach (string n in names)
            if (Enum.TryParse(n, true, out TEnum f))
                bits |= Convert.ToInt64(f, CultureInfo.InvariantCulture);
        return (TEnum)Enum.ToObject(typeof(TEnum), bits);
    }
}

/// <summary>Checks a draft with the Silo's own rules wherever it has them (enums, syntaxes, units) and the draft's own where it has not.</summary>
public static class SchemaCheck
{
    private const int MaxUnitName = 64;

    public static IReadOnlyList<SchemaProblem> Validate(SchemaDraft draft, SchemaSnapshot? silo = null)
    {
        silo ??= SchemaSnapshot.Empty;
        var problems = new List<SchemaProblem>();

        void Add(SchemaSeverity s, SchemaConstruct? c, string text) => problems.Add(new SchemaProblem(s, c?.Kind, c?.Name, text));

        if (draft.IsEmpty) Add(SchemaSeverity.Info, null, "There is nothing in the draft yet.");

        // names, and names used twice
        foreach (var group in draft.Items.GroupBy(i => i.Kind))
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in group)
            {
                if (c.Kind != ConstructKind.Relation && NameProblem(c) is { } nameProblem) Add(SchemaSeverity.Error, c, nameProblem);
                if (!seen.Add(c.Name)) Add(SchemaSeverity.Error, c, $"There is more than one {c.Kind.Title().ToLowerInvariant()} called \"{c.Name}\".");
            }
        }

        foreach (var c in draft.Of(ConstructKind.Enum)) CheckEnum(draft, silo, c, Add);
        foreach (var c in draft.Of(ConstructKind.Syntax)) CheckSyntax(draft, silo, c, Add);
        foreach (var c in draft.Of(ConstructKind.Attribute)) CheckAttribute(draft, silo, c, Add);
        foreach (var c in draft.Of(ConstructKind.Class)) CheckClass(draft, silo, c, Add);
        foreach (var c in draft.Of(ConstructKind.Relation)) CheckRelation(draft, silo, c, Add);
        foreach (var c in draft.Of(ConstructKind.Unit)) CheckUnit(draft, silo, c, Add);
        foreach (var c in draft.Of(ConstructKind.UnitRelation)) CheckUnitRelation(draft, silo, c, Add);
        CheckProtocol(draft, Add);

        CheckCycles(draft, silo, Add);

        return problems.OrderBy(p => p.Severity).ThenBy(p => p.Kind).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? NameProblem(SchemaConstruct c)
    {
        if (c.Kind == ConstructKind.Unit || c.Kind == ConstructKind.UnitRelation)
        {
            // units are written the way people write them: B, s, $, %, °C
            if (string.IsNullOrWhiteSpace(c.Name)) return "The name is required.";
            if (c.Name.Length > MaxUnitName) return $"The name is longer than {MaxUnitName} characters.";
            if (c.Name.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch))) return "The name cannot contain spaces or control characters.";
            return null;
        }

        // a protocol's names are its own: namespaced with dots (messages.getHistory), snake_case, whatever the protocol does
        if (c.IsCombinator())
            return System.Text.RegularExpressions.Regex.IsMatch(c.Name, @"^[A-Za-z_][\w]*(\.[A-Za-z_][\w]*)*$") ? null : "A combinator's name is letters, digits and _, in parts with dots between them.";
        if (c.Kind == ConstructKind.Protocol) return string.IsNullOrWhiteSpace(c.Name) ? "The name is required." : null;

        return DefinitionNames.Check("The name", c.Name);
    }

    /// <summary>
    ///     A protocol's combinators: ids that are used twice, ids written by hand that are not what the rules hash, types that nothing
    ///     builds, conditional parameters whose flags field is not before them, and more than one set of rules.
    /// </summary>
    private static void CheckProtocol(SchemaDraft draft, Action<SchemaSeverity, SchemaConstruct?, string> add)
    {
        var protocols = draft.Of(ConstructKind.Protocol).ToList();
        foreach (var extra in protocols.Skip(1)) add(SchemaSeverity.Error, extra, $"A draft follows one set of protocol rules; {protocols[0].Name} is the one.");
        if (protocols.FirstOrDefault() is { } p)
        {
            foreach (string key in new[] { "polynomial", "seed", "xorOut" })
                if (p.Has(key) && ProtocolRules.Hex(p.Get(key)) is null)
                    add(SchemaSeverity.Error, p, $"The CRC's {key} \"{p.Get(key)}\" is not a hex number.");
            if (!p.Get("hashInput", "{name}").Contains('{')) add(SchemaSeverity.Warning, p, "The hash input names nothing of a combinator ({name}, {params} ...): every id would be the same.");
        }

        var combinators = draft.Items.Where(i => i.IsCombinator()).ToList();
        if (combinators.Count == 0) return;

        var rules   = ProtocolRules.Of(draft);
        var types   = ProtocolHash.Types(draft);
        var known   = new HashSet<string>(rules.Builtins, StringComparer.OrdinalIgnoreCase);
        known.UnionWith(types.Keys);
        known.UnionWith(draft.Of(ConstructKind.Constructor).Select(c => c.Name)); // a bare type is its constructor's name
        known.UnionWith(draft.Of(ConstructKind.Class).Select(c => c.Name));
        known.UnionWith(draft.Of(ConstructKind.Enum).Select(c => c.Name));

        var byId = new Dictionary<uint, SchemaConstruct>();
        foreach (var c in combinators)
        {
            string what = c.Kind.Title().ToLowerInvariant();
            if (!c.Has("result")) add(SchemaSeverity.Error, c, $"The {what} has no type: say what it {(c.Kind == ConstructKind.Function ? "returns" : "builds")}.");

            uint? computed = ProtocolHash.Computed(c, rules);
            uint? id       = ProtocolHash.IdOf(c, rules);
            if (id is null) add(SchemaSeverity.Error, c, $"The {what} has no id, and the protocol's ids are not hashed: write one.");
            else if (byId.TryGetValue(id.Value, out var other)) add(SchemaSeverity.Error, c, $"Its id {id:x8} is {other.Kind.Title().ToLowerInvariant()} {other.Name}'s too.");
            else byId[id.Value] = c;

            if (ProtocolRules.Hex(c.Get("id")) is { } written && computed is { } hashed && written != hashed)
                add(SchemaSeverity.Warning, c, $"Its id {written:x8} is not the {hashed:x8} the rules hash from \"{ProtocolHash.HashInput(c, rules)}\" (an id kept from an older layer is fine).");

            var generics = c.List("generics").Select(g => g.Split(':')[0].Trim()).ToHashSet(StringComparer.Ordinal);
            var fields   = new HashSet<string>(StringComparer.Ordinal);
            var names    = new HashSet<string>(StringComparer.Ordinal);
            foreach (var param in c.Values)
            {
                if (param.Name != "_" && !names.Add(param.Name)) add(SchemaSeverity.Error, c, $"It has two parameters called {param.Name}.");
                if (string.IsNullOrWhiteSpace(param.Value)) add(SchemaSeverity.Error, c, $"The parameter {param.Name} has no type.");

                if (ProtocolHash.ConditionOf(param.Value) is { } cond && !fields.Contains(cond.Field))
                    add(SchemaSeverity.Error, c, $"{param.Name} depends on {cond.Field}.{cond.Bit}, but {cond.Field}:# does not come before it.");
                if (param.Value == "#") fields.Add(param.Name);

                foreach (string t in ProtocolHash.TypeNames(param.Value).Where(t => !known.Contains(t) && !generics.Contains(t)))
                    add(SchemaSeverity.Warning, c, $"Nothing builds the type {t} of {param.Name}: add a constructor with that type, or name it a built-in type of the protocol.");
            }

            if (c.Kind == ConstructKind.Function)
                foreach (string t in ProtocolHash.TypeNames(c.Get("result")).Where(t => !known.Contains(t) && !generics.Contains(t)))
                    add(SchemaSeverity.Warning, c, $"Nothing builds the type {t} it returns.");
        }
    }

    private static void CheckEnum(SchemaDraft draft, SchemaSnapshot silo, SchemaConstruct c, Action<SchemaSeverity, SchemaConstruct?, string> add)
    {
        if (c.Has("type") && !Enum.TryParse<EnumType>(c.Get("type"), true, out _)) add(SchemaSeverity.Error, c, $"\"{c.Get("type")}\" is not a kind of enum value.");

        var others = draft.Of(ConstructKind.Enum).Where(o => !ReferenceEquals(o, c)).Select(o => o.Name);
        string? own = DefinitionNames.Check("The name", c.Name); // judged with the others, once
        foreach (string p in EnumRules.Validate(SchemaRecords.ToEnum(c), others))
            if (p != own && !p.StartsWith("There is already an enum", StringComparison.Ordinal))
                add(SchemaSeverity.Error, c, p);

        if (c.Values.Count == 0) add(SchemaSeverity.Info, c, "The enum has no values yet.");
        if (silo.HasEnum(c.Name)) add(SchemaSeverity.Warning, c, $"The Silo already has an enum named \"{c.Name}\"; promoting will not replace it unless you ask to.");
    }

    private static void CheckSyntax(SchemaDraft draft, SchemaSnapshot silo, SchemaConstruct c, Action<SchemaSeverity, SchemaConstruct?, string> add)
    {
        var others = draft.Of(ConstructKind.Syntax).Where(o => !ReferenceEquals(o, c)).Select(SchemaRecords.ToSyntax).ToList();
        string? own = DefinitionNames.Check("The name", c.Name);
        foreach (string p in SyntaxRules.Validate(SchemaRecords.ToSyntax(c), others))
            if (p != own && !p.StartsWith($"The name \"{c.Name.Trim()}\" is already used", StringComparison.Ordinal))
                add(SchemaSeverity.Error, c, p);

        if (c.Has("kind") && !Enum.TryParse<SyntaxKind>(c.Get("kind"), true, out _)) add(SchemaSeverity.Error, c, $"\"{c.Get("kind")}\" is not a kind of syntax.");
        if (silo.HasSyntax(c.Name)) add(SchemaSeverity.Warning, c, $"The Silo already has a syntax named \"{c.Name}\"; promoting will not replace it unless you ask to.");
    }

    private static void CheckAttribute(SchemaDraft draft, SchemaSnapshot silo, SchemaConstruct c, Action<SchemaSeverity, SchemaConstruct?, string> add)
    {
        string type = c.Get("type", "String");
        string? enumName = SchemaTypes.EnumOf(type);
        EnumRecord? enumRec = null;
        if (enumName is not null)
        {
            var own = draft.Find(ConstructKind.Enum, enumName);
            enumRec = own is not null ? SchemaRecords.ToEnum(own) : silo.Enums.FirstOrDefault(e => string.Equals(e.Name, enumName, StringComparison.OrdinalIgnoreCase));
            if (enumRec is null) add(SchemaSeverity.Error, c, $"The type refers to the enum \"{enumName}\", which is neither in the draft nor in the Silo.");
        }
        else if (!SchemaTypes.TryNormalize(type, out type))
        {
            add(SchemaSeverity.Error, c, $"\"{c.Get("type")}\" is not a type an attribute can have.");
            type = string.Empty;
        }

        if (c.Has("syntax"))
        {
            string syn = c.Get("syntax");
            if (draft.Find(ConstructKind.Syntax, syn) is null && !silo.HasSyntax(syn)) add(SchemaSeverity.Error, c, $"The syntax \"{syn}\" is neither in the draft nor in the Silo.");
            if (type.Length > 0 && enumName is null && type != "String") add(SchemaSeverity.Warning, c, "A syntax is rules for text, but the type is " + type + ".");
            if (enumName is not null) add(SchemaSeverity.Warning, c, "An enum-typed attribute does not need a syntax.");
        }

        if (c.Has("default") && type.Length > 0 || (c.Has("default") && enumRec is not null))
        {
            string def = c.Get("default");
            if (enumRec is not null)
            {
                if (EnumRules.ValueFor(enumRec, def) is null && !(EnumRules.TryNormalizeValue(enumRec.Type, def, out string canonical, out _) && EnumRules.LabelFor(enumRec, canonical) is not null))
                    add(SchemaSeverity.Warning, c, $"The default \"{def}\" is not a label or value of the enum \"{enumRec.Name}\".");
            }
            else if (!SchemaTypes.TryValue(type, def, out string? why))
            {
                add(SchemaSeverity.Error, c, $"The default \"{def}\" {why}.");
            }
        }

        var flags = c.List("flags");
        foreach (string f in flags)
            if (!SchemaProps.AttributeFlags.Contains(f, StringComparer.OrdinalIgnoreCase))
                add(SchemaSeverity.Error, c, $"\"{f}\" is not an attribute flag; the flags are {string.Join(", ", SchemaProps.AttributeFlags)}.");

        var set = SchemaRecords.AttributeFlags(c);
        if ((set & MvAttributeFlags.Key) != 0 && (set & (MvAttributeFlags.Multivalue | MvAttributeFlags.Nullable)) != 0)
            add(SchemaSeverity.Error, c, "A key attribute cannot be multivalued or nullable.");
        if ((set & (MvAttributeFlags.RelativeKey | MvAttributeFlags.AbsoluteKey)) != 0 && (set & (MvAttributeFlags.Multivalue | MvAttributeFlags.Nullable)) != 0)
            add(SchemaSeverity.Error, c, "A relative or absolute key cannot be multivalued or nullable.");
        if ((set & MvAttributeFlags.RelativeKey) != 0 && (set & MvAttributeFlags.AbsoluteKey) != 0)
            add(SchemaSeverity.Error, c, "An attribute cannot be both the relative key (a name within its container) and the absolute key (the full path).");
        if ((set & MvAttributeFlags.AbsoluteKey) != 0 && c.Get("type", "String") is not ("String" or "Uri"))
            add(SchemaSeverity.Warning, c, "An absolute key is a full path or name, usually a String or a Uri.");
        if (c.Has("combinator") && (set & MvAttributeFlags.Multivalue) == 0) add(SchemaSeverity.Warning, c, "A combinator only matters for a multivalued attribute.");
        if (!draft.Of(ConstructKind.Class).Any(k => k.Members.Contains(c.Name, StringComparer.OrdinalIgnoreCase)))
            add(SchemaSeverity.Info, c, "No class of the draft has this attribute.");
        if (silo.HasAttribute(c.Name)) add(SchemaSeverity.Warning, c, $"The Silo already has an attribute named \"{c.Name}\".");
    }

    private static void CheckClass(SchemaDraft draft, SchemaSnapshot silo, SchemaConstruct c, Action<SchemaSeverity, SchemaConstruct?, string> add)
    {
        var members = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keys    = new List<string>();
        var rels    = new List<string>();
        var abss    = new List<string>();
        foreach (string m in c.Members)
        {
            if (!members.Add(m))
            {
                add(SchemaSeverity.Warning, c, $"The attribute \"{m}\" is listed twice.");
                continue;
            }

            var attr = draft.Find(ConstructKind.Attribute, m);
            if (attr is null)
            {
                if (!silo.HasAttribute(m)) add(SchemaSeverity.Error, c, $"The attribute \"{m}\" is neither in the draft nor in the Silo.");
            }
            else
            {
                var flags = SchemaRecords.AttributeFlags(attr);
                if ((flags & MvAttributeFlags.Key) != 0) keys.Add(m);
                if ((flags & MvAttributeFlags.RelativeKey) != 0) rels.Add(m);
                if ((flags & MvAttributeFlags.AbsoluteKey) != 0) abss.Add(m);
            }
        }

        if (keys.Count > 1) add(SchemaSeverity.Error, c, $"A class has one primary key, but {string.Join(", ", keys)} are all keys.");
        if (rels.Count > 1) add(SchemaSeverity.Error, c, $"A class has one relative key, but {string.Join(", ", rels)} are all relative keys.");
        if (abss.Count > 1) add(SchemaSeverity.Error, c, $"A class has one absolute key, but {string.Join(", ", abss)} are all absolute keys.");
        if (rels.Count == 1 && abss.Count == 0) add(SchemaSeverity.Info, c, $"The class has a relative key ({rels[0]}) but no absolute key.");
        if (abss.Count == 1 && rels.Count == 0) add(SchemaSeverity.Info, c, $"The class has an absolute key ({abss[0]}) but no relative key.");
        if (c.Members.Count == 0 && !Bases(draft, c.Name).Any()) add(SchemaSeverity.Info, c, "The class has no attributes.");
        else if (keys.Count == 0 && !c.Flag("auxiliary") && !Bases(draft, c.Name).Any() && c.Members.Count > 0) add(SchemaSeverity.Info, c, "The class has no key attribute.");

        // an attribute the class gets again from a base class
        foreach (string baseName in Ancestors(draft, c.Name))
            if (draft.Find(ConstructKind.Class, baseName) is { } b)
                foreach (string dup in b.Members.Intersect(c.Members, StringComparer.OrdinalIgnoreCase))
                    add(SchemaSeverity.Warning, c, $"The attribute \"{dup}\" is already inherited from \"{b.Name}\".");

        if (silo.HasClass(c.Name)) add(SchemaSeverity.Warning, c, $"The Silo already has a class named \"{c.Name}\".");
    }

    private static void CheckRelation(SchemaDraft draft, SchemaSnapshot silo, SchemaConstruct c, Action<SchemaSeverity, SchemaConstruct?, string> add)
    {
        string subject = c.Get("subject"), target = c.Get("target");
        string relation = c.Get("relation", nameof(TypeRelation.Inheritance));
        if (!Enum.TryParse<TypeRelation>(relation, true, out var rel))
        {
            add(SchemaSeverity.Error, c, $"\"{relation}\" is not a kind of type relation.");
            return;
        }

        bool Known(string name) => draft.Find(ConstructKind.Class, name) is not null || silo.HasClass(name);
        if (subject.Length == 0) add(SchemaSeverity.Error, c, "The relation has no subject class.");
        else if (!Known(subject)) add(SchemaSeverity.Error, c, $"The subject \"{subject}\" is neither a class of the draft nor of the Silo.");
        if (target.Length == 0) add(SchemaSeverity.Error, c, "The relation has no target class.");
        else if (!Known(target)) add(SchemaSeverity.Error, c, $"The target \"{target}\" is neither a class of the draft nor of the Silo.");
        if (subject.Length > 0 && string.Equals(subject, target, StringComparison.OrdinalIgnoreCase)) add(SchemaSeverity.Error, c, "A class cannot inherit or include itself.");

        bool targetAux = draft.Find(ConstructKind.Class, target) is { } t ? t.Flag("auxiliary") : silo.AuxiliaryClasses.Contains(target);
        bool targetKnown = draft.Find(ConstructKind.Class, target) is not null || silo.HasClass(target);
        if (targetKnown && rel == TypeRelation.Auxiliary && !targetAux) add(SchemaSeverity.Error, c, $"\"{target}\" is not an auxiliary class, so it cannot be included; mark it auxiliary, or make this an inheritance.");
        if (targetKnown && rel == TypeRelation.Inheritance && targetAux) add(SchemaSeverity.Error, c, $"\"{target}\" is an auxiliary class: it is included, not inherited.");

        int same = draft.Of(ConstructKind.Relation).Count(o => string.Equals(o.Get("subject"), subject, StringComparison.OrdinalIgnoreCase) &&
                                                               string.Equals(o.Get("target"),  target,  StringComparison.OrdinalIgnoreCase) &&
                                                               string.Equals(o.Get("relation", "Inheritance"), relation, StringComparison.OrdinalIgnoreCase));
        if (same > 1) add(SchemaSeverity.Error, c, "The same relation is in the draft more than once.");

        if (rel == TypeRelation.Inheritance && subject.Length > 0)
        {
            int bases = draft.Of(ConstructKind.Relation).Count(o => string.Equals(o.Get("subject"), subject, StringComparison.OrdinalIgnoreCase) &&
                                                                    string.Equals(o.Get("relation", "Inheritance"), nameof(TypeRelation.Inheritance), StringComparison.OrdinalIgnoreCase));
            if (bases > 1 && Ordinal(draft, c) == FirstOf(draft, subject)) add(SchemaSeverity.Warning, c, $"\"{subject}\" inherits more than one class; a world type has only one base class.");
        }
    }

    private static int Ordinal(SchemaDraft d, SchemaConstruct c) => d.Items.IndexOf(c);

    private static int FirstOf(SchemaDraft d, string subject)
    {
        return d.Items.FindIndex(o => o.Kind == ConstructKind.Relation && string.Equals(o.Get("subject"), subject, StringComparison.OrdinalIgnoreCase) &&
                                      string.Equals(o.Get("relation", "Inheritance"), nameof(TypeRelation.Inheritance), StringComparison.OrdinalIgnoreCase));
    }

    private static void CheckUnit(SchemaDraft draft, SchemaSnapshot silo, SchemaConstruct c, Action<SchemaSeverity, SchemaConstruct?, string> add)
    {
        if (!Enum.TryParse(c.Get("type", nameof(UnitType.Unit)), true, out UnitType type))
        {
            add(SchemaSeverity.Error, c, $"\"{c.Get("type")}\" is not a kind of unit.");
            return;
        }

        bool hasTarget = c.Has("target"), hasRelation = c.Has("relation");
        switch (type)
        {
            case UnitType.Alias:
                if (!hasTarget) add(SchemaSeverity.Error, c, "An alias needs a target unit.");
                if (hasRelation) add(SchemaSeverity.Error, c, "An alias has no relation.");
                break;
            case UnitType.Unit:
                if (hasRelation) add(SchemaSeverity.Error, c, "A base unit has no relation.");
                break;
            case UnitType.Conversion:
                if (!hasTarget && !hasRelation) add(SchemaSeverity.Error, c, "A conversion needs a target unit or a relation.");
                if (!c.Has("formula")) add(SchemaSeverity.Error, c, "A conversion needs a formula.");
                break;
            case UnitType.Prefix:
            case UnitType.Suffix:
                if (!hasTarget && !hasRelation) add(SchemaSeverity.Error, c, $"A {type.ToString().ToLowerInvariant()} needs a target unit or a relation.");
                break;
        }

        if (hasTarget && draft.Find(ConstructKind.Unit, c.Get("target")) is null && !silo.Units.Contains(c.Get("target"), StringComparer.OrdinalIgnoreCase))
            add(SchemaSeverity.Error, c, $"The target \"{c.Get("target")}\" is neither a unit of the draft nor of the Silo.");
        if (hasRelation && draft.Find(ConstructKind.UnitRelation, c.Get("relation")) is null && !silo.UnitRelations.Contains(c.Get("relation"), StringComparer.OrdinalIgnoreCase))
            add(SchemaSeverity.Error, c, $"The relation \"{c.Get("relation")}\" is neither a unit relation of the draft nor of the Silo.");
        if (hasTarget && string.Equals(c.Get("target"), c.Name, StringComparison.OrdinalIgnoreCase)) add(SchemaSeverity.Error, c, "A unit cannot be its own target.");
        if (c.Has("scale") && c.Number("scale") is null) add(SchemaSeverity.Error, c, $"The scale \"{c.Get("scale")}\" is not a number.");
        else if (c.Number("scale") is 0) add(SchemaSeverity.Warning, c, "A scale of 0 turns every value into 0.");
        if (!c.Has("namePlural")) add(SchemaSeverity.Info, c, "There is no plural name.");
    }

    private static void CheckUnitRelation(SchemaDraft draft, SchemaSnapshot silo, SchemaConstruct c, Action<SchemaSeverity, SchemaConstruct?, string> add)
    {
        if (c.Has("unit") && draft.Find(ConstructKind.Unit, c.Get("unit")) is null && !silo.Units.Contains(c.Get("unit"), StringComparer.OrdinalIgnoreCase))
            add(SchemaSeverity.Error, c, $"The unit \"{c.Get("unit")}\" is neither a unit of the draft nor of the Silo.");
        if (c.Has("next") && draft.Find(ConstructKind.UnitRelation, c.Get("next")) is null && !silo.UnitRelations.Contains(c.Get("next"), StringComparer.OrdinalIgnoreCase))
            add(SchemaSeverity.Error, c, $"The next relation \"{c.Get("next")}\" is neither in the draft nor in the Silo.");
        if (c.Has("scale") && c.Number("scale") is null) add(SchemaSeverity.Error, c, $"The scale \"{c.Get("scale")}\" is not a number.");
        if (!c.Has("unit") && !c.Has("next")) add(SchemaSeverity.Info, c, "The relation has neither a unit nor a next relation.");
    }

    private static void CheckCycles(SchemaDraft draft, SchemaSnapshot silo, Action<SchemaSeverity, SchemaConstruct?, string> add)
    {
        // inheritance: a class that is its own ancestor
        foreach (var c in draft.Of(ConstructKind.Class))
            if (Ancestors(draft, c.Name).Contains(c.Name, StringComparer.OrdinalIgnoreCase))
                add(SchemaSeverity.Error, c, $"\"{c.Name}\" is its own ancestor: the inheritance goes round in a circle.");

        foreach (var u in draft.Of(ConstructKind.Unit))
            if (Chain(u.Name, n => draft.Find(ConstructKind.Unit, n) is { } x && x.Has("target") ? x.Get("target") : null))
                add(SchemaSeverity.Error, u, $"The target of \"{u.Name}\" leads back to itself.");

        foreach (var r in draft.Of(ConstructKind.UnitRelation))
            if (Chain(r.Name, n => draft.Find(ConstructKind.UnitRelation, n) is { } x && x.Has("next") ? x.Get("next") : null))
                add(SchemaSeverity.Error, r, $"The chain of \"{r.Name}\" leads back to itself.");
    }

    private static bool Chain(string start, Func<string, string?> next)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { start };
        for (string? at = next(start); at is not null; at = next(at))
            if (!seen.Add(at))
                return seen.Contains(start) && string.Equals(at, start, StringComparison.OrdinalIgnoreCase);
        return false;
    }

    /// <summary>The classes the class inherits directly in the draft.</summary>
    public static IEnumerable<string> Bases(SchemaDraft draft, string className)
    {
        return draft.Of(ConstructKind.Relation)
                    .Where(r => string.Equals(r.Get("subject"), className, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(r.Get("relation", "Inheritance"), nameof(TypeRelation.Inheritance), StringComparison.OrdinalIgnoreCase))
                    .Select(r => r.Get("target"))
                    .Where(t => t.Length > 0);
    }

    /// <summary>Every class the class inherits, near to far (a class that is its own ancestor is listed once more at the end of the loop).</summary>
    public static IReadOnlyList<string> Ancestors(SchemaDraft draft, string className)
    {
        var result  = new List<string>();
        var pending = new Queue<string>(Bases(draft, className));
        var seen    = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.Count > 0)
        {
            string at = pending.Dequeue();
            result.Add(at);
            if (!seen.Add(at)) continue;
            foreach (string b in Bases(draft, at)) pending.Enqueue(b);
        }

        return result;
    }

    /// <summary>The auxiliary classes the class includes directly.</summary>
    public static IEnumerable<string> Includes(SchemaDraft draft, string className)
    {
        return draft.Of(ConstructKind.Relation)
                    .Where(r => string.Equals(r.Get("subject"), className, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(r.Get("relation"), nameof(TypeRelation.Auxiliary), StringComparison.OrdinalIgnoreCase))
                    .Select(r => r.Get("target"))
                    .Where(t => t.Length > 0);
    }

    /// <summary>The attributes a class has altogether: its own, then those of the classes it inherits and includes.</summary>
    public static IReadOnlyList<string> AllMembers(SchemaDraft draft, string className)
    {
        var result = new List<string>();
        void Take(IEnumerable<string> names)
        {
            foreach (string n in names)
                if (!result.Contains(n, StringComparer.OrdinalIgnoreCase))
                    result.Add(n);
        }

        if (draft.Find(ConstructKind.Class, className) is { } self) Take(self.Members);
        foreach (string a in Ancestors(draft, className).Distinct(StringComparer.OrdinalIgnoreCase).Take(64))
            if (draft.Find(ConstructKind.Class, a) is { } b)
                Take(b.Members);
        foreach (string i in Includes(draft, className))
            if (draft.Find(ConstructKind.Class, i) is { } x)
                Take(x.Members);
        return result;
    }
}
