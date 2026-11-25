using Silo.Ui.Panes;

namespace Silo.Providers.Script;

/// <summary>What a completion offers.</summary>
public enum CompletionKind
{
    Keyword,
    Variable,
    Field,
    Property,
    Method,
    Event,
    Type,
    Namespace,
    Function,
    Command,
    Parameter,
    Table,
    Column,
    Value,
    Other
}

/// <summary>One thing that can be typed here: what is inserted, what it is, and a line on it (a signature, a type).</summary>
public sealed record CompletionEntry(string Text, CompletionKind Kind, string? Detail = null);

/// <summary>The completions at a place, and where the word they replace starts.</summary>
public sealed record CompletionSet(int Start, IReadOnlyList<CompletionEntry> Entries)
{
    public static readonly CompletionSet None = new(0, []);
}

/// <summary>A problem in code that was not run: its stretch (offsets into the code) and what is wrong.</summary>
public sealed record ScriptIssue(ProblemSeverity Severity, string Message, int Start, int Length);

/// <summary>
///     Help with code before it runs, from a script context that knows what earlier runs made (a variable a notebook cell declared is
///     completed in the next): completions, problems, what a name is, the overloads being called. Each call is answered from the code
///     handed to it; none runs it. Calls may come from any thread, also while the context runs a script: an answer that would have to
///     wait comes back empty.
/// </summary>
public interface IScriptAssist
{
    /// <summary>What can be typed at <paramref name="position" />.</summary>
    CompletionSet Complete(string code, int position, CancellationToken cancel = default);

    /// <summary>The problems in the code (syntax, and what can be told without running it).</summary>
    IReadOnlyList<ScriptIssue> Check(string code, CancellationToken cancel = default);

    /// <summary>What the name at <paramref name="position" /> is (a signature, a type); null when nothing is known.</summary>
    string? QuickInfo(string code, int position, CancellationToken cancel = default) => null;

    /// <summary>The overloads of the call <paramref name="position" /> is in the arguments of; empty when it is in none.</summary>
    IReadOnlyList<string> Signatures(string code, int position, CancellationToken cancel = default) => [];

    /// <summary>Whether <paramref name="expression" /> names a type rather than a value (<c>System.DateTime</c>), for <c>expr.*</c>.</summary>
    bool IsTypeName(string expression) => false;
}

/// <summary>Bits the assists share.</summary>
internal static class ScriptAssistText
{
    /// <summary>The start of the word that ends at <paramref name="position" /> (letters, digits, <c>_</c>, and <paramref name="extra" />).</summary>
    public static int WordStart(string code, int position, string extra = "")
    {
        int start = Math.Clamp(position, 0, code.Length);
        while (start > 0 && (char.IsLetterOrDigit(code[start - 1]) || code[start - 1] == '_' || extra.Contains(code[start - 1]))) start--;
        return start;
    }
}
