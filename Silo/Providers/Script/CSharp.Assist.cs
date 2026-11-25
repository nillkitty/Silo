using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Scripting;
using Silo.Ui.Panes;

namespace Silo.Providers.Script;

public partial class CSharp
{
    /// <summary>
    ///     The C# context's help with code (<see cref="IScriptAssist" />), from Roslyn: the code is compiled (never run) as the next
    ///     submission after what already ran, so a variable an earlier run declared is known, and the semantic model answers what a name
    ///     is, what can follow a dot, and which overloads a call can take.
    /// </summary>
    private sealed partial class CSharpContext : IScriptAssist
    {
        private static readonly SymbolDisplayFormat Short = SymbolDisplayFormat.MinimallyQualifiedFormat
                                                                               .WithMemberOptions(SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeType |
                                                                                                  SymbolDisplayMemberOptions.IncludeContainingType)
                                                                               .WithParameterOptions(SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName |
                                                                                                     SymbolDisplayParameterOptions.IncludeDefaultValue);

        private static readonly string[] Keywords =
        [
            "var", "new", "if", "else", "for", "foreach", "while", "do", "return", "true", "false", "null", "using", "class", "record", "struct",
            "interface", "enum", "static", "async", "await", "typeof", "nameof", "is", "as", "in", "out", "ref", "switch", "case", "default",
            "break", "continue", "try", "catch", "finally", "throw", "const", "readonly", "this", "from", "where", "select", "orderby", "group",
            "join", "let", "int", "long", "double", "decimal", "float", "bool", "string", "char", "byte", "object", "void", "dynamic"
        ];

        /// <summary>The declarations of the variables added but not declared yet (they are, before the next run).</summary>
        private string Declarations()
        {
            lock (_pending) return string.Join("\n", _pending.Select(p => $"var {p.Key} = ({TypeName(p.Value)})Vars[\"{p.Key}\"];"));
        }

        /// <summary>
        ///     The code as the next submission (not run): after what ran, with the variables not declared yet declared before it.
        ///     <c>Shift</c> is how far the code was moved by them.
        /// </summary>
        private (Compilation Compilation, SyntaxTree Tree, int Shift) Draft(string code, CancellationToken cancel)
        {
            string prelude = Declarations();
            if (prelude.Length > 0) prelude += "\n";

            var state  = _state;
            var script = state is null ? CSharpScript.Create(prelude + code, BaseOptions, typeof(ScriptHost)) : state.Script.ContinueWith(prelude + code);
            var compilation = script.GetCompilation();
            cancel.ThrowIfCancellationRequested();
            return (compilation, compilation.SyntaxTrees.Last(), prelude.Length);
        }

        public CompletionSet Complete(string code, int position, CancellationToken cancel = default)
        {
            try
            {
                int start = ScriptAssistText.WordStart(code, position);
                var (compilation, tree, shift) = Draft(code, cancel);
                var model = compilation.GetSemanticModel(tree);
                var root  = tree.GetRoot(cancel);
                int at    = start + shift;

                List<ISymbol> symbols;
                bool afterDot = start > 0 && code[start - 1] == '.';
                if (afterDot)
                {
                    var dot = root.FindToken(at - 1);
                    var left = dot.Parent switch
                               {
                                   MemberAccessExpressionSyntax member => member.Expression,
                                   QualifiedNameSyntax qualified       => qualified.Left,
                                   MemberBindingExpressionSyntax       => dot.Parent.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression,
                                   _                                   => null
                               };
                    if (left is null) return CompletionSet.None;
                    symbols = MembersOf(model, left, at).ToList();
                }
                else
                {
                    symbols = model.LookupSymbols(at).ToList();
                }

                var entries = symbols.Where(Shown)
                                     .GroupBy(s => s.Name, StringComparer.Ordinal)
                                     .Select(g => new CompletionEntry(g.Key, KindOf(g.First()), Describe(g.ToList())))
                                     .ToList();
                if (!afterDot) entries.AddRange(Keywords.Where(k => entries.All(e => e.Text != k)).Select(k => new CompletionEntry(k, CompletionKind.Keyword)));

                return new CompletionSet(start, entries.OrderBy(e => e.Text, StringComparer.OrdinalIgnoreCase).ToList());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Serilog.Log.Debug(ex, "C# completion failed");
                return CompletionSet.None;
            }
        }

        /// <summary>What can follow <c>left.</c>: a value's members (and extension methods), or a type's static ones, or a namespace's types.</summary>
        private static IEnumerable<ISymbol> MembersOf(SemanticModel model, ExpressionSyntax left, int at)
        {
            var symbol = model.GetSymbolInfo(left).Symbol;
            if (symbol is INamespaceOrTypeSymbol container)
                return model.LookupSymbols(at, container).Where(s => s.IsStatic || s is INamespaceOrTypeSymbol || s.Kind == SymbolKind.Field && ((IFieldSymbol)s).IsConst);

            var type = model.GetTypeInfo(left).Type;
            if (type is null or IErrorTypeSymbol) return [];
            return model.LookupSymbols(at, type, includeReducedExtensionMethods: true).Where(s => !s.IsStatic || s is IMethodSymbol { MethodKind: MethodKind.ReducedExtension });
        }

        private static bool Shown(ISymbol s) =>
            !s.IsImplicitlyDeclared && s.CanBeReferencedByName && !s.Name.Contains('<') &&
            s is not IMethodSymbol { MethodKind: not (MethodKind.Ordinary or MethodKind.ReducedExtension or MethodKind.LocalFunction) };

        private static CompletionKind KindOf(ISymbol s) => s switch
                                                           {
                                                               ILocalSymbol or IParameterSymbol or IRangeVariableSymbol => CompletionKind.Variable,
                                                               IFieldSymbol { IsConst: true }                           => CompletionKind.Value,
                                                               IFieldSymbol f when f.ContainingType?.IsScriptClass == true => CompletionKind.Variable,
                                                               IFieldSymbol                                             => CompletionKind.Field,
                                                               IPropertySymbol                                          => CompletionKind.Property,
                                                               IMethodSymbol                                            => CompletionKind.Method,
                                                               IEventSymbol                                             => CompletionKind.Event,
                                                               INamespaceSymbol                                         => CompletionKind.Namespace,
                                                               ITypeSymbol                                              => CompletionKind.Type,
                                                               _                                                        => CompletionKind.Other
                                                           };

        private static string Describe(IReadOnlyList<ISymbol> group)
        {
            string first = Display(group[0]);
            return group.Count > 1 ? $"{first}  (+{group.Count - 1} overload{(group.Count == 2 ? "" : "s")})" : first;
        }

        private static string Display(ISymbol s) => s switch
                                                    {
                                                        ILocalSymbol l                         => $"(local) {l.Type.ToDisplayString(Short)} {l.Name}",
                                                        IFieldSymbol f when f.ContainingType?.IsScriptClass == true => $"(variable) {f.Type.ToDisplayString(Short)} {f.Name}",
                                                        IParameterSymbol p                     => $"(parameter) {p.Type.ToDisplayString(Short)} {p.Name}",
                                                        INamespaceSymbol n                     => "namespace " + n.ToDisplayString(),
                                                        ITypeSymbol t                          => $"{t.TypeKind.ToString().ToLowerInvariant()} {t.ToDisplayString()}",
                                                        _                                      => s.ToDisplayString(Short)
                                                    };

        public IReadOnlyList<ScriptIssue> Check(string code, CancellationToken cancel = default)
        {
            try
            {
                var (compilation, tree, shift) = Draft(code, cancel);
                return compilation.GetDiagnostics(cancel)
                                  .Where(d => d.Severity >= DiagnosticSeverity.Warning && d.Location.IsInSource && d.Location.SourceTree == tree)
                                  .Select(d => (d, span: d.Location.SourceSpan))
                                  .Where(x => x.span.Start >= shift)
                                  .Select(x => new ScriptIssue(x.d.Severity == DiagnosticSeverity.Error ? ProblemSeverity.Error : ProblemSeverity.Warning,
                                                               $"{x.d.Id}: {x.d.GetMessage()}", x.span.Start - shift, x.span.Length))
                                  .Take(100)
                                  .ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Serilog.Log.Debug(ex, "Checking C# failed");
                return [];
            }
        }

        public string? QuickInfo(string code, int position, CancellationToken cancel = default)
        {
            try
            {
                var (compilation, tree, shift) = Draft(code, cancel);
                var model = compilation.GetSemanticModel(tree);
                var token = tree.GetRoot(cancel).FindToken(Math.Max(shift, position + shift));
                if (token.Parent is not { } node) return null;

                var info   = model.GetSymbolInfo(node, cancel);
                var symbol = info.Symbol ?? model.GetDeclaredSymbol(node, cancel) ?? info.CandidateSymbols.FirstOrDefault();
                if (symbol is not null)
                {
                    string summary = Summary(symbol.GetDocumentationCommentXml(cancellationToken: cancel));
                    return Display(symbol) + (summary.Length > 0 ? "\n" + summary : string.Empty);
                }

                return node is ExpressionSyntax && model.GetTypeInfo(node, cancel).Type is { } type and not IErrorTypeSymbol ? type.ToDisplayString(Short) : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Serilog.Log.Debug(ex, "C# quick info failed");
                return null;
            }
        }

        private static string Summary(string? xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return string.Empty;
            var match = Regex.Match(xml, "<summary>(.*?)</summary>", RegexOptions.Singleline);
            return match.Success ? Regex.Replace(Regex.Replace(match.Groups[1].Value, "<see cref=\"\\w:([^\"]+)\"\\s*/>", "$1"), @"\s+", " ").Trim() : string.Empty;
        }

        public IReadOnlyList<string> Signatures(string code, int position, CancellationToken cancel = default)
        {
            try
            {
                var (compilation, tree, shift) = Draft(code, cancel);
                var model = compilation.GetSemanticModel(tree);
                int at    = position + shift;
                var token = tree.GetRoot(cancel).FindToken(Math.Max(shift, at - 1));
                var list = token.Parent?.AncestorsAndSelf().OfType<ArgumentListSyntax>()
                                .FirstOrDefault(a => a.OpenParenToken.Span.End <= at && (a.CloseParenToken.IsMissing || at <= a.CloseParenToken.SpanStart));
                IEnumerable<ISymbol> candidates = list?.Parent switch
                                                  {
                                                      InvocationExpressionSyntax call      => model.GetMemberGroup(call.Expression, cancel),
                                                      BaseObjectCreationExpressionSyntax made => (model.GetTypeInfo(made, cancel).Type as INamedTypeSymbol)?.InstanceConstructors ?? [],
                                                      _                                    => []
                                                  };
                return candidates.Select(s => s.ToDisplayString(Short)).Distinct().Take(12).ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Serilog.Log.Debug(ex, "C# signature help failed");
                return [];
            }
        }

        public bool IsTypeName(string expression)
        {
            try
            {
                var (asType, typeTree, _)   = Draft($"typeof({expression})", default);
                var (asValue, valueTree, _) = Draft(expression, default);
                return !asType.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error && d.Location.SourceTree == typeTree) &&
                       asValue.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error && d.Location.SourceTree == valueTree);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
