#:property TargetFramework=net10.0
#:property ImplicitUsings=enable
#:property PublishAot=false
#:property PublishTrimmed=false
#:package System.Reflection.MetadataLoadContext@10.0.0

// Regenerates "Claude outputs/contracts.csv": every interface declared under Silo/Contracts and Silo.Storage.Contracts, with
// the app types that implement it (directly, or through a base class / a derived interface), the interfaces that extend it,
// and the test doubles. usage: dotnet run contracts.cs -- <repo> <artifacts bin> <out.csv>
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

var repo = args[0];
var bin = args[1];
var outFile = args[2];

// the contracts and their files, from the source
var files = new Dictionary<string, string>();
foreach (var dir in new[] { Path.Combine(repo, "Silo", "Contracts"), Path.Combine(repo, "Silo.Storage.Contracts") })
    foreach (var f in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
    {
        if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
        foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\binterface\s+(I[A-Za-z0-9_]+)"))
            files.TryAdd(m.Groups[1].Value, Path.GetRelativePath(repo, f));
    }

string Dll(string project) => Directory.GetFiles(Path.Combine(bin, project), project + ".dll", SearchOption.AllDirectories).First();
var appDlls = new[] { Dll("Silo"), Dll("Silo.Storage.Contracts") };
var testDlls = new[] { Dll("Silo.Tests"), Dll("Silo.Storage.Contracts.Tests") };

// resolve against everything next to the assemblies and the shared frameworks
var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
var core = RuntimeEnvironment.GetRuntimeDirectory();
var shared = Path.GetDirectoryName(Path.GetDirectoryName(core.TrimEnd(Path.DirectorySeparatorChar)))!;
var version = Path.GetFileName(core.TrimEnd(Path.DirectorySeparatorChar));
var desktop = Directory.GetDirectories(Path.Combine(shared, "Microsoft.WindowsDesktop.App")).OrderByDescending(d => d).First();
foreach (var dir in new[] { desktop, core }.Concat(Directory.GetDirectories(Path.Combine(shared, "Microsoft.AspNetCore.App")).OrderByDescending(d => d).Take(1)).Concat(appDlls.Concat(testDlls).Select(Path.GetDirectoryName)!))
    foreach (var f in Directory.GetFiles(dir!, "*.dll", SearchOption.AllDirectories).OrderBy(f => f.Contains("runtimes") && !f.Contains("win") ? 1 : 0)) paths.TryAdd(Path.GetFileName(f), f);
using var mlc = new MetadataLoadContext(new PathAssemblyResolver(paths.Values));

static IEnumerable<Type> Types(Assembly a)
{
    try { return a.GetTypes(); }
    catch (ReflectionTypeLoadException ex)
    {
        foreach (var m in ex.LoaderExceptions.Select(e => e?.Message).Distinct().Take(10)) Console.WriteLine($"load: {m}");
        return ex.Types.Where(t => t is not null)!;
    }
}

static string Name(Type t) => t.IsGenericTypeDefinition && t.IsInterface ? Regex.Replace(t.Name, "`\\d+$", "") + "<" + string.Join(", ", t.GetGenericArguments().Select(a => a.Name)) + ">" : Regex.Replace(t.Name, "`\\d+$", "");
static string Plain(Type t) => Regex.Replace(t.Name, "`\\d+$", "");
static bool Generated(Type t) => t.Name.Contains('<') || t.FullName?.Contains('<') == true;
static Type Open(Type t) => t.IsGenericType && !t.IsGenericTypeDefinition ? t.GetGenericTypeDefinition() : t;
static Type[] Ifaces(Type t) { try { return t.GetInterfaces().Select(Open).ToArray(); } catch (Exception ex) { Console.WriteLine($"interfaces of {t.Name}: {ex.Message}"); return []; } }

var app = appDlls.SelectMany(d => Types(mlc.LoadFromAssemblyPath(d))).Where(t => !Generated(t)).ToList();
var tests = testDlls.SelectMany(d => Types(mlc.LoadFromAssemblyPath(d))).Where(t => !Generated(t)).ToList();
var contracts = app.Where(t => t.IsInterface && files.ContainsKey(Plain(t))).ToList();

// a generic interface keeps its plain name unless a non-generic one shares it (IAdapter and IAdapter<TFrom, TTo>)
var plainNames = app.Where(t => t.IsInterface && !t.IsGenericTypeDefinition).Select(Plain).ToHashSet();
string Label(Type t) => t.IsInterface && t.IsGenericTypeDefinition && !plainNames.Contains(Plain(t)) ? Plain(t) : Name(t);

// what each app type's own declarations list after the colon (all its partial parts): "Name`arity", from the source
var listed = new Dictionary<string, HashSet<string>>();
var decl = new Regex(@"\b(?:class|record|struct|interface)\s+(\w+)\s*(<(?:[^<>]|<[^<>]*>)*>)?\s*(\((?:[^()]|\([^()]*\))*\))?\s*:\s*([^{;]+?)\s*(?=\bwhere\b|\{|;)", RegexOptions.Singleline);
foreach (var f in Directory.EnumerateFiles(repo, "*.cs", SearchOption.AllDirectories))
{
    if (Regex.IsMatch(f, @"\\(bin|obj)\\|\.Tests\\")) continue;
    var src = Regex.Replace(File.ReadAllText(f), @"//[^\n]*|/\*.*?\*/|""(?:[^""\\\n]|\\.)*""", "", RegexOptions.Singleline);
    foreach (Match m in decl.Matches(src))
    {
        if (!listed.TryGetValue(m.Groups[1].Value, out var set)) listed[m.Groups[1].Value] = set = [];
        foreach (var b in BaseNames(m.Groups[4].Value)) set.Add(b);
    }
}

// "A, IB<C, D<E>>, IF" -> A`0, IB`2, IF`0
static IEnumerable<string> BaseNames(string list)
{
    int depth = 0, commas = 0;
    string? name = null;
    var word = new StringBuilder();
    foreach (char ch in list + ",")
    {
        if (depth == 0 && (char.IsLetterOrDigit(ch) || ch == '_' || ch == '.')) { word.Append(ch); continue; }
        if (depth == 0 && word.Length > 0) { name = word.ToString().Split('.').Last(); word.Clear(); }
        if (ch == '<') { if (depth++ == 0) commas = 0; }
        else if (ch == '>') depth--;
        else if (ch == ',' && depth == 1) commas++;
        else if (ch == ',' && depth == 0 && name is not null) { yield return $"{name}`{commas}"; name = null; commas = 0; }
        if (ch == '>' && depth == 0 && name is not null) commas++; // a generic's arity is its commas + 1
    }
}

string Arity(Type c) => $"{Plain(c)}`{(c.IsGenericTypeDefinition ? c.GetGenericArguments().Length : 0)}";

string Join(IEnumerable<Type> ts) => string.Join("; ", ts.Select(Label).Distinct().OrderBy(n => n, StringComparer.Ordinal));
static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

var sb = new StringBuilder();
sb.AppendLine("\"Contract\",\"File\",\"Implementations\",\"Direct\",\"ViaBaseOrDerivedInterface\",\"ExtendedBy\",\"TestDoubles\"");
foreach (var c in contracts.OrderBy(c => Label(c), StringComparer.Ordinal))
{
    bool Has(Type t) => Ifaces(t).Contains(c);
    var classes = app.Where(t => !t.IsInterface && Has(t)).ToList();
    // direct: the type's own declaration lists it (from the source; a type not found there: its base does not have it and no
    // other interface it has brings it)
    var direct = classes.Where(t => listed.TryGetValue(Plain(t), out var own)
                                        ? own.Contains(Arity(c))
                                        : !(t.BaseType is { } b && Has(b)) && !Ifaces(t).Any(j => j != c && Ifaces(j).Contains(c))).ToList();
    var via = classes.Except(direct).ToList();
    // extended by: every interface that has it
    var extendedBy = app.Where(t => t.IsInterface && t != c && Has(t)).ToList();
    var doubles = tests.Where(t => !t.IsInterface && Has(t)).ToList();

    // the formats are too many to list here: formats.csv has them (as the report always said)
    bool formats = Name(c) is "IFormat" or "IFileFormat";
    sb.AppendLine(string.Join(",", Q(Label(c)), Q(files[Plain(c)]), Q(classes.Select(Label).Distinct().Count().ToString()),
                              Q(formats ? "see formats.csv" : Join(direct)), Q(formats ? "see formats.csv" : Join(via)), Q(Join(extendedBy)), Q(Join(doubles))));
}
File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false));
Console.WriteLine($"contracts: {contracts.Count} (names declared in source: {files.Count})");
foreach (var missing in files.Keys.Except(contracts.Select(Plain)).OrderBy(n => n)) Console.WriteLine($"not in an assembly: {missing} ({files[missing]})");
