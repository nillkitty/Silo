using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Silo.Contracts.Core;
using Silo.Providers.Data.Source;
using Silo.Providers.Format;
using Silo.Providers.Format.Tables;
using Silo.Providers.Script;
using Silo.TextEditing;

namespace Silo.Notebooks;

/// <summary>A language a notebook cell or a playground can be written in, and how it runs.</summary>
/// <param name="Id">What a notebook keeps (<c>csharp</c>).</param>
/// <param name="DisplayName">What menus call it.</param>
/// <param name="JupyterName">The language name Jupyter tools read (<c>C#</c>).</param>
/// <param name="ProviderType">The script provider that runs it in process; null for a language that cannot be run here.</param>
/// <param name="Editor">The text editor's language, for highlighting; null when the editor has none (SQL has its own, see <see cref="NotebookHighlighting" />).</param>
/// <param name="EchoesTables">Whether the runtime writes each table out as text too (DuckDB does): the table is shown, the text is not.</param>
public sealed record NotebookLanguage(string Id, string DisplayName, string JupyterName, Type? ProviderType, TextLanguage? Editor, bool EchoesTables = false)
{
    /// <summary>Whether cells in it can be run.</summary>
    public bool CanRun => ProviderType is not null && Provider() is not null;

    /// <summary>The provider that runs the language (the one the app has registered); null when there is none.</summary>
    public IInProcScriptHost? Provider()
    {
        if (ProviderType is null) return null;

        var registered = App.Resolve<IEnumerable<IScriptProvider>>()?.FirstOrDefault(ProviderType.IsInstanceOfType)
                         ?? Formats.All.OfType<IScriptProvider>().FirstOrDefault(ProviderType.IsInstanceOfType);
        return registered as IInProcScriptHost ?? (Activator.CreateInstance(ProviderType) as IInProcScriptHost);
    }

    public override string ToString() => DisplayName;
}

/// <summary>The languages of notebooks and playgrounds.</summary>
public static class NotebookLanguages
{
    public const string Default = "csharp";

    public static IReadOnlyList<NotebookLanguage> All { get; } =
    [
        new("csharp",     "C#",           "C#",         typeof(CSharp),                 TextLanguage.CSharp),
        new("fsharp",     "F#",           "F#",         typeof(Providers.Script.FSharp), TextLanguage.FSharp),
        new("powershell", "PowerShell",   "PowerShell", typeof(Providers.Script.PowerShell), TextLanguage.PowerShell),
        new("sql",        "SQL (DuckDB)", "SQL",        typeof(DuckDbSql),              null, true),
        new("python",     "Python",       "python",     null,                           TextLanguage.Python)
    ];

    /// <summary>The languages that can be run.</summary>
    public static IReadOnlyList<NotebookLanguage> Runnable => All.Where(l => l.ProviderType is not null).ToList();

    public static NotebookLanguage? Find(string? id) => All.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>A language as Jupyter, Polyglot or VS Code names it (<c>C#</c>, <c>pwsh</c>, <c>sql</c>); null for one not known.</summary>
    public static string? FromJupyter(string? name) => name?.Trim().ToLowerInvariant() switch
                                                       {
                                                           "c#" or "csharp" or ".net-csharp"             => "csharp",
                                                           "f#" or "fsharp" or ".net-fsharp"             => "fsharp",
                                                           "powershell" or "pwsh" or ".net-pwsh"         => "powershell",
                                                           "sql" or "duckdb" or "postgresql"             => "sql",
                                                           "python" or "python3"                         => "python",
                                                           _                                             => null
                                                       };
}

/// <summary>
///     Runs code for a notebook (or a playground): one script context per language, made when the language first runs and kept,
///     so what one cell defines the next can use. Output arrives as <see cref="CellOutput" />s while the code runs (on a pool
///     thread: a view marshals them).
/// </summary>
public sealed class NotebookKernel : IDisposable
{
    private readonly Dictionary<string, IScriptContext> _contexts = new(StringComparer.OrdinalIgnoreCase);
    private          IScriptContext?                    _running;

    /// <summary>How long one run may take before it is stopped; null for no limit.</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>
    ///     Variables every C#, F# and PowerShell context gets when it is made (<c>silo</c>, the Silo the notebook is in). SQL gets none:
    ///     a DuckDB variable can only hold a value, not an object.
    /// </summary>
    public Dictionary<string, object> Globals { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether something is running.</summary>
    public bool IsBusy => _running is not null;

    /// <summary>The languages that have state now (have run something since the last restart).</summary>
    public IReadOnlyCollection<string> Started
    {
        get
        {
            lock (_contexts) return _contexts.Keys.ToList();
        }
    }

    /// <summary>
    ///     Runs <paramref name="code" /> in <paramref name="languageId" />'s context, handing each output to <paramref name="output" />
    ///     as it comes. Values are gathered and handed out when the run ends (objects of one type together, as one table).
    /// </summary>
    /// <returns>Whether it succeeded, and how long it took.</returns>
    public async Task<(bool Ok, TimeSpan Elapsed)> RunAsync(string code, string languageId, Action<CellOutput> output)
    {
        var language = NotebookLanguages.Find(languageId);
        if (language?.Provider() is not { } host)
        {
            output(new CellOutput(OutputKind.Error, $"{language?.DisplayName ?? languageId} cannot be run here: Silo runs C#, F#, PowerShell and SQL (DuckDB) cells."));
            return (false, TimeSpan.Zero);
        }

        var context = ContextFor(language, host);
        if (context is ScriptContextBase timed) timed.Timeout = Timeout;

        // "expr.*": what expr is made of, instead of what it is
        var structure = MemberQuery.Parse(code, language.Id, context as IScriptAssist);
        if (structure is not null) code = structure.Code;

        var values = new List<object>();
        bool tableShown = false;

        void Text(object? s, string text)
        {
            if (language.EchoesTables && tableShown) return;
            output(new CellOutput(OutputKind.Text, text));
        }

        void Warning(object? s, object o) => output(new CellOutput(OutputKind.Warning, OutputFormatter.Message(o)));
        // code that touched the window from this (non-UI) thread is run again on the UI thread, so its error is held back
        var  ui          = System.Windows.Application.Current?.Dispatcher;
        bool canRetry    = ui is not null; // once: a second failure is shown as it is
        bool wrongThread = false;

        void Error(object? s, object o)
        {
            if (canRetry && IsWrongThread(o))
            {
                wrongThread = true;
                return;
            }

            output(new CellOutput(OutputKind.Error, OutputFormatter.Message(o)));
        }

        void Value(object? s, object o)
        {
            if (o is ITabularDataSource) tableShown = true;
            lock (values) values.Add(o);
        }

        context.TextOutput   += Text;
        context.WarningEvent += Warning;
        context.ErrorEvent   += Error;
        context.ObjectOutput += Value;
        _running             =  context;
        var clock = Stopwatch.StartNew();
        try
        {
            IScriptResult result;
            try
            {
                var abandon = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _abandon = abandon;
                var run      = context.RunAsync(code);
                if (await Task.WhenAny(run, abandon.Task) != run)
                {
                    // asked to stop, and it did not (code that never looks up, a loop): it is left to run on its own, out of the way,
                    // and the language starts afresh next time
                    lock (_contexts)
                        if (_contexts.TryGetValue(language.Id, out var current) && ReferenceEquals(current, context))
                            _contexts.Remove(language.Id);
                    _ = run.ContinueWith(_ => (context as IDisposable)?.Dispose(), TaskScheduler.Default);
                    output(new CellOutput(OutputKind.Error, $"Stopped. The code did not stop by itself, so it was left behind: {language.DisplayName} starts afresh on the next run."));
                    return (false, clock.Elapsed);
                }

                result = await run;

                if (wrongThread)
                {
                    // it reached for the window from the wrong thread: run it again where the window lives
                    wrongThread = false;
                    canRetry    = false;
                    lock (values) values.Clear();
                    output(new CellOutput(OutputKind.Warning, "The code touched the window from a background thread; it was run again on the UI thread."));
                    result = await ui!.InvokeAsync(() => context.RunAsync(code)).Task.Unwrap();
                }
            }
            catch (Exception ex) when (canRetry && IsWrongThread(ex))
            {
                canRetry = false;
                lock (values) values.Clear();
                output(new CellOutput(OutputKind.Warning, "The code touched the window from a background thread; it was run again on the UI thread."));
                try
                {
                    result = await ui!.InvokeAsync(() => context.RunAsync(code)).Task.Unwrap();
                }
                catch (Exception again)
                {
                    output(new CellOutput(OutputKind.Error, OutputFormatter.Message(again)));
                    return (false, clock.Elapsed);
                }
            }
            catch (Exception ex)
            {
                // the context was let go under the run (Restart), or the runtime itself broke
                output(new CellOutput(OutputKind.Error, OutputFormatter.Message(ex)));
                return (false, clock.Elapsed);
            }

            List<object> gathered;
            lock (values) gathered = [.. values];
            try
            {
                if (structure is not null)
                {
                    // the last value is the one looked into; anything before it is shown as usual
                    if (gathered.Count == 0)
                    {
                        if (result.IsSuccessful) output(new CellOutput(OutputKind.Error, $"{structure.Expression} came to nothing to look into"));
                        return (false, clock.Elapsed);
                    }

                    foreach (var o in OutputFormatter.Format(gathered[..^1])) output(o);
                    output(OutputFormatter.Members(gathered[^1], structure.Static));
                }
                else
                {
                    foreach (var o in OutputFormatter.Format(gathered)) output(o);
                }
            }
            catch (Exception ex)
            {
                output(new CellOutput(OutputKind.Error, "The result could not be shown: " + OutputFormatter.Message(ex)));
            }

            return (result.IsSuccessful, clock.Elapsed);
        }
        finally
        {
            _running             =  null;
            context.TextOutput   -= Text;
            context.WarningEvent -= Warning;
            context.ErrorEvent   -= Error;
            context.ObjectOutput -= Value;
        }
    }

    /// <summary>
    ///     Whether <paramref name="error" /> is WPF refusing a thread that is not the UI thread, however it was wrapped: "the calling
    ///     thread cannot access this object because a different thread owns it" (a <see cref="System.Windows.Threading.Dispatcher" />
    ///     access check), or "the calling thread must be STA" (a window or control made off the UI thread).
    /// </summary>
    internal static bool IsWrongThread(object? error)
    {
        for (var ex = error as Exception; ex is not null; ex = ex.InnerException)
        {
            if (ex is AggregateException { InnerExceptions.Count: > 0 } many && many.InnerExceptions.Any(IsWrongThread)) return true;
            if (ex is InvalidOperationException &&
                (ex.TargetSite?.DeclaringType == typeof(System.Windows.Threading.Dispatcher) ||
                 ex.StackTrace?.Contains("VerifyAccess", StringComparison.Ordinal) == true ||
                 // "The calling thread must be STA": a WPF object (a window, a control) made off the UI thread
                 (ex.TargetSite is ConstructorInfo { DeclaringType: { } made } && IsWpf(made.Assembly))))
                return true;
        }

        return false;
    }

    private static bool IsWpf(Assembly assembly) => assembly.GetName().Name is "PresentationCore" or "PresentationFramework" or "WindowsBase";

    /// <summary>The language's context: the one that has run, or a new one (given the <see cref="Globals" />).</summary>
    private IScriptContext ContextFor(NotebookLanguage language, IInProcScriptHost host)
    {
        lock (_contexts)
        {
            if (_contexts.TryGetValue(language.Id, out var context)) return context;

            context = host.CreateContext();
            _contexts[language.Id] = context;
            if (language.Id != "sql")
                foreach (var (name, value) in Globals)
                    try
                    {
                        context.AddVariable(language.Id == "powershell" ? "$" + name : name, value);
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Debug(ex, "The notebook variable {Name} could not be given to {Language}", name, language.Id);
                    }

            return context;
        }
    }

    /// <summary>
    ///     The help the language's context gives with code (completion, problems, what a name is), from the same state cells run in;
    ///     null for a language that cannot run here or has none. Makes the context when the language has not run yet: call it off the
    ///     UI thread.
    /// </summary>
    public IScriptAssist? Assist(string languageId)
    {
        var language = NotebookLanguages.Find(languageId);
        if (_disposed || language?.Provider() is not { } host) return null;
        return ContextFor(language, host) as IScriptAssist;
    }

    private volatile bool _disposed;

    /// <summary>How long a run that was asked to stop is given to stop by itself before it is left behind.</summary>
    public static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(2);

    private TaskCompletionSource? _abandon;

    /// <summary>Asks what is running to stop; what does not stop within <see cref="StopGrace" /> is left behind (see <see cref="RunAsync" />).</summary>
    public void Stop()
    {
        if (_running is not { } running) return;

        (running as ScriptContextBase)?.Cancel();
        var abandon = _abandon;
        _ = Task.Delay(StopGrace).ContinueWith(_ =>
                                               {
                                                   if (ReferenceEquals(_running, running)) abandon?.TrySetResult();
                                               }, TaskScheduler.Default);
    }

    /// <summary>Forgets every language's state: the next run starts afresh.</summary>
    public void Restart()
    {
        Stop();
        List<IScriptContext> contexts;
        lock (_contexts)
        {
            contexts = [.. _contexts.Values];
            _contexts.Clear();
        }

        foreach (var context in contexts)
            try
            {
                (context as IDisposable)?.Dispose();
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "A notebook's script context did not close cleanly");
            }
    }

    public void Dispose()
    {
        _disposed = true;
        Restart();
    }
}

/// <summary>
///     <c>expr.*</c> as the last line of code: asks what <c>expr</c> is made of (its members, with the values of its properties) instead
///     of its value. A type's name (<c>System.DateTime.*</c>, <c>[datetime].*</c>) asks for the type's static members.
/// </summary>
/// <param name="Code">The code to run instead: the expression's value is its last output.</param>
/// <param name="Expression">The expression, as written.</param>
/// <param name="Static">Whether the value is a type whose static members are asked for.</param>
/// <param name="Prefix">The code before the query's line (what is checked as code: the query itself is not).</param>
public sealed record MemberQuery(string Code, string Expression, bool Static, string Prefix = "")
{
    private static readonly System.Text.RegularExpressions.Regex Ending = new(@"^(?<expr>.*\S)\s*\.\s*\*\s*;?\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The query in <paramref name="code" />, if its last line is one (in C#, F# or PowerShell); null otherwise.</summary>
    public static MemberQuery? Parse(string code, string language, IScriptAssist? assist = null)
    {
        if (language is not ("csharp" or "fsharp" or "powershell")) return null;

        string trimmed = code.TrimEnd();
        int    lineStart = trimmed.LastIndexOf('\n') + 1;
        var    match = Ending.Match(trimmed[lineStart..]);
        if (!match.Success) return null;

        string before = trimmed[..lineStart];
        string expr   = match.Groups["expr"].Value.Trim();
        if (expr.Length == 0 || expr.StartsWith("//") || expr.StartsWith('#')) return null;

        switch (language)
        {
            case "powershell":
                // [type] is a type; anything else goes out as one object (an array too, not each of its items)
                bool type = expr.StartsWith('[') && expr.EndsWith(']');
                return new MemberQuery(before + (type ? expr : $",({expr})"), expr, type, before);

            case "csharp" when assist?.IsTypeName(expr) == true:
                return new MemberQuery(before + $"typeof({expr})", expr, true, before);

            default:
                return new MemberQuery(before + expr, expr, false, before);
        }
    }
}

/// <summary>Turns what code output into <see cref="CellOutput" />s: tables for tables and lists of objects, text for the rest.</summary>
public static class OutputFormatter
{
    private const int MaxColumns = 24;

    /// <summary>The message of a warning or an error object (an exception's message, a PowerShell record's text).</summary>
    public static string Message(object o) => o switch
                                              {
                                                  OperationCanceledException => "Stopped",
                                                  Exception ex               => $"{ex.GetType().Name}: {ex.Message}",
                                                  _                          => o.ToString() ?? string.Empty
                                              };

    /// <summary>
    ///     The outputs of the values one run made: a run of objects of one (non-scalar) type is one table; each other value is one
    ///     output of its own.
    /// </summary>
    public static IEnumerable<CellOutput> Format(IReadOnlyList<object> values)
    {
        int i = 0;
        while (i < values.Count)
        {
            var value = values[i];
            if (!IsScalar(value) && value is not ITabularDataSource && value is not IEnumerable && value is not System.Data.DataTable)
            {
                var type = KeyOf(value);
                int end  = i + 1;
                while (end < values.Count && KeyOf(values[end]) == type) end++;
                if (end - i > 1)
                {
                    yield return Objects(values.Skip(i).Take(end - i).ToList());
                    i = end;
                    continue;
                }
            }

            yield return Format(value);
            i++;
        }
    }

    /// <summary>The output of one value.</summary>
    public static CellOutput Format(object? value)
    {
        switch (value)
        {
            case null:
                return new CellOutput(OutputKind.Value, "null");
            case ITabularDataSource table:
                var rows = table.GetRows().Take(CellOutput.MaxRows + 1).ToList();
                return Table(table.ColumnNames, rows);
            case System.Data.DataTable data:
                return Table(data.Columns.Cast<System.Data.DataColumn>().Select(c => c.ColumnName).ToList(),
                             data.Rows.Cast<System.Data.DataRow>().Take(CellOutput.MaxRows + 1)
                                 .Select(r => (IReadOnlyList<string>)r.ItemArray.Select(Cell).ToList()).ToList());
            case string text:
                return new CellOutput(OutputKind.Value, text);
            case IDictionary dictionary:
                // its own enumerator: a generic dictionary's plain one hands out KeyValuePairs, not DictionaryEntries
                var entries = new List<IReadOnlyList<string>>();
                for (var e = dictionary.GetEnumerator(); e.MoveNext() && entries.Count <= CellOutput.MaxRows;)
                    entries.Add([Cell(e.Key), Cell(e.Value)]);
                return Table(["Key", "Value"], entries);
            case IEnumerable items when !IsScalar(value):
                var list = items.Cast<object?>().Take(CellOutput.MaxRows + 1).ToList();
                if (list.All(o => o is null || IsScalar(o)))
                    return Table(["Value"], list.Select(o => (IReadOnlyList<string>)[Cell(o)]).ToList());
                return Objects(list.Where(o => o is not null).Cast<object>().ToList());
        }

        if (IsScalar(value)) return new CellOutput(OutputKind.Value, Cell(value));

        // an object that says nothing for itself is shown by its properties
        string said = value.ToString() ?? string.Empty;
        var    props = Properties(value).ToList();
        if (props.Count > 0 && (said.Length == 0 || said == value.GetType().ToString()))
            return Table(["Property", "Value"], props.Select(p => (IReadOnlyList<string>)[p.Name, Cell(p.Value)]).ToList());

        return new CellOutput(OutputKind.Value, said);
    }

    private static readonly HashSet<string> ObjectNoise = ["Equals", "GetHashCode", "GetType", "ReferenceEquals", "MemberwiseClone", "Finalize", "Deconstruct", "<Clone>$"];

    /// <summary>
    ///     What <paramref name="value" /> is made of (<c>expr.*</c>): its properties and fields with their values, then its methods (one row
    ///     per name, with the first overload's signature and how many more there are), then its events. With <paramref name="isStatic" />,
    ///     <paramref name="value" /> is a type and its static members are shown. A PowerShell object shows its own members.
    /// </summary>
    public static CellOutput Members(object? value, bool isStatic = false)
    {
        if (value is null) return new CellOutput(OutputKind.Value, "null has no members");

        var rows = new List<IReadOnlyList<string>>();
        string title;

        if (!isStatic && value is System.Management.Automation.PSObject { BaseObject: System.Management.Automation.PSCustomObject } custom)
        {
            title = "PSCustomObject";
            foreach (var p in custom.Properties) rows.Add(["Property", p.Name, Short(p.TypeNameOfValue), Truncate(SafeValue(() => p.Value))]);
            foreach (var m in custom.Methods.Where(m => !ObjectNoise.Contains(m.Name))) rows.Add(["Method", m.Name, Truncate(m.OverloadDefinitions.FirstOrDefault() ?? ""), ""]);
        }
        else
        {
            if (value is System.Management.Automation.PSObject ps) value = ps.BaseObject;
            var type  = isStatic && value is Type t ? t : value.GetType();
            var flags = BindingFlags.Public | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
            object? target = isStatic ? null : value;
            title = TypeName(type);

            foreach (var p in type.GetProperties(flags).Where(p => p.GetIndexParameters().Length == 0).OrderBy(p => p.Name))
                rows.Add(["Property", p.Name, TypeName(p.PropertyType), p.CanRead ? Truncate(SafeValue(() => p.GetValue(target))) : "(write only)"]);
            foreach (var f in type.GetFields(flags).Where(f => !f.IsSpecialName && !f.Name.Contains('<')).OrderBy(f => f.Name))
                rows.Add([f.IsLiteral ? "Constant" : "Field", f.Name, TypeName(f.FieldType), Truncate(SafeValue(() => f.GetValue(target)))]);

            foreach (var group in type.GetMethods(flags)
                                      .Where(m => !m.IsSpecialName && !ObjectNoise.Contains(m.Name) && m.DeclaringType != typeof(object))
                                      .GroupBy(m => m.Name)
                                      .OrderBy(g => g.Key))
            {
                var first = group.OrderBy(m => m.GetParameters().Length).First();
                int more  = group.Count() - 1;
                rows.Add(["Method", group.Key, TypeName(first.ReturnType), Signature(first) + (more > 0 ? $"  (+{more})" : "")]);
            }

            foreach (var e in type.GetEvents(flags).OrderBy(e => e.Name))
                rows.Add(["Event", e.Name, TypeName(e.EventHandlerType ?? typeof(Delegate)), ""]);
        }

        int properties = rows.Count(r => r[0] is "Property" or "Field" or "Constant"), methods = rows.Count(r => r[0] == "Method");
        string summary = $"{title}{(isStatic ? " (static)" : "")}: {properties} propert{(properties == 1 ? "y" : "ies")} and fields, {methods} method{(methods == 1 ? "" : "s")}";
        var output = Table(["Kind", "Name", "Type", "Value"], rows);
        return output with { Text = summary + "\n" + output.Text };
    }

    private static string SafeValue(Func<object?> read)
    {
        try
        {
            return Cell(read());
        }
        catch (Exception ex)
        {
            return "(" + (ex is TargetInvocationException { InnerException: { } inner } ? inner : ex).GetType().Name + ")";
        }
    }

    private static string Truncate(string text) => text.Length <= 80 ? text.Replace('\n', ' ').Replace('\r', ' ') : text[..79].Replace('\n', ' ').Replace('\r', ' ') + "…";

    private static string Short(string typeName) => typeName.StartsWith("System.", StringComparison.Ordinal) && typeName.IndexOf('.', 7) < 0 ? typeName[7..] : typeName;

    /// <summary>A method as <c>AddDays(double value) → DateTime</c>.</summary>
    private static string Signature(MethodInfo m) =>
        $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => TypeName(p.ParameterType) + " " + p.Name))}) → {TypeName(m.ReturnType)}";

    /// <summary>A type as C# writes it: <c>int</c>, <c>List&lt;string&gt;</c>, <c>DateTime?</c>.</summary>
    public static string TypeName(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } underlying) return TypeName(underlying) + "?";
        if (type.IsArray) return TypeName(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        if (type.IsByRef) return TypeName(type.GetElementType()!);
        if (Aliases.TryGetValue(type, out var alias)) return alias;
        if (!type.IsGenericType) return type.Name;

        string name = type.Name;
        int tick = name.IndexOf('`');
        if (tick >= 0) name = name[..tick];
        return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>";
    }

    private static readonly Dictionary<Type, string> Aliases = new()
                                                               {
                                                                   [typeof(int)] = "int", [typeof(long)] = "long", [typeof(short)] = "short", [typeof(byte)] = "byte",
                                                                   [typeof(uint)] = "uint", [typeof(ulong)] = "ulong", [typeof(ushort)] = "ushort", [typeof(sbyte)] = "sbyte",
                                                                   [typeof(double)] = "double", [typeof(float)] = "float", [typeof(decimal)] = "decimal", [typeof(bool)] = "bool",
                                                                   [typeof(char)] = "char", [typeof(string)] = "string", [typeof(object)] = "object", [typeof(void)] = "void"
                                                               };

    /// <summary>Objects as a table: a column for each property of the first (PowerShell objects: their own properties).</summary>
    private static CellOutput Objects(IReadOnlyList<object> objects)
    {
        var columns = objects.Count == 0 ? [] : Properties(objects[0]).Select(p => p.Name).Take(MaxColumns).ToList();
        if (columns.Count == 0) return Table(["Value"], objects.Select(o => (IReadOnlyList<string>)[Cell(o)]).ToList());

        var rows = objects.Take(CellOutput.MaxRows + 1)
                          .Select(o =>
                          {
                              var values = Properties(o).ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
                              return (IReadOnlyList<string>)columns.Select(c => Cell(values.GetValueOrDefault(c))).ToList();
                          })
                          .ToList();
        return Table(columns, rows);
    }

    private static CellOutput Table(IReadOnlyList<string> columns, List<IReadOnlyList<string>> rows)
    {
        bool more = rows.Count > CellOutput.MaxRows;
        if (more) rows.RemoveAt(rows.Count - 1);
        string summary = more ? $"(the first {CellOutput.MaxRows:N0} rows)" : $"({rows.Count:N0} row{(rows.Count == 1 ? "" : "s")})";
        return new CellOutput(OutputKind.Table, Text(columns, rows) + summary, columns, rows);
    }

    /// <summary>A table as plain text (what Jupyter shows of it): a header and up to 20 rows.</summary>
    private static string Text(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var lines = new List<string> { string.Join(" | ", columns) };
        lines.AddRange(rows.Take(20).Select(r => string.Join(" | ", r)));
        if (rows.Count > 20) lines.Add("...");
        return string.Join("\n", lines) + "\n";
    }

    private static string KeyOf(object o) => o is System.Management.Automation.PSObject ps
                                                 ? "ps:" + string.Join(",", ps.Properties.Select(p => p.Name))
                                                 : o.GetType().FullName ?? o.GetType().Name;

    private static bool IsScalar(object? o) => o is null || o is string || o is char || o is bool || o is DateTime || o is DateTimeOffset || o is TimeSpan ||
                                               o is Guid || o is decimal || o is Uri || o is Enum || o.GetType().IsPrimitive ||
                                               o is System.Management.Automation.PSObject { BaseObject: not System.Management.Automation.PSCustomObject } ps2 && IsScalar(ps2.BaseObject);

    private static IEnumerable<(string Name, object? Value)> Properties(object o)
    {
        if (o is System.Management.Automation.PSObject ps)
        {
            foreach (var p in ps.Properties.Where(p => p.IsGettable).Take(MaxColumns))
            {
                object? v;
                try
                {
                    v = p.Value;
                }
                catch (Exception ex)
                {
                    v = "(" + ex.GetType().Name + ")";
                }

                yield return (p.Name, v);
            }

            yield break;
        }

        foreach (var p in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.GetIndexParameters().Length == 0).Take(MaxColumns))
        {
            object? v;
            try
            {
                v = p.GetValue(o);
            }
            catch (Exception ex)
            {
                v = "(" + (ex.InnerException ?? ex).GetType().Name + ")";
            }

            yield return (p.Name, v);
        }
    }

    /// <summary>A value as one cell of text.</summary>
    public static string Cell(object? value) => value switch
                                                {
                                                    null                => string.Empty,
                                                    DBNull              => string.Empty,
                                                    string s            => s,
                                                    IFormattable f      => f.ToString(null, CultureInfo.CurrentCulture),
                                                    IEnumerable e and not System.Management.Automation.PSObject
                                                                        => "[" + string.Join(", ", e.Cast<object?>().Take(8).Select(Cell)) + "]",
                                                    _                   => value.ToString() ?? string.Empty
                                                };
}
