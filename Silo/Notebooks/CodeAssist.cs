using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using Silo.Providers.Script;
using Silo.TextEditing;

namespace Silo.Notebooks;

/// <summary>
///     Help while writing code in a notebook cell or a playground, from the language's script context (<see cref="IScriptAssist" />, the
///     same state the code runs in): a completion list after a dot, at the start of a word or on Ctrl+Space; the overloads of a call after
///     its <c>(</c> or a <c>,</c>; wavy lines under problems a moment after typing stops; and what a name is, or what is wrong, under the
///     mouse. Every question is answered off the UI thread; an answer that comes after the text moved on is dropped.
/// </summary>
public sealed class CodeAssist
{
    private readonly TextEditor                    _editor;
    private readonly Func<string?>                 _language;
    private readonly Func<string, IScriptAssist?>  _assistFor;
    private readonly DiagnosticRenderer            _problems = new();
    private readonly DispatcherTimer               _lint     = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly ToolTip                       _tip      = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse, MaxWidth = 640 };
    private          CompletionWindow?             _completion;
    private          InsightWindow?                _insight;
    private          CancellationTokenSource?      _pending;
    private          bool                          _attached = true;

    private CodeAssist(TextEditor editor, Func<string?> language, Func<string, IScriptAssist?> assistFor)
    {
        _editor    = editor;
        _language  = language;
        _assistFor = assistFor;

        editor.TextArea.TextView.BackgroundRenderers.Add(_problems);
        editor.TextArea.TextEntered += OnTextEntered;
        editor.TextArea.PreviewKeyDown += OnKeyDown;
        editor.TextChanged += (_, _) => Relint();
        editor.MouseHover += OnMouseHover;
        editor.MouseHoverStopped += (_, _) => _tip.IsOpen = false;
        _lint.Tick += (_, _) =>
                      {
                          _lint.Stop();
                          _ = LintAsync();
                      };
    }

    /// <summary>Gives <paramref name="editor" /> the help of the language <paramref name="language" /> names (asked each time: it can change).</summary>
    public static CodeAssist Attach(TextEditor editor, Func<string?> language, Func<string, IScriptAssist?> assistFor) => new(editor, language, assistFor);

    /// <summary>Stops helping (the editor is going away).</summary>
    public void Detach()
    {
        _attached = false;
        _lint.Stop();
        _pending?.Cancel();
        _completion?.Close();
        _insight?.Close();
        _tip.IsOpen = false;
    }

    /// <summary>Looks for problems again soon (the text, or what earlier runs defined, changed).</summary>
    public void Relint()
    {
        if (!_attached) return;
        _lint.Stop();
        _lint.Start();
    }

    /// <summary>Asks the language's assist on a pool thread; null when there is none.</summary>
    private Task<T?> Ask<T>(Func<IScriptAssist, CancellationToken, T> question) where T : class
    {
        _pending?.Cancel();
        var cancel = new CancellationTokenSource();
        _pending = cancel;
        string? language = _language();
        if (language is null) return Task.FromResult<T?>(null);

        return Task.Run(() =>
                        {
                            try
                            {
                                return _assistFor(language) is { } assist ? question(assist, cancel.Token) : null;
                            }
                            catch (OperationCanceledException)
                            {
                                return null;
                            }
                            catch (Exception ex)
                            {
                                Serilog.Log.Debug(ex, "Code assist failed");
                                return null;
                            }
                        }, cancel.Token);
    }

    // ---- completion -------------------------------------------------------------------------------------------------

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            _ = CompleteAsync(false);
        }
        else if (e.Key == Key.Escape)
        {
            _insight?.Close();
        }
    }

    private void OnTextEntered(object sender, TextCompositionEventArgs e)
    {
        if (!_attached || e.Text.Length != 1) return;

        char c = e.Text[0];
        int caret = _editor.CaretOffset;
        var doc = _editor.Document;
        bool wordStart = (char.IsLetter(c) || c is '_' or '$' or '-') && (caret < 2 || !IsWordChar(doc.GetCharAt(caret - 2)));

        if (c == '.' || wordStart && _completion is null) _ = CompleteAsync(true);
        else if (c is '(' or ',') _ = SignaturesAsync();
        else if (c == ')') _insight?.Close();
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '-' or '.';

    private async Task CompleteAsync(bool automatic)
    {
        string code = _editor.Text;
        int caret = _editor.CaretOffset;
        var set = await Ask((a, t) => a.Complete(code, caret, t));
        if (set is null || set.Entries.Count == 0 || !_attached) return;

        // the text moved on meanwhile: the list is for somewhere else
        if (_editor.Text.Length < caret || _editor.CaretOffset < set.Start || !_editor.Text.AsSpan(0, Math.Min(set.Start, _editor.Text.Length)).SequenceEqual(code.AsSpan(0, Math.Min(set.Start, code.Length))))
            return;

        _completion?.Close();
        var window = new CompletionWindow(_editor.TextArea)
                     {
                         StartOffset = Math.Min(set.Start, _editor.Document.TextLength),
                         EndOffset   = _editor.CaretOffset,
                         CloseWhenCaretAtBeginning = true,
                         MinWidth    = 260
                     };
        foreach (var entry in set.Entries.Take(1500)) window.CompletionList.CompletionData.Add(new Completion(entry));

        string typed = _editor.Document.GetText(window.StartOffset, window.EndOffset - window.StartOffset);
        window.CompletionList.SelectItem(typed);
        if (automatic && typed.Length > 0 && window.CompletionList.SelectedItem is null) return;

        window.Closed += (_, _) => _completion = null;
        _completion = window;
        window.Show();
    }

    /// <summary>An entry of the completion list: its kind as a small mark, its name, and what it is in the tooltip.</summary>
    private sealed class Completion(CompletionEntry entry) : ICompletionData
    {
        public ImageSource? Image   => null;
        public string       Text    => entry.Text;
        public object       Content => Line();
        public object?      Description => entry.Detail;
        public double       Priority => entry.Kind is CompletionKind.Variable or CompletionKind.Property or CompletionKind.Column ? 1 : 0;

        private FrameworkElement Line()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
                             {
                                 Text = Mark(entry.Kind), Width = 18, FontWeight = FontWeights.Bold, Foreground = MarkBrush(entry.Kind), TextAlignment = TextAlignment.Center,
                                 Margin = new Thickness(0, 0, 4, 0)
                             });
            row.Children.Add(new TextBlock { Text = entry.Text });
            return row;
        }

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
            textArea.Document.Replace(completionSegment, entry.Text);

        private static string Mark(CompletionKind kind) => kind switch
                                                           {
                                                               CompletionKind.Method or CompletionKind.Function => "ƒ",
                                                               CompletionKind.Property                          => "P",
                                                               CompletionKind.Field                             => "F",
                                                               CompletionKind.Variable                          => "v",
                                                               CompletionKind.Type                              => "T",
                                                               CompletionKind.Namespace                         => "{}",
                                                               CompletionKind.Event                             => "E",
                                                               CompletionKind.Keyword                           => "k",
                                                               CompletionKind.Command                           => ">",
                                                               CompletionKind.Parameter                         => "-",
                                                               CompletionKind.Table                             => "▦",
                                                               CompletionKind.Column                            => "c",
                                                               _                                                => "·"
                                                           };

        private static Brush MarkBrush(CompletionKind kind) => kind switch
                                                               {
                                                                   CompletionKind.Method or CompletionKind.Function or CompletionKind.Command => Brushes.MediumPurple,
                                                                   CompletionKind.Property or CompletionKind.Field or CompletionKind.Column   => Brushes.SteelBlue,
                                                                   CompletionKind.Variable or CompletionKind.Parameter                         => Brushes.SeaGreen,
                                                                   CompletionKind.Type or CompletionKind.Table                                 => Brushes.Teal,
                                                                   CompletionKind.Keyword                                                      => Brushes.RoyalBlue,
                                                                   _                                                                           => Brushes.Gray
                                                               };
    }

    // ---- the overloads of a call ------------------------------------------------------------------------------------

    private async Task SignaturesAsync()
    {
        string code = _editor.Text;
        int caret = _editor.CaretOffset;
        var signatures = await Ask((a, t) => a.Signatures(code, caret, t));
        if (signatures is not { Count: > 0 } || !_attached || _editor.CaretOffset != caret) return;

        _insight?.Close();
        var window = new InsightWindow(_editor.TextArea)
                     {
                         Content = new TextBlock { Text = string.Join("\n", signatures), FontFamily = _editor.FontFamily, FontSize = 12, Margin = new Thickness(4, 2, 4, 2) },
                         CloseAutomatically = true
                     };
        window.Closed += (_, _) => _insight = null;
        _insight = window;
        window.Show();
    }

    // ---- problems ---------------------------------------------------------------------------------------------------

    private async Task LintAsync()
    {
        string code = _editor.Text;
        if (string.IsNullOrWhiteSpace(code))
        {
            _problems.Clear(_editor.TextArea.TextView);
            return;
        }

        // a last line "expr.*" is the notebook's, not the language's: only what comes before it is checked
        string checkedCode = MemberQuery.Parse(code, _language() ?? string.Empty) is { } query ? query.Prefix : code;
        var issues = await Ask((a, t) => a.Check(checkedCode, t));
        if (!_attached || _editor.Text != code) return;
        if (issues is null)
        {
            _problems.Clear(_editor.TextArea.TextView);
            return;
        }

        var doc = _editor.Document;
        var diagnostics = issues.Where(i => i.Start <= doc.TextLength)
                                .Select(i =>
                                {
                                    var line = doc.GetLineByOffset(Math.Clamp(i.Start, 0, doc.TextLength));
                                    return new TextDiagnostic(i.Severity, i.Message, line.LineNumber, i.Start - line.Offset + 1, i.Length, _language() ?? "code");
                                });
        _problems.Set(doc, diagnostics, _editor.TextArea.TextView);
    }

    /// <summary>The problems shown now (for the cell's tooltip and tests).</summary>
    public IReadOnlyList<string> Problems => _problems.Markers.Select(m => m.Diagnostic.Message).ToList();

    // ---- what a name is ---------------------------------------------------------------------------------------------

    private async void OnMouseHover(object sender, MouseEventArgs e)
    {
        var position = _editor.GetPositionFromPoint(e.GetPosition(_editor));
        if (position is null) return;

        int offset = _editor.Document.GetOffset(position.Value.Location);
        var problems = _problems.At(offset).Select(m => m.Diagnostic.Message).ToList();
        if (problems.Count > 0)
        {
            Show(string.Join("\n", problems));
            return;
        }

        string code = _editor.Text;
        var info = await Ask((a, t) => a.QuickInfo(code, offset, t));
        if (info is not null && _attached && _editor.IsMouseOver) Show(info);
    }

    private void Show(string text)
    {
        _tip.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontFamily = _editor.FontFamily, FontSize = 12 };
        _tip.PlacementTarget = _editor;
        _tip.IsOpen = true;
    }
}
