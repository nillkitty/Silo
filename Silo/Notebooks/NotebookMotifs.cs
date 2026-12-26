using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;

namespace Silo.Notebooks;

/// <summary>
///     The paper a notebook is written on: its colour, its lines (stripes, rules or a grid), its margin, the ink code is written in and
///     the ink the responses are written in, and their fonts. A notebook keeps the key of its motif.
/// </summary>
/// <param name="Stripe">Every other line filled with this (a ledger); null for none.</param>
/// <param name="Rule">A line under every line of text (ruled paper); null for none.</param>
/// <param name="Grid">Squares of one line's height (graph paper, a blueprint); null for none.</param>
/// <param name="Margin">The margin line between the gutter and the text; null for none.</param>
/// <param name="Ink">The colour code and text are written in.</param>
/// <param name="Response">The colour responses are written in.</param>
/// <param name="ResponseFont">The hand responses are written in (a list of fallbacks).</param>
public sealed record NotebookMotif(string Key, string Name, string Description, Color Paper, Color? Stripe, Color? Rule, Color? Grid, Color? Margin,
                                   bool MarginDashed, bool MarginDouble, Color Ink, Color Response, Color Muted, Color Error, string ResponseFont, bool Dark)
{
    public static readonly NotebookMotif Ledger = new("ledger", "Night Ledger", "Black and charcoal stripes, a dashed margin, responses in pink",
                                                      C("#161616"), C("#050505"), null, null, C("#E8E8E8"), true, false,
                                                      C("#F2F2F2"), C("#FF8AF0"), C("#8C8C8C"), C("#FF7070"), "Comic Code, Comic Mono, Comic Sans MS, Ink Free", true);

    public static readonly NotebookMotif Ruled = new("ruled", "Ruled Paper", "Cream paper with blue rules and a red margin, answered in blue pen",
                                                     C("#FCFBF5"), null, C("#BCD4EC"), null, C("#E58A8C"), false, false,
                                                     C("#1F2933"), C("#2A4D9B"), C("#8C96A3"), C("#C62828"), "Ink Free, Segoe Print, Comic Sans MS", false);

    public static readonly NotebookMotif Legal = new("legal", "Legal Pad", "Yellow paper, blue rules, a double red margin",
                                                     C("#FFF6B3"), null, C("#A9C8E6"), null, C("#D9534F"), false, true,
                                                     C("#262626"), C("#183E8C"), C("#8A815A"), C("#B71C1C"), "Segoe Print, Ink Free, Comic Sans MS", false);

    public static readonly NotebookMotif GraphPaper = new("graph", "Graph Paper", "White squares, answered in green pencil",
                                                          C("#FFFFFF"), null, null, C("#D6E6F3"), C("#8FB3D9"), true, false,
                                                          C("#222222"), C("#0B6E4F"), C("#8A9AA8"), C("#C62828"), "Segoe Print, Ink Free, Comic Sans MS", false);

    public static readonly NotebookMotif Blueprint = new("blueprint", "Blueprint", "Blue paper with a white grid, answered in yellow",
                                                         C("#123E73"), null, null, C("#295C96"), C("#A7C7EE"), true, false,
                                                         C("#F4F8FF"), C("#FFE38A"), C("#9DB7D8"), C("#FF9A9A"), "Ink Free, Segoe Print, Comic Sans MS", true);

    public static readonly NotebookMotif GreenScreen = new("terminal", "Green Screen", "A phosphor terminal: green on black, answers typed out",
                                                           C("#0A0F0A"), C("#0D150D"), null, null, C("#2E6B2E"), false, false,
                                                           C("#B9F5B9"), C("#59FF59"), C("#4E7F4E"), C("#FF6E6E"), "Cascadia Mono, Consolas", true);

    /// <summary>The app's own colours, no lines: the look before motifs.</summary>
    public static readonly NotebookMotif Plain = new("plain", "Plain", "The app's own colours, no lines",
                                                     Colors.White, null, null, null, null, false, false,
                                                     Colors.Black, C("#2A4D9B"), Colors.Gray, C("#E5484D"), "Segoe UI", false);

    /// <summary>The motifs that come with Silo, as they come (see <see cref="PaperThemes" /> for them as the person tweaked them, and the person's own).</summary>
    public static IReadOnlyList<NotebookMotif> BuiltIn { get; } = [Ledger, Ruled, Legal, GraphPaper, Blueprint, GreenScreen, Plain];

    /// <summary>Every motif, in the order menus list them: the built-in ones as tweaked, then the person's own.</summary>
    public static IReadOnlyList<NotebookMotif> All => PaperThemes.All;

    /// <summary>The motif with the key; for none (or one deleted), the one that suits the app's theme (the ledger when dark, ruled paper when light).</summary>
    public static NotebookMotif Find(string? key)
    {
        var all = All;
        return all.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase)) ??
               all.First(m => m.Key == (Theming.AppTheme.Instance.IsEffectivelyDark ? Ledger.Key : Ruled.Key));
    }

    /// <summary>The motif with its colours worked out: <see cref="Plain" /> takes the theme's.</summary>
    public NotebookMotif Resolved()
    {
        if (Key != Plain.Key) return this;

        Color Theme(string key, Color fallback) => Application.Current?.TryFindResource(key) is SolidColorBrush b ? b.Color : fallback;
        bool dark = Theming.AppTheme.Instance.IsEffectivelyDark;
        return this with
               {
                   Paper    = Theme("Theme.Background", dark ? C("#1E1E1E") : Colors.White),
                   Ink      = Theme("Theme.Text", dark ? Colors.WhiteSmoke : Colors.Black),
                   Muted    = Theme("Theme.TextMuted", Colors.Gray),
                   Response = Theme("Theme.Accent", C("#2A4D9B")),
                   Dark     = dark
               };
    }

    public override string ToString() => Name;

    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}

/// <summary>How a notebook (or playground) is drawn: its motif, the height of one line, the fonts, and whether responses are written out.</summary>
public sealed class NotebookStyle
{
    public const double CodeSize = 13;

    /// <summary>The font code is written in when the notebook does not choose its own.</summary>
    public const string DefaultCodeFont = "Cascadia Mono, Consolas, Courier New";

    /// <param name="codeFont">The font the person writes in; null for <see cref="DefaultCodeFont" />.</param>
    /// <param name="responseFont">The font responses are written in; null for the motif's hand.</param>
    /// <param name="responseBold">Whether responses are written in bold.</param>
    public NotebookStyle(NotebookMotif motif, bool ghostwriter, string? codeFont = null, string? responseFont = null, bool responseBold = true)
    {
        ResponseWeight = responseBold ? FontWeights.Bold : FontWeights.Normal;
        Motif        = motif.Resolved();
        Ghostwriter  = ghostwriter;
        CodeFont     = new FontFamily(string.IsNullOrWhiteSpace(codeFont) ? DefaultCodeFont : codeFont + ", " + DefaultCodeFont);
        ResponseFont = new FontFamily(string.IsNullOrWhiteSpace(responseFont) ? Motif.ResponseFont : responseFont + ", " + Motif.ResponseFont);
        TextFont     = string.IsNullOrWhiteSpace(codeFont) ? SystemFonts.MessageFontFamily : CodeFont;
        LineHeight   = LineHeightOf(CodeFont, CodeSize);
    }

    /// <summary>The font Markdown text is shown in: the one the person chose to write in, else the system's.</summary>
    public FontFamily TextFont { get; }

    /// <summary>How heavy responses are written: bold, unless the notebook says otherwise.</summary>
    public FontWeight ResponseWeight { get; }

    /// <summary>The fonts installed, by name, for the font boxes.</summary>
    public static IReadOnlyList<string> InstalledFonts => _installed ??= Fonts.SystemFontFamilies.Select(f => f.Source).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    private static IReadOnlyList<string>? _installed;

    public NotebookMotif Motif        { get; }
    public bool          Ghostwriter  { get; }
    public FontFamily    CodeFont     { get; }
    public FontFamily    ResponseFont { get; }

    /// <summary>The height of one line of code: every line of paper, of text and of output is this tall, so the lines run on.</summary>
    public double LineHeight { get; }

    /// <summary>The response font's size: the hand is a little larger than the code, but fits the line.</summary>
    public double ResponseSize => Math.Min(CodeSize + 1.5, LineHeight * 0.8);

    /// <summary>Where the margin line is, from the left edge (the gutter is left of it).</summary>
    public double MarginX => 52;

    public Brush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static readonly Dictionary<(string, double), double> Heights = new();

    /// <summary>The height AvalonEdit gives a line in the font: measured once, on an editor of its own, so paper and editor agree to the pixel.</summary>
    private static double LineHeightOf(FontFamily font, double size)
    {
        lock (Heights)
        {
            if (Heights.TryGetValue((font.Source, size), out double known)) return known;

            double height;
            try
            {
                var probe = new TextEditor { FontFamily = font, FontSize = size, Text = "Xg", ShowLineNumbers = false };
                probe.Measure(new Size(400, 400));
                probe.Arrange(new Rect(0, 0, 400, 400));
                height = probe.TextArea.TextView.DefaultLineHeight;
            }
            catch (Exception)
            {
                height = 0;
            }

            if (height is <= 0 or double.NaN) height = Math.Ceiling(font.LineSpacing * size);
            Heights[(font.Source, size)] = height;
            return height;
        }
    }
}

/// <summary>
///     The paper under a notebook: its colour, its stripes, rules or grid every <see cref="NotebookStyle.LineHeight" />, and the margin
///     line, drawn as tall as what it holds. What it holds keeps to the lines (see <see cref="LineSnap" />).
/// </summary>
public sealed class PaperPanel : Decorator
{
    private NotebookStyle _style;

    public PaperPanel(NotebookStyle style)
    {
        _style = style;
        SizeChanged += (_, _) => InvalidateVisual();
    }

    public NotebookStyle Style
    {
        get => _style;
        set
        {
            _style = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var    motif = _style.Motif;
        double lh    = _style.LineHeight, w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(_style.Brush(motif.Paper), null, new Rect(0, 0, w, h));
        if (lh <= 1) return;

        if (motif.Stripe is { } stripe)
        {
            var brush = _style.Brush(stripe);
            for (double y = lh, i = 1; y < h; y += lh, i++)
                if ((int)i % 2 == 1)
                    dc.DrawRectangle(brush, null, new Rect(0, y, w, lh));
        }

        if (motif.Rule is { } rule)
        {
            var pen = Pen(rule, 1);
            for (double y = lh; y < h; y += lh) dc.DrawLine(pen, new Point(0, Snap(y)), new Point(w, Snap(y)));
        }

        if (motif.Grid is { } grid)
        {
            var pen = Pen(grid, 1);
            for (double y = lh; y < h; y += lh) dc.DrawLine(pen, new Point(0, Snap(y)), new Point(w, Snap(y)));
            for (double x = _style.MarginX; x < w; x += lh) dc.DrawLine(pen, new Point(Snap(x), 0), new Point(Snap(x), h));
            for (double x = _style.MarginX - lh; x > 0; x -= lh) dc.DrawLine(pen, new Point(Snap(x), 0), new Point(Snap(x), h));
        }

        if (motif.Margin is { } margin)
        {
            var pen = Pen(margin, motif.MarginDashed ? 1.5 : 1);
            if (motif.MarginDashed) pen = new Pen(pen.Brush, pen.Thickness) { DashStyle = new DashStyle([4, 3], 0) };
            double x = Snap(_style.MarginX - 8);
            dc.DrawLine(pen, new Point(x, 0), new Point(x, h));
            if (motif.MarginDouble) dc.DrawLine(pen, new Point(x - 3, 0), new Point(x - 3, h));
        }
    }

    private static double Snap(double v) => Math.Round(v) + 0.5;

    private static Pen Pen(Color color, double thickness)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}

/// <summary>Makes what it holds a whole number of lines tall, so what comes under it starts on a line of the paper.</summary>
public sealed class LineSnap : Decorator
{
    private readonly double _line;

    public LineSnap(UIElement child, double lineHeight)
    {
        Child = child;
        _line = Math.Max(1, lineHeight);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is null) return default;
        Child.Measure(constraint);
        var size = Child.DesiredSize;
        return size.Height <= 0.5 ? new Size(size.Width, 0) : new Size(size.Width, Math.Ceiling(size.Height / _line - 0.01) * _line);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        Child?.Arrange(new Rect(new Point(0, 0), new Size(arrangeSize.Width, Child.DesiredSize.Height)));
        return arrangeSize;
    }
}
