using FSharp.Compiler.CodeAnalysis;
using FSharp.Compiler.Diagnostics;
using FSharp.Compiler.EditorServices;
using Microsoft.FSharp.Core;
using Silo.Ui.Panes;

namespace Silo.Providers.Script;

public partial class FSharp
{
    /// <summary>
    ///     The F# context's help with code (<see cref="IScriptAssist" />): the interactive session checks the code as its next interaction
    ///     (so what earlier runs defined is known) for its problems and for what can follow at a place. The session does one thing at a time:
    ///     while a script runs, the assist answers nothing.
    /// </summary>
    private sealed partial class FSharpContext : IScriptAssist
    {
        private readonly object _check = new();

        /// <summary>The session's check of the code; null while it is busy.</summary>
        private (FSharpParseFileResults Parse, FSharpCheckFileResults Check)? Checked(string code)
        {
            if (IsRunning || !Monitor.TryEnter(_check, 150)) return null;
            try
            {
                var (parse, check, _) = _session.ParseAndCheckInteraction(code, null);
                return (parse, check);
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Checking F# failed");
                return null;
            }
            finally
            {
                Monitor.Exit(_check);
            }
        }

        public CompletionSet Complete(string code, int position, CancellationToken cancel = default)
        {
            position = Math.Clamp(position, 0, code.Length);
            if (Checked(code) is not var (parse, check)) return CompletionSet.None;

            try
            {
                var (line, column, lineText) = Where(code, position);
                var partial = QuickParse.GetPartialLongNameEx(lineText, column - 1);
                var list = check.GetDeclarationListInfo(FSharpOption<FSharpParseFileResults>.Some(parse), line, lineText, partial, null, null, null);
                var entries = list.Items.Select(i => new CompletionEntry(i.NameInCode, KindOf(i.Glyph), i.FullName)).DistinctBy(e => e.Text).ToList();
                return new CompletionSet(ScriptAssistText.WordStart(code, position), entries);
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "F# completion failed");
                return CompletionSet.None;
            }
        }

        private static CompletionKind KindOf(FSharpGlyph glyph) =>
            glyph.IsMethod || glyph.IsExtensionMethod ? CompletionKind.Method :
            glyph.IsProperty ? CompletionKind.Property :
            glyph.IsField ? CompletionKind.Field :
            glyph.IsVariable ? CompletionKind.Variable :
            glyph.IsEvent ? CompletionKind.Event :
            glyph.IsNameSpace || glyph.IsModule ? CompletionKind.Namespace :
            glyph.IsClass || glyph.IsStruct || glyph.IsInterface || glyph.IsUnion || glyph.IsEnum || glyph.IsType || glyph.IsTypedef
                ? CompletionKind.Type
                : CompletionKind.Other;

        public IReadOnlyList<ScriptIssue> Check(string code, CancellationToken cancel = default)
        {
            if (Checked(code) is not var (_, check)) return [];

            var starts = LineStarts(code);
            int Offset(int line, int column) => Math.Clamp(starts[Math.Clamp(line - 1, 0, starts.Count - 1)] + column, 0, code.Length);

            return check.Diagnostics
                        .Where(d => d.Severity.IsError || d.Severity.IsWarning)
                        .Select(d =>
                        {
                            int from = Offset(d.StartLine, d.StartColumn), to = Offset(d.EndLine, d.EndColumn);
                            return new ScriptIssue(d.Severity.IsError ? ProblemSeverity.Error : ProblemSeverity.Warning, $"FS{d.ErrorNumberText.TrimStart('F', 'S')}: {d.Message}", from,
                                                   Math.Max(0, to - from));
                        })
                        .Take(100)
                        .ToList();
        }

        private static List<int> LineStarts(string code)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < code.Length; i++)
                if (code[i] == '\n')
                    starts.Add(i + 1);
            return starts;
        }

        /// <summary>The line (1-based), the column (0-based) and the text of the line at <paramref name="position" />.</summary>
        private static (int Line, int Column, string Text) Where(string code, int position)
        {
            var starts = LineStarts(code);
            int line   = starts.FindLastIndex(s => s <= position);
            int start  = starts[line];
            int end    = code.IndexOf('\n', start);
            string text = (end < 0 ? code[start..] : code[start..end]).TrimEnd('\r');
            return (line + 1, position - start, text);
        }
    }
}
