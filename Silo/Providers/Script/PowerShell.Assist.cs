using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using Silo.Ui.Panes;

namespace Silo.Providers.Script;

public partial class PowerShell
{
    /// <summary>
    ///     The PowerShell context's help with code (<see cref="IScriptAssist" />): PowerShell's own tab completion in the context's runspace
    ///     (commands, parameters, the variables earlier runs made, members after a dot, paths), its parser's errors, and what a command or a
    ///     variable is. While a script runs, the runspace is its, and completion waits for the next chance.
    /// </summary>
    private sealed partial class PowerShellContext : IScriptAssist
    {
        /// <summary>Takes the runspace for the assist if nothing has it now (a run, another question); null when it is busy.</summary>
        private IDisposable? TakeRunspace()
        {
            if (IsRunning || !_use.Wait(0)) return null;
            if (_runspace.RunspaceAvailability == RunspaceAvailability.Available) return new Release(_use);

            _use.Release();
            return null;
        }

        private sealed class Release(SemaphoreSlim held) : IDisposable
        {
            private int _done;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _done, 1) == 0) held.Release();
            }
        }

        public CompletionSet Complete(string code, int position, CancellationToken cancel = default)
        {
            using var hold = TakeRunspace();
            if (hold is null) return CompletionSet.None;

            try
            {
                using var ps = System.Management.Automation.PowerShell.Create(_runspace);
                var result = CommandCompletion.CompleteInput(code, Math.Clamp(position, 0, code.Length), null, ps);
                var entries = result.CompletionMatches
                                    .Select(m => new CompletionEntry(m.CompletionText, KindOf(m.ResultType), m.ToolTip.Trim() == m.CompletionText ? null : m.ToolTip.Trim()))
                                    .DistinctBy(e => e.Text)
                                    .ToList();
                return new CompletionSet(result.ReplacementIndex, entries);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Serilog.Log.Debug(ex, "PowerShell completion failed");
                return CompletionSet.None;
            }
        }

        private static CompletionKind KindOf(CompletionResultType type) => type switch
                                                                           {
                                                                               CompletionResultType.Command            => CompletionKind.Command,
                                                                               CompletionResultType.ParameterName      => CompletionKind.Parameter,
                                                                               CompletionResultType.ParameterValue     => CompletionKind.Value,
                                                                               CompletionResultType.Variable           => CompletionKind.Variable,
                                                                               CompletionResultType.Property           => CompletionKind.Property,
                                                                               CompletionResultType.Method             => CompletionKind.Method,
                                                                               CompletionResultType.Type               => CompletionKind.Type,
                                                                               CompletionResultType.Namespace          => CompletionKind.Namespace,
                                                                               CompletionResultType.Keyword            => CompletionKind.Keyword,
                                                                               CompletionResultType.ProviderItem or CompletionResultType.ProviderContainer => CompletionKind.Value,
                                                                               _                                       => CompletionKind.Other
                                                                           };

        public IReadOnlyList<ScriptIssue> Check(string code, CancellationToken cancel = default)
        {
            Parser.ParseInput(code, out _, out var errors);
            return errors.Select(e => new ScriptIssue(ProblemSeverity.Error, e.Message, e.Extent.StartOffset, Math.Max(0, e.Extent.EndOffset - e.Extent.StartOffset)))
                         .Take(100)
                         .ToList();
        }

        public string? QuickInfo(string code, int position, CancellationToken cancel = default)
        {
            Parser.ParseInput(code, out var tokens, out _);
            var token = tokens.FirstOrDefault(t => t.Extent.StartOffset <= position && position <= t.Extent.EndOffset && t.Kind != TokenKind.EndOfInput);
            if (token is null) return null;
            using var hold = TakeRunspace();
            if (hold is null) return null;

            try
            {
                using var ps = System.Management.Automation.PowerShell.Create(_runspace);
                switch (token)
                {
                    case VariableToken variable:
                        var value = _runspace.SessionStateProxy.PSVariable.GetValue(variable.Name);
                        if (value is null) return $"${variable.Name}: not set";
                        object inner = value is PSObject pso ? pso.BaseObject : value;
                        return $"${variable.Name}: [{inner.GetType().FullName}] {Truncate(value.ToString())}";

                    case StringToken when (token.TokenFlags & TokenFlags.CommandName) != 0:
                    case { Kind: TokenKind.Generic or TokenKind.Identifier } when (token.TokenFlags & TokenFlags.CommandName) != 0:
                        ps.AddCommand("Get-Command").AddParameter("Name", token.Text).AddParameter("Syntax").AddParameter("ErrorAction", "SilentlyContinue");
                        var syntax = ps.Invoke().Select(o => o?.ToString()).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                        return syntax is null ? null : Truncate(syntax.Trim(), 600);

                    default:
                        return null;
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "PowerShell quick info failed");
                return null;
            }
        }

        private static string Truncate(string? text, int max = 200) => text is null ? string.Empty : text.Length <= max ? text : text[..max] + "…";
    }
}
