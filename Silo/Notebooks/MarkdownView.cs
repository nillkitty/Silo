using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Markdown = Markdig.Markdown;
using MdBlock = Markdig.Syntax.Block;
using MdTableRow = Markdig.Extensions.Tables.TableRow;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdInline = Markdig.Syntax.Inlines.Inline;
using MdTable = Markdig.Extensions.Tables.Table;
using WpfBlock = System.Windows.Documents.Block;
using WpfInline = System.Windows.Documents.Inline;
using WpfList = System.Windows.Documents.List;
using WpfTable = System.Windows.Documents.Table;

namespace Silo.Notebooks;

/// <summary>
///     Markdown drawn as WPF text: headings, paragraphs, emphasis, code (inline and in blocks), lists (also task lists), quotes, rules,
///     links (opened in the browser) and pipe tables. Enough for a notebook's text cells; what it does not know is shown as its text.
/// </summary>
public static class MarkdownView
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseTaskLists().UseEmphasisExtras().UseAutoLinks().Build();

    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New");

    /// <summary>The attachments of the cell being drawn (<c>attachment:name</c> images find theirs here); set only while one is.</summary>
    [ThreadStatic] private static IReadOnlyDictionary<string, CellAttachment>? _attachments;

    /// <summary>A read-only view of <paramref name="markdown" />, as tall as its text (no scroll bar of its own).</summary>
    public static FrameworkElement Build(string markdown, IReadOnlyDictionary<string, CellAttachment>? attachments = null)
    {
        var document = new FlowDocument { PagePadding = new Thickness(0), FontFamily = SystemFonts.MessageFontFamily, FontSize = 13 };
        document.SetResourceReference(FlowDocument.ForegroundProperty, "Theme.Text");
        _attachments = attachments;
        try
        {
            foreach (var block in Render(Markdown.Parse(markdown, Pipeline))) document.Blocks.Add(block);
        }
        finally
        {
            _attachments = null;
        }

        var box = new RichTextBox
                  {
                      Document                    = document,
                      IsReadOnly                  = true,
                      IsDocumentEnabled           = true, // links can be clicked
                      BorderThickness             = new Thickness(0),
                      Background                  = Brushes.Transparent,
                      VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                      Padding                     = new Thickness(0)
                  };
        box.SetResourceReference(Control.ForegroundProperty, "Theme.Text");
        return box;
    }

    /// <summary>
    ///     <paramref name="markdown" /> on a notebook's paper: in its ink and font, each line of text one line of the paper (a heading two),
    ///     blocks a line apart, so the text sits on the lines.
    /// </summary>
    public static FrameworkElement Build(string markdown, NotebookStyle style, IReadOnlyDictionary<string, CellAttachment>? attachments = null)
    {
        var box = (RichTextBox)Build(markdown, attachments);
        var ink = style.Brush(style.Motif.Ink);
        box.Foreground = ink;
        var document = box.Document;
        document.Foreground = ink;
        document.FontFamily = style.TextFont;
        document.FontSize   = NotebookStyle.CodeSize;
        double lh = style.LineHeight;

        foreach (var paragraph in Paragraphs(document.Blocks))
        {
            bool heading = paragraph.FontSize > NotebookStyle.CodeSize + 0.5;
            paragraph.LineHeight           = heading && paragraph.FontSize > lh * 0.85 ? lh * 2 : lh;
            // a line with an image is as tall as the image (LineSnap keeps what follows on the lines)
            paragraph.LineStackingStrategy = HasImage(paragraph.Inlines) ? LineStackingStrategy.MaxHeight : LineStackingStrategy.BlockLineHeight;
            paragraph.Margin               = new Thickness(0);
            paragraph.Padding              = new Thickness(paragraph.Padding.Left, 0, paragraph.Padding.Right, 0);
            if (paragraph.Background is not null) paragraph.Background = style.Brush(Color.FromArgb(0x30, style.Motif.Ink.R, style.Motif.Ink.G, style.Motif.Ink.B));
        }

        foreach (var block in document.Blocks) block.Margin = new Thickness(block.Margin.Left, ReferenceEquals(block, document.Blocks.FirstBlock) ? 0 : lh, block.Margin.Right, 0); // a blank line between blocks
        return box;
    }

    private static IEnumerable<Paragraph> Paragraphs(IEnumerable<WpfBlock> blocks)
    {
        foreach (var block in blocks)
            switch (block)
            {
                case Paragraph p:
                    yield return p;
                    break;
                case Section s:
                    foreach (var p in Paragraphs(s.Blocks)) yield return p;
                    break;
                case WpfList list:
                    foreach (var p in list.ListItems.SelectMany(i => Paragraphs(i.Blocks))) yield return p;
                    break;
                case WpfTable table:
                    foreach (var p in table.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells).SelectMany(c => Paragraphs(c.Blocks))) yield return p;
                    break;
            }
    }

    private static IEnumerable<WpfBlock> Render(ContainerBlock container)
    {
        foreach (var block in container)
            if (Render(block) is { } rendered)
                yield return rendered;
    }

    private static WpfBlock? Render(MdBlock block)
    {
        switch (block)
        {
            case HeadingBlock heading:
                var h = Paragraph(heading.Inline);
                h.FontWeight = FontWeights.SemiBold;
                h.FontSize   = heading.Level switch { 1 => 22, 2 => 18, 3 => 15.5, _ => 14 };
                h.Margin     = new Thickness(0, heading.Level <= 2 ? 6 : 4, 0, 4);
                return h;

            case ParagraphBlock paragraph:
                return Paragraph(paragraph.Inline);

            case FencedCodeBlock or CodeBlock:
                var code = new Paragraph(new Run(((LeafBlock)block).Lines.ToString().TrimEnd()))
                           {
                               FontFamily = Mono, FontSize = 12, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 4, 0, 6)
                           };
                code.SetResourceReference(TextElement.BackgroundProperty, "Theme.BackgroundAlt");
                return code;

            case QuoteBlock quote:
                var section = new Section { Margin = new Thickness(0, 4, 0, 6), Padding = new Thickness(10, 0, 0, 0), BorderThickness = new Thickness(3, 0, 0, 0) };
                section.SetResourceReference(WpfBlock.BorderBrushProperty, "Theme.BorderStrong");
                section.SetResourceReference(TextElement.ForegroundProperty, "Theme.TextMuted");
                foreach (var b in Render(quote)) section.Blocks.Add(b);
                return section;

            case ListBlock list:
                var wpfList = new WpfList
                              {
                                  MarkerStyle = list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                                  Margin      = new Thickness(0, 2, 0, 6),
                                  Padding     = new Thickness(22, 0, 0, 0)
                              };
                if (list.IsOrdered && int.TryParse(list.OrderedStart, out int start)) wpfList.StartIndex = start;
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    var listItem = new ListItem();
                    foreach (var b in Render(item))
                    {
                        b.Margin = new Thickness(0, 1, 0, 1);
                        listItem.Blocks.Add(b);
                    }

                    wpfList.ListItems.Add(listItem);
                }

                return wpfList;

            case ThematicBreakBlock:
                var rule = new Paragraph { Margin = new Thickness(0, 6, 0, 6), BorderThickness = new Thickness(0, 1, 0, 0), FontSize = 1 };
                rule.SetResourceReference(WpfBlock.BorderBrushProperty, "Theme.Border");
                return rule;

            case MdTable table:
                return Table(table);

            case LeafBlock leaf when leaf.Inline is not null:
                return Paragraph(leaf.Inline);

            case LeafBlock leaf:
                return new Paragraph(new Run(leaf.Lines.ToString()));

            case ContainerBlock other:
                var wrapper = new Section();
                foreach (var b in Render(other)) wrapper.Blocks.Add(b);
                return wrapper;

            default:
                return null;
        }
    }

    private static WpfTable Table(MdTable table)
    {
        var result = new WpfTable { CellSpacing = 0, Margin = new Thickness(0, 4, 0, 8), BorderThickness = new Thickness(1, 1, 0, 0) };
        result.SetResourceReference(WpfBlock.BorderBrushProperty, "Theme.Border");
        int columns = table.ColumnDefinitions.Count;
        for (int i = 0; i < columns; i++) result.Columns.Add(new TableColumn());

        var group = new TableRowGroup();
        foreach (var row in table.OfType<MdTableRow>())
        {
            var wpfRow = new System.Windows.Documents.TableRow();
            if (row.IsHeader) wpfRow.FontWeight = FontWeights.SemiBold;
            foreach (var cell in row.OfType<MdTableCell>())
            {
                var wpfCell = new System.Windows.Documents.TableCell { Padding = new Thickness(6, 2, 6, 2), BorderThickness = new Thickness(0, 0, 1, 1) };
                wpfCell.SetResourceReference(System.Windows.Documents.TableCell.BorderBrushProperty, "Theme.Border");
                foreach (var b in Render(cell))
                {
                    b.Margin = new Thickness(0);
                    wpfCell.Blocks.Add(b);
                }

                wpfRow.Cells.Add(wpfCell);
            }

            group.Rows.Add(wpfRow);
        }

        result.RowGroups.Add(group);
        return result;
    }

    private static Paragraph Paragraph(ContainerInline? inlines)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0, 2, 0, 6) };
        if (inlines is not null)
            foreach (var inline in Inlines(inlines))
                paragraph.Inlines.Add(inline);
        return paragraph;
    }

    private static IEnumerable<WpfInline> Inlines(ContainerInline container)
    {
        foreach (var inline in container)
            if (Inline(inline) is { } rendered)
                yield return rendered;
    }

    private static WpfInline? Inline(MdInline inline)
    {
        switch (inline)
        {
            case LiteralInline literal:
                return new Run(literal.Content.ToString());

            case CodeInline code:
                var run = new Run(code.Content) { FontFamily = Mono, FontSize = 12 };
                run.SetResourceReference(TextElement.BackgroundProperty, "Theme.BackgroundAlt");
                return run;

            case EmphasisInline emphasis:
                var span = new Span();
                foreach (var child in Inlines(emphasis)) span.Inlines.Add(child);
                if (emphasis.DelimiterChar == '~') span.TextDecorations = TextDecorations.Strikethrough;
                else if (emphasis.DelimiterCount >= 2) span.FontWeight = FontWeights.Bold;
                else span.FontStyle = FontStyles.Italic;
                return span;

            case LinkInline { IsImage: true } image:
                return Image(image.Url) is { } source
                           ? new InlineUIContainer(new Image { Source = source, Stretch = Stretch.Uniform, MaxWidth = source.IsDownloading ? double.PositiveInfinity : source.Width, MaxHeight = 480, ToolTip = image.Title })
                             {
                                 BaselineAlignment = BaselineAlignment.Bottom
                             }
                           : new Run("[" + (image.Title ?? image.Url) + "]");

            case LinkInline link:
                var hyperlink = new Hyperlink();
                foreach (var child in Inlines(link)) hyperlink.Inlines.Add(child);
                if (hyperlink.Inlines.Count == 0) hyperlink.Inlines.Add(new Run(link.Url));
                Link(hyperlink, link.Url);
                return hyperlink;

            case AutolinkInline auto:
                var autolink = new Hyperlink(new Run(auto.Url));
                Link(autolink, auto.IsEmail ? "mailto:" + auto.Url : auto.Url);
                return autolink;

            case LineBreakInline lineBreak:
                return lineBreak.IsHard ? new LineBreak() : new Run(" ");

            case Markdig.Extensions.TaskLists.TaskList task:
                return new Run(task.Checked ? "☑ " : "☐ ");

            case HtmlInline html:
                return new Run(html.Tag);

            case ContainerInline other:
                var wrapper = new Span();
                foreach (var child in Inlines(other)) wrapper.Inlines.Add(child);
                return wrapper;

            default:
                return null;
        }
    }

    private static bool HasImage(InlineCollection inlines) =>
        inlines.Any(i => i is InlineUIContainer || i is Span span && HasImage(span.Inlines));

    /// <summary>The picture an image's URL names: a cell's attachment, a <c>data:</c> URL, a file or a web address; null for none that loads.</summary>
    private static System.Windows.Media.Imaging.BitmapSource? Image(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        try
        {
            if (url.StartsWith("attachment:", StringComparison.OrdinalIgnoreCase))
                return _attachments?.TryGetValue(Uri.UnescapeDataString(url["attachment:".Length..]), out var attachment) == true ? Decode(attachment.Data) : null;

            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && url.IndexOf(";base64,", StringComparison.OrdinalIgnoreCase) is var comma and > 0)
                return Decode(Convert.FromBase64String(url[(comma + 8)..]));

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "file")) return null;
            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource   = uri;
            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            return bitmap;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static System.Windows.Media.Imaging.BitmapSource Decode(byte[] data)
    {
        var bitmap = new System.Windows.Media.Imaging.BitmapImage();
        bitmap.BeginInit();
        bitmap.StreamSource = new System.IO.MemoryStream(data);
        bitmap.CacheOption  = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static void Link(Hyperlink hyperlink, string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "mailto")) return;

        hyperlink.NavigateUri    =  uri;
        hyperlink.ToolTip        =  uri.ToString();
        hyperlink.RequestNavigate += (_, e) =>
                                     {
                                         try
                                         {
                                             Process.Start(new ProcessStartInfo(e.Uri.ToString()) { UseShellExecute = true });
                                         }
                                         catch (Exception ex)
                                         {
                                             App.Status("The link could not be opened: " + ex.Message);
                                         }

                                         e.Handled = true;
                                     };
    }
}
