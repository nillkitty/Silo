using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Silo.Labs.Schemas;

/// <summary>
///     How a protocol's combinators are written, named and given their ids: everything that differs between TL (MTProto) and the
///     Telefrag.Storage dialect, and anything else a protocol might do its own way, as settings of the draft's <see cref="ConstructKind.Protocol" />
///     construct. A draft without one follows <see cref="Tl" />.
/// </summary>
/// <remarks>
///     <para>
///         An id is the CRC32 of the <see cref="HashInput" /> template filled in for the combinator, after <see cref="StripBrackets" />,
///         <see cref="StripTrueFlags" /> and <see cref="StripGenerics" />. Generics are hashed without their braces (<c>vector t:Type # [ t ] = Vector t</c>). The template's places are <c>{name}</c>, <c>{owner}</c> (the storage
///         type name; the result type when not given), <c>{result}</c>, <c>{params}</c> (<c>name:type</c> each), <c>{types}</c> (the types alone),
///         <c>{generics}</c>, <c>{layer}</c> and <c>{salt}</c>; <c>:lower</c> after a name lower-cases it (<c>{owner:lower}</c>).
///     </para>
///     <para>
///         The CRC is the reflected one, parameterized like any CRC: <see cref="Polynomial" /> (reversed form), <see cref="Seed" /> and
///         <see cref="XorOut" />. The usual values (EDB88320, FFFFFFFF, FFFFFFFF) are what both TL and Telefrag.Storage use:
///         <c>Crc32("msgs_ack msg_ids:Vector long = MsgsAck") = 62d6b459</c>.
///     </para>
/// </remarks>
public sealed record ProtocolRules
{
    public const string TlStyle = "TL", StorageStyle = "Telefrag.Storage", CustomStyle = "Custom";

    public string Style          { get; init; } = TlStyle;
    public int?   Layer          { get; init; }
    public bool   Hashed         { get; init; } = true;
    public uint   Polynomial     { get; init; } = 0xEDB88320;
    public uint   Seed           { get; init; } = 0xFFFFFFFF;
    public uint   XorOut         { get; init; } = 0xFFFFFFFF;
    public string HashInput      { get; init; } = "{name} {generics} {params} = {result}";
    public bool   StripBrackets  { get; init; } = true;
    public bool   StripTrueFlags { get; init; } = true;
    public bool   StripGenerics  { get; init; }
    public bool   LowerHashInput { get; init; }
    public string IdPrefix       { get; init; } = "#";
    public string Terminator     { get; init; } = ";";
    public string TypesHeader    { get; init; } = "---types---";
    public string FunctionsHeader { get; init; } = "---functions---";
    public string VectorType     { get; init; } = "Vector";

    /// <summary>The types that need no constructor of the draft (the protocol's primitives).</summary>
    public IReadOnlyList<string> Builtins { get; init; } = TlBuiltins;

    private static readonly string[] TlBuiltins = ["int", "long", "double", "string", "bytes", "int128", "int256", "true", "Bool", "#", "Type", "Object", "Vector", "vector", "X"];

    private static readonly string[] StorageBuiltins =
        ["Int16", "Int32", "Int64", "UInt16", "UInt32", "UInt64", "Byte", "SByte", "Boolean", "Single", "Double", "Decimal", "String", "Char", "Byte[]", "DateTime",
         "DateTimeOffset", "TimeSpan", "Guid", "List", "Dictionary", "Object"];

    /// <summary>TL as MTProto writes it.</summary>
    public static ProtocolRules Tl { get; } = new();

    /// <summary>
    ///     Telefrag.Storage: a combinator per storage constructor, its id the CRC32 of the owning type's storage name (lower case) and its
    ///     field types (<c>contoso.customer Int64 String</c>); no functions, no terminator.
    /// </summary>
    public static ProtocolRules Storage { get; } = new()
                                                   {
                                                       Style          = StorageStyle,
                                                       HashInput      = "{owner:lower} {types}",
                                                       StripBrackets  = false,
                                                       StripTrueFlags = false,
                                                       StripGenerics  = false,
                                                       Terminator     = string.Empty,
                                                       TypesHeader    = string.Empty,
                                                       FunctionsHeader = string.Empty,
                                                       VectorType     = "List",
                                                       Builtins       = StorageBuiltins
                                                   };

    /// <summary>The preset of a style; <see cref="Tl" /> for one not known.</summary>
    public static ProtocolRules Preset(string? style) => string.Equals(style, StorageStyle, StringComparison.OrdinalIgnoreCase) ? Storage : Tl;

    /// <summary>The rules a draft follows: its protocol construct's settings over its style's preset (TL when it has none).</summary>
    public static ProtocolRules Of(SchemaDraft draft)
    {
        var p = draft.Of(ConstructKind.Protocol).FirstOrDefault();
        if (p is null) return Tl;

        var b = Preset(p.Get("style"));
        return b with
               {
                   Style          = p.Get("style", b.Style),
                   Layer          = p.Number("layer") is { } layer ? (int)layer : null,
                   Hashed         = !string.Equals(p.Get("hash", "CRC32"), "None", StringComparison.OrdinalIgnoreCase),
                   Polynomial     = Hex(p.Get("polynomial")) ?? b.Polynomial,
                   Seed           = Hex(p.Get("seed")) ?? b.Seed,
                   XorOut         = Hex(p.Get("xorOut")) ?? b.XorOut,
                   HashInput      = p.Get("hashInput", b.HashInput),
                   StripBrackets  = Bool(p, "stripBrackets", b.StripBrackets),
                   StripTrueFlags = Bool(p, "stripTrueFlags", b.StripTrueFlags),
                   StripGenerics  = Bool(p, "stripGenerics", b.StripGenerics),
                   LowerHashInput = Bool(p, "lowerHashInput", b.LowerHashInput),
                   IdPrefix       = p.Props.TryGetValue("idPrefix", out string? prefix) ? prefix : b.IdPrefix,
                   Terminator     = p.Props.TryGetValue("terminator", out string? end) ? end : b.Terminator,
                   TypesHeader    = p.Props.TryGetValue("typesHeader", out string? th) ? th : b.TypesHeader,
                   FunctionsHeader = p.Props.TryGetValue("functionsHeader", out string? fh) ? fh : b.FunctionsHeader,
                   VectorType     = p.Get("vectorType", b.VectorType),
                   Builtins       = p.Has("builtins") ? p.Get("builtins").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : b.Builtins
               };
    }

    /// <summary>Writes the preset of <paramref name="style" /> into the protocol construct (what was set by hand is replaced).</summary>
    public static void Apply(SchemaConstruct protocol, string style)
    {
        var p = Preset(style);
        protocol.Set("style", p.Style);
        protocol.Set("hash", "CRC32");
        protocol.Set("polynomial", p.Polynomial.ToString("X8"));
        protocol.Set("seed", p.Seed.ToString("X8"));
        protocol.Set("xorOut", p.XorOut.ToString("X8"));
        protocol.Set("hashInput", p.HashInput);
        protocol.Set("stripBrackets", p.StripBrackets ? "true" : string.Empty);
        protocol.Set("stripTrueFlags", p.StripTrueFlags ? "true" : string.Empty);
        protocol.Set("stripGenerics", p.StripGenerics ? "true" : string.Empty);
        protocol.Props["idPrefix"]        = p.IdPrefix;
        protocol.Props["terminator"]      = p.Terminator;
        protocol.Props["typesHeader"]     = p.TypesHeader;
        protocol.Props["functionsHeader"] = p.FunctionsHeader;
        protocol.Set("vectorType", p.VectorType);
        protocol.Set("builtins", string.Join(' ', p.Builtins));
    }

    private static bool Bool(SchemaConstruct p, string key, bool fallback) => p.Props.ContainsKey(key) ? p.Flag(key) : fallback;

    /// <summary>A hex number as written (<c>62d6b459</c>, <c>0x62D6B459</c>, <c>#62d6b459</c>); null for anything else.</summary>
    public static uint? Hex(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        string t = text.Trim().TrimStart('#');
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        return uint.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v) ? v : null;
    }
}

/// <summary>A protocol's combinators: their declarations, what their ids are hashed from, and their ids.</summary>
public static class ProtocolHash
{
    private static readonly Regex TrueFlag = new(@"^\w+\.\d+\?true$", RegexOptions.Compiled);
    private static readonly Regex Place    = new(@"\{(\w+)(?::(lower|upper))?\}", RegexOptions.Compiled);

    /// <summary>Whether the construct is a combinator (a constructor of a type, or a function).</summary>
    public static bool IsCombinator(this SchemaConstruct c) => c.Kind is ConstructKind.Constructor or ConstructKind.Function;

    /// <summary>What the combinator's id is hashed from, by the rules (the template filled in and normalized).</summary>
    public static string HashInput(SchemaConstruct c, ProtocolRules rules)
    {
        var parms = c.Values.Where(v => !(rules.StripTrueFlags && TrueFlag.IsMatch(v.Value ?? string.Empty))).ToList();
        string Fill(string key) => key switch
                                   {
                                       "name"     => c.Name,
                                       "owner"    => c.Get("owner", c.Get("result")),
                                       "result"   => c.Get("result"),
                                       "params"   => string.Join(' ', parms.Select(p => string.IsNullOrEmpty(p.Name) || p.Name == "_" ? p.Value : $"{p.Name}:{p.Value}")),
                                       "types"    => string.Join(' ', parms.Select(p => p.Value)),
                                       "generics" => rules.StripGenerics ? string.Empty : string.Join(' ', c.List("generics").Select(g => g.Contains(':') ? g : g + ":Type")),
                                       "layer"    => rules.Layer?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                                       "salt"     => c.Get("salt"),
                                       _          => string.Empty
                                   };

        string text = Place.Replace(rules.HashInput, m =>
                                                     {
                                                         string v = Fill(m.Groups[1].Value);
                                                         return m.Groups[2].Value switch { "lower" => v.ToLowerInvariant(), "upper" => v.ToUpperInvariant(), _ => v };
                                                     });
        if (rules.StripBrackets) text = text.Replace('<', ' ').Replace('>', ' ').Replace(',', ' ');
        if (rules.LowerHashInput) text = text.ToLowerInvariant();
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    /// <summary>The id the rules give the combinator; null when the protocol does not hash (its ids are only ever written by hand).</summary>
    public static uint? Computed(SchemaConstruct c, ProtocolRules rules) =>
        rules.Hashed ? Crc32(Encoding.UTF8.GetBytes(HashInput(c, rules)), rules.Polynomial, rules.Seed, rules.XorOut) : null;

    /// <summary>The id the combinator has: the one written for it, else the one the rules give it.</summary>
    public static uint? IdOf(SchemaConstruct c, ProtocolRules rules) => ProtocolRules.Hex(c.Get("id")) ?? Computed(c, rules);

    /// <summary>The <c>{X:Type}</c> of a generic combinator, as written.</summary>
    public static string Generics(SchemaConstruct c) =>
        string.Join(' ', c.List("generics").Select(g => "{" + (g.Contains(':') ? g : g + ":Type") + "}"));

    /// <summary>The combinator as the protocol writes it: <c>user#d23c81a3 id:long first_name:string = User;</c>.</summary>
    public static string Declaration(SchemaConstruct c, ProtocolRules rules)
    {
        var text = new StringBuilder(c.Name);
        if (IdOf(c, rules) is { } id) text.Append(rules.IdPrefix).Append(id.ToString("x8", CultureInfo.InvariantCulture));
        if (Generics(c) is { Length: > 0 } g) text.Append(' ').Append(g);
        foreach (var p in c.Values) text.Append(' ').Append(string.IsNullOrEmpty(p.Name) || p.Name == "_" ? p.Value : $"{p.Name}:{p.Value}");
        text.Append(" = ").Append(c.Get("result", "?")).Append(rules.Terminator);
        return text.ToString();
    }

    /// <summary>The reflected CRC32 with its parameters (the usual ones: EDB88320, FFFFFFFF, FFFFFFFF).</summary>
    public static uint Crc32(byte[] data, uint polynomial = 0xEDB88320, uint seed = 0xFFFFFFFF, uint xorOut = 0xFFFFFFFF)
    {
        var table = Tables.GetOrAdd(polynomial, Table);
        uint crc = seed;
        foreach (byte b in data) crc = (crc >> 8) ^ table[(crc ^ b) & 0xFF];
        return crc ^ xorOut;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, uint[]> Tables = new();

    private static uint[] Table(uint polynomial)
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint entry = i;
            for (int j = 0; j < 8; j++) entry = (entry & 1) == 1 ? (entry >> 1) ^ polynomial : entry >> 1;
            table[i] = entry;
        }

        return table;
    }

    // ---- the types a parameter refers to ----------------------------------------------------------------

    private static readonly Regex Conditional = new(@"^(\w+)\.(\d+)\?(.+)$", RegexOptions.Compiled);

    /// <summary>The flags field and bit a conditional parameter's type names (<c>flags.3?string</c>); null for one that is not conditional.</summary>
    public static (string Field, int Bit, string Type)? ConditionOf(string? type)
    {
        var m = Conditional.Match(type ?? string.Empty);
        return m.Success ? (m.Groups[1].Value, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), m.Groups[3].Value) : null;
    }

    /// <summary>The type names a parameter's type is made of: <c>flags.0?Vector&lt;InputUser&gt;</c> is Vector and InputUser.</summary>
    public static IEnumerable<string> TypeNames(string? type)
    {
        string t = (type ?? string.Empty).Trim().TrimStart('!', '%');
        if (ConditionOf(t) is { } c) t = c.Type.TrimStart('!', '%');
        foreach (string part in t.Split(['<', '>', ',', ' ', '[', ']'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            yield return part.TrimStart('%');
    }

    /// <summary>The boxed types the draft's constructors build, with their constructors.</summary>
    public static IReadOnlyDictionary<string, List<SchemaConstruct>> Types(SchemaDraft draft)
    {
        var types = new Dictionary<string, List<SchemaConstruct>>(StringComparer.Ordinal);
        foreach (var c in draft.Of(ConstructKind.Constructor))
        {
            string result = c.Get("result", "?");
            if (!types.TryGetValue(result, out var list)) types[result] = list = [];
            list.Add(c);
        }

        return types;
    }
}

/// <summary>TL text: reading a schema into a draft, and writing a draft's protocol out.</summary>
public static class TlText
{
    private static readonly Regex Decl = new(@"^(?<name>[\w.]+)(?:#(?<id>[0-9a-fA-F]{1,8}))?(?<generics>(?:\s*\{[^}]*\})*)(?<params>.*?)=\s*(?<result>[^;]+?)\s*;?\s*$",
                                            RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>
    ///     Reads TL (or the Telefrag.Storage export, which is TL without the semicolons) into <paramref name="draft" />: a constructor for
    ///     each declaration under <c>---types---</c> (and before any header), a function for each under <c>---functions---</c>. Returns the
    ///     lines it could not read, with why.
    /// </summary>
    public static IReadOnlyList<string> Read(string text, SchemaDraft draft, ProtocolRules rules)
    {
        var problems = new List<string>();
        bool functions = false;
        var pending = new StringBuilder();
        int lineNo = 0, startLine = 0;

        foreach (string raw in text.Replace("\r", string.Empty).Split('\n'))
        {
            lineNo++;
            string line = raw;
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0) line = line[..comment];
            line = line.Trim();
            if (line.Length == 0) continue;

            var header = Regex.Match(line, @"^---\s*(\w+)\s*---$");
            if (header.Success)
            {
                functions = header.Groups[1].Value.Equals("functions", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (pending.Length == 0) startLine = lineNo;
            pending.Append(pending.Length > 0 ? " " : string.Empty).Append(line);

            // a declaration ends with the terminator, or with its "= Result" when the terminator is left off (and, in a dialect
            // without one, at the end of the line); until then it runs on over the lines
            bool ended = rules.Terminator.Length == 0 || line.EndsWith(rules.Terminator, StringComparison.Ordinal) || pending.ToString().Contains('=');
            if (!ended) continue;

            string decl = pending.ToString();
            pending.Clear();
            if (Add(decl, functions, draft) is { } why) problems.Add($"line {startLine}: {why}");
        }

        if (pending.Length > 0) problems.Add($"line {startLine}: the declaration does not end");
        return problems;
    }

    /// <summary>Adds one declaration; returns why it could not, or null.</summary>
    private static string? Add(string decl, bool function, SchemaDraft draft)
    {
        var m = Decl.Match(decl.Trim());
        if (!m.Success) return $"\"{Short(decl)}\" is not a declaration (name#id params = Type;)";

        var kind = function ? ConstructKind.Function : ConstructKind.Constructor;
        string name = m.Groups["name"].Value;
        if (draft.Find(kind, name) is not null)
        {
            // TL may have the same name twice (an old layer's beside the new one): the later is kept under another name
            string other = name + "_" + (m.Groups["id"].Success ? m.Groups["id"].Value.ToLowerInvariant() : "2");
            if (draft.Find(kind, other) is not null) return $"{name} is declared twice";
            name = other;
        }

        var c = draft.Add(kind, name);
        if (m.Groups["id"].Success) c.Set("id", m.Groups["id"].Value.ToLowerInvariant().PadLeft(8, '0'));
        c.Set("result", m.Groups["result"].Value.Trim());

        var generics = Regex.Matches(m.Groups["generics"].Value, @"\{([^}]*)\}").Select(g => g.Groups[1].Value.Trim()).ToList();
        if (generics.Count > 0) c.Set("generics", string.Join(", ", generics));

        foreach (string token in Tokens(m.Groups["params"].Value))
        {
            int colon = token.IndexOf(':');
            c.Values.Add(colon > 0 ? new SchemaValue { Name = token[..colon], Value = token[(colon + 1)..] } : new SchemaValue { Name = "_", Value = token });
        }

        return null;
    }

    /// <summary>The parameters of a declaration: split at spaces, but not inside <c>&lt;&gt;</c> or <c>[]</c>.</summary>
    internal static IEnumerable<string> Tokens(string text)
    {
        var token = new StringBuilder();
        int depth = 0;
        foreach (char ch in text)
        {
            if (ch is '<' or '[') depth++;
            if (ch is '>' or ']') depth = Math.Max(0, depth - 1);
            if (char.IsWhiteSpace(ch) && depth == 0)
            {
                if (token.Length > 0) yield return token.ToString();
                token.Clear();
                continue;
            }

            token.Append(ch);
        }

        if (token.Length > 0) yield return token.ToString();
    }

    private static string Short(string text) => text.Length <= 60 ? text : text[..57] + "...";

    /// <summary>The draft's protocol as text: constructors (by type), then the functions under their header, in the protocol's own way.</summary>
    public static string Write(SchemaDraft draft)
    {
        var rules = ProtocolRules.Of(draft);
        var text  = new StringBuilder();
        text.Append("// ").Append(draft.Name);
        if (rules.Layer is { } layer) text.Append(" — layer ").Append(layer);
        text.AppendLine().AppendLine();

        var functions = draft.Of(ConstructKind.Function).ToList();
        if (functions.Count > 0 && rules.TypesHeader.Length > 0) text.AppendLine(rules.TypesHeader).AppendLine();

        foreach (var group in draft.Of(ConstructKind.Constructor).GroupBy(c => c.Get("result")).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            foreach (var c in group) text.AppendLine(ProtocolHash.Declaration(c, rules));
            text.AppendLine();
        }

        if (functions.Count > 0)
        {
            if (rules.FunctionsHeader.Length > 0) text.AppendLine(rules.FunctionsHeader).AppendLine();
            foreach (var f in functions.OrderBy(f => f.Name, StringComparer.Ordinal)) text.AppendLine(ProtocolHash.Declaration(f, rules));
        }

        return text.ToString().TrimEnd() + Environment.NewLine;
    }

    // ---- C# ---------------------------------------------------------------------------------------------

    /// <summary>
    ///     The protocol as C#: for TL, an abstract record per type and a sealed record per constructor (with its id), and a record per
    ///     function that says what it returns; for Telefrag.Storage, a class per type whose constructors carry <c>[Storage]</c>.
    /// </summary>
    public static string CSharp(SchemaDraft draft)
    {
        var rules = ProtocolRules.Of(draft);
        var text = new StringBuilder();
        text.AppendLine("// " + draft.Name + " (made by Silo's Schema Lab)");
        text.AppendLine("namespace " + Pascal(draft.Name) + ";").AppendLine();
        bool storage = rules.Style == ProtocolRules.StorageStyle;
        if (storage) text.AppendLine("using Telefrag.Storage;").AppendLine();

        foreach (var (type, ctors) in ProtocolHash.Types(draft).OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            if (storage)
            {
                var owner = ctors[0].Get("owner");
                if (owner.Length > 0) text.AppendLine($"[StorageName(\"{owner}\")]");
                text.AppendLine($"public sealed class {Pascal(type)}").AppendLine("{");
                foreach (var c in ctors)
                {
                    var ps = c.Values.Where(p => p.Name != "_").ToList();
                    text.AppendLine($"    // {ProtocolHash.Declaration(c, rules)}");
                    text.AppendLine($"    [Storage({string.Join(", ", ps.Select(p => "\"" + p.Name + "\""))})]");
                    text.AppendLine($"    public {Pascal(type)}({string.Join(", ", ps.Select(p => $"{ClrType(p.Value, rules)} {Camel(p.Name)}"))})");
                    text.AppendLine("    {");
                    foreach (var p in ps) text.AppendLine($"        {Pascal(p.Name)} = {Camel(p.Name)};");
                    text.AppendLine("    }").AppendLine();
                }

                foreach (var p in ctors.SelectMany(c => c.Values).Where(p => p.Name != "_").DistinctBy(p => p.Name))
                    text.AppendLine($"    public {ClrType(p.Value, rules)} {Pascal(p.Name)} {{ get; }}");
                text.AppendLine("}").AppendLine();
                continue;
            }

            text.AppendLine($"/// <summary>The TL type {type}.</summary>");
            text.AppendLine($"public abstract record {Pascal(type)};").AppendLine();
            foreach (var c in ctors) Record(text, c, rules, $" : {Pascal(type)}");
        }

        foreach (var f in draft.Of(ConstructKind.Function)) Record(text, f, rules, $" : ITlFunction<{ClrType(f.Get("result"), rules)}>");
        if (!storage && draft.Of(ConstructKind.Function).Any())
            text.AppendLine("/// <summary>A function of the protocol, and what it returns.</summary>").AppendLine("public interface ITlFunction<TResult>;");
        return text.ToString();
    }

    private static void Record(StringBuilder text, SchemaConstruct c, ProtocolRules rules, string baseType)
    {
        var ps = c.Values.Where(p => p.Name != "_" && p.Value != "#").ToList();
        text.AppendLine($"/// <summary><c>{ProtocolHash.Declaration(c, rules).Replace("<", "&lt;").Replace(">", "&gt;")}</c></summary>");
        text.AppendLine($"public sealed record {Pascal(c.Name)}({string.Join(", ", ps.Select(p => $"{ClrType(p.Value, rules)} {Pascal(p.Name)}"))}){baseType}");
        text.AppendLine("{");
        if (ProtocolHash.IdOf(c, rules) is { } id) text.AppendLine($"    public const uint Id = 0x{id:x8};");
        text.AppendLine("}").AppendLine();
    }

    /// <summary>The .NET type a parameter's type stands for.</summary>
    public static string ClrType(string? type, ProtocolRules rules)
    {
        string t = (type ?? "object").Trim().TrimStart('!', '%');
        if (ProtocolHash.ConditionOf(t) is { } c)
        {
            string inner = ClrType(c.Type, rules);
            return c.Type == "true" ? "bool" : inner.EndsWith('?') ? inner : inner + "?";
        }

        int lt = t.IndexOf('<');
        if (lt > 0 && t.EndsWith('>'))
        {
            string outer = t[..lt], arg = t[(lt + 1)..^1];
            return outer.Equals("vector", StringComparison.OrdinalIgnoreCase) || outer == rules.VectorType ? $"List<{ClrType(arg, rules)}>" : $"{Pascal(outer)}<{ClrType(arg, rules)}>";
        }

        return t switch
               {
                   "int" or "Int32"               => "int",
                   "long" or "Int64"              => "long",
                   "double" or "Double"           => "double",
                   "string" or "String"           => "string",
                   "bytes" or "int256" or "Byte[]" => "byte[]",
                   "int128"                       => "Int128",
                   "Bool" or "true" or "Boolean"  => "bool",
                   "#"                            => "uint",
                   "X" or "Object" or "Type"      => "object",
                   _                              => Pascal(t)
               };
    }

    /// <summary><c>messages.getHistory</c> as <c>MessagesGetHistory</c>.</summary>
    public static string Pascal(string name)
    {
        var parts = Regex.Split(name, @"[^A-Za-z0-9]+").Where(p => p.Length > 0);
        string joined = string.Concat(parts.Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        return joined.Length == 0 ? "_" : char.IsDigit(joined[0]) ? "_" + joined : joined;
    }

    private static string Camel(string name)
    {
        string p = Pascal(name);
        return char.ToLowerInvariant(p[0]) + p[1..];
    }
}

/// <summary>
///     The types of a draft and what refers to what, for the type diagram: a protocol's types (each with its constructors) and the
///     types their parameters use; a schema's classes (what they inherit and include) and the enums their attributes take.
/// </summary>
public sealed record TypeGraph(IReadOnlyList<TypeGraph.Node> Nodes, IReadOnlyList<(string From, string To, string Kind)> Edges)
{
    /// <param name="Key">The type's name (as a protocol or the schema writes it).</param>
    /// <param name="Kind">What it is: a protocol type, a class, an enum.</param>
    /// <param name="Lines">What is in it: constructors, attributes.</param>
    /// <param name="Select">The construct selecting the node selects.</param>
    public sealed record Node(string Key, string Kind, IReadOnlyList<string> Lines, string? Select);

    public static TypeGraph Of(SchemaDraft draft)
    {
        var nodes = new List<Node>();
        var edges = new List<(string, string, string)>();
        var rules = ProtocolRules.Of(draft);
        var types = ProtocolHash.Types(draft);
        var builtin = rules.Builtins.ToHashSet(StringComparer.Ordinal);

        foreach (var (type, ctors) in types.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            nodes.Add(new Node(type, "type", ctors.Select(c => c.Name).ToList(), ctors[0].Ref));
            foreach (string used in ctors.SelectMany(c => c.Values).SelectMany(p => ProtocolHash.TypeNames(p.Value)).Distinct())
                if (!builtin.Contains(used) && types.ContainsKey(used) && used != type)
                    edges.Add((type, used, "uses"));
        }

        var functions = draft.Of(ConstructKind.Function).ToList();
        foreach (var ns in functions.GroupBy(f => f.Name.Contains('.') ? f.Name[..f.Name.IndexOf('.')] : "(functions)").OrderBy(g => g.Key))
        {
            string key = "fn:" + ns.Key;
            nodes.Add(new Node(key, "functions", ns.Select(f => f.Name.Contains('.') ? f.Name[(f.Name.IndexOf('.') + 1)..] : f.Name).ToList(), ns.First().Ref));
            foreach (string result in ns.SelectMany(f => ProtocolHash.TypeNames(f.Get("result"))).Distinct())
                if (types.ContainsKey(result))
                    edges.Add((key, result, "returns"));
        }

        foreach (var c in draft.Of(ConstructKind.Class))
        {
            nodes.Add(new Node(c.Name, "class", c.Members.ToList(), c.Ref));
            foreach (var r in draft.Of(ConstructKind.Relation).Where(r => string.Equals(r.Get("subject"), c.Name, StringComparison.OrdinalIgnoreCase)))
                edges.Add((c.Name, r.Get("target"), r.Get("relation", "Inheritance") == "Auxiliary" ? "includes" : "inherits"));
            foreach (string member in c.Members)
                if (draft.Find(ConstructKind.Attribute, member) is { } a && SchemaTypes.EnumOf(a.Get("type")) is { } e)
                    edges.Add((c.Name, "enum:" + e, "uses"));
        }

        foreach (var e in draft.Of(ConstructKind.Enum)) nodes.Add(new Node("enum:" + e.Name, "enum", e.Values.Select(v => v.Name).ToList(), e.Ref));

        var keys = nodes.Select(n => n.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new TypeGraph(nodes, edges.Where(e => keys.Contains(e.Item1) && keys.Contains(e.Item2)).Distinct().ToList());
    }

    /// <summary>
    ///     The nodes in layers: what nothing refers to first, then what they refer to, and so on (a cycle is broken where it is entered
    ///     the least), so arrows mostly run down the page.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<Node>> Layers()
    {
        var incoming = Nodes.ToDictionary(n => n.Key, _ => 0, StringComparer.OrdinalIgnoreCase);
        var outgoing = Nodes.ToDictionary(n => n.Key, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to, _) in Edges)
        {
            incoming[to]++;
            outgoing[from].Add(to);
        }

        var left   = Nodes.ToDictionary(n => n.Key, n => n, StringComparer.OrdinalIgnoreCase);
        var layers = new List<IReadOnlyList<Node>>();
        while (left.Count > 0)
        {
            var layer = left.Values.Where(n => incoming[n.Key] == 0).ToList();
            if (layer.Count == 0) layer = [left.Values.OrderBy(n => incoming[n.Key]).ThenBy(n => n.Key, StringComparer.Ordinal).First()];

            foreach (var n in layer)
            {
                left.Remove(n.Key);
                foreach (string to in outgoing[n.Key]) incoming[to]--;
            }

            layers.Add(layer.OrderBy(n => n.Key, StringComparer.Ordinal).ToList());
        }

        return layers;
    }
}
