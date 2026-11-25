using ICSharpCode.AvalonEdit.Highlighting;
using Silo.TextEditing;
using Silo.Theming;

namespace Silo.Notebooks;

/// <summary>The colouring of notebook and playground editors: a script language's own, and SQL and Markdown, which the text editor has not.</summary>
public static class NotebookHighlighting
{
    /// <summary>The colouring of a code cell in <paramref name="language" />.</summary>
    public static IHighlightingDefinition? For(NotebookLanguage? language) => For(language, AppTheme.Instance.IsEffectivelyDark);

    /// <summary>The colouring of a code cell in <paramref name="language" />, for a dark or a light page (a notebook's paper says which).</summary>
    public static IHighlightingDefinition? For(NotebookLanguage? language, bool dark)
    {
        if (language?.Editor is { } editor) return TextHighlighting.For(editor, dark);
        return language?.Id == "sql" ? TextHighlighting.ForXshd("SQL", SqlXshd, dark) : null;
    }

    /// <summary>The colouring of a Markdown cell.</summary>
    public static IHighlightingDefinition? Markdown => MarkdownFor(AppTheme.Instance.IsEffectivelyDark);

    public static IHighlightingDefinition? MarkdownFor(bool dark) => TextHighlighting.ForXshd("Markdown", MarkdownXshd, dark);

    private const string SqlXshd = """
          <Color name="String" foreground="$String$" />
          <Color name="Number" foreground="$Number$" />
          <Color name="Comment" foreground="$Comment$" fontStyle="italic" />
          <Color name="Keyword" foreground="$Keyword$" fontWeight="bold" />
          <Color name="Type" foreground="$Type$" />
          <Color name="Variable" foreground="$Variable$" />
          <RuleSet ignoreCase="true">
            <Span color="Comment" begin="--" />
            <Span color="Comment" multiline="true" begin="/\*" end="\*/" />
            <Span color="String"><Begin>'</Begin><End>'</End></Span>
            <Span color="Variable"><Begin>"</Begin><End>"</End></Span>
            <Keywords color="Keyword">
              <Word>select</Word><Word>from</Word><Word>where</Word><Word>group</Word><Word>by</Word><Word>order</Word><Word>having</Word>
              <Word>limit</Word><Word>offset</Word><Word>join</Word><Word>left</Word><Word>right</Word><Word>inner</Word><Word>outer</Word>
              <Word>full</Word><Word>cross</Word><Word>on</Word><Word>using</Word><Word>as</Word><Word>and</Word><Word>or</Word><Word>not</Word>
              <Word>in</Word><Word>is</Word><Word>null</Word><Word>like</Word><Word>ilike</Word><Word>between</Word><Word>case</Word>
              <Word>when</Word><Word>then</Word><Word>else</Word><Word>end</Word><Word>distinct</Word><Word>union</Word><Word>all</Word>
              <Word>except</Word><Word>intersect</Word><Word>with</Word><Word>recursive</Word><Word>insert</Word><Word>into</Word>
              <Word>values</Word><Word>update</Word><Word>set</Word><Word>delete</Word><Word>create</Word><Word>replace</Word>
              <Word>table</Word><Word>view</Word><Word>schema</Word><Word>drop</Word><Word>alter</Word><Word>attach</Word><Word>detach</Word>
              <Word>copy</Word><Word>to</Word><Word>describe</Word><Word>summarize</Word><Word>pivot</Word><Word>unpivot</Word>
              <Word>qualify</Word><Word>over</Word><Word>partition</Word><Word>window</Word><Word>asc</Word><Word>desc</Word>
              <Word>exists</Word><Word>if</Word><Word>temp</Word><Word>temporary</Word><Word>macro</Word><Word>install</Word><Word>load</Word>
              <Word>true</Word><Word>false</Word><Word>primary</Word><Word>key</Word><Word>references</Word><Word>default</Word>
            </Keywords>
            <Keywords color="Type">
              <Word>integer</Word><Word>int</Word><Word>bigint</Word><Word>smallint</Word><Word>tinyint</Word><Word>hugeint</Word>
              <Word>double</Word><Word>float</Word><Word>real</Word><Word>decimal</Word><Word>numeric</Word><Word>varchar</Word>
              <Word>text</Word><Word>boolean</Word><Word>date</Word><Word>time</Word><Word>timestamp</Word><Word>interval</Word>
              <Word>blob</Word><Word>uuid</Word><Word>json</Word><Word>struct</Word><Word>list</Word><Word>map</Word>
            </Keywords>
            <Rule color="Number">\b\d+(\.\d+)?([eE][+-]?\d+)?\b</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """;

    private const string MarkdownXshd = """
          <Color name="Heading" foreground="$Keyword$" fontWeight="bold" />
          <Color name="Emphasis" foreground="$Type$" fontStyle="italic" />
          <Color name="Strong" foreground="$Type$" fontWeight="bold" />
          <Color name="Code" foreground="$String$" />
          <Color name="Link" foreground="$Variable$" />
          <Color name="Marker" foreground="$Punctuation$" />
          <RuleSet>
            <Rule color="Heading">^\#{1,6}\s.*$</Rule>
            <Span color="Code" multiline="true"><Begin>^```</Begin><End>^```</End></Span>
            <Span color="Code"><Begin>`</Begin><End>`</End></Span>
            <Rule color="Strong">\*\*[^*\n]+\*\*|__[^_\n]+__</Rule>
            <Rule color="Emphasis">\*[^*\s][^*\n]*\*|(?&lt;!\w)_[^_\s][^_\n]*_(?!\w)</Rule>
            <Rule color="Link">!?\[[^\]\n]*\]\([^)\n]*\)</Rule>
            <Rule color="Marker">^\s*([-*+]|\d+\.)\s|^\s*&gt;</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """;
}
