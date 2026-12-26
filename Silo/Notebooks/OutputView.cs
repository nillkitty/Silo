using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Silo.Notebooks;

/// <summary>
///     Where a cell's (or a playground's) responses are written: in the motif's hand and ink, each line one line of the paper, tables
///     as columns kept to the lines. With the ghostwriter on, a new response is written out as if by hand, a few letters at a time (a
///     table, a row at a time), one response after another; responses read back from a saved notebook are simply there.
/// </summary>
public sealed class OutputView : StackPanel
{
    /// <summary>The most rows of a table shown (all of them are kept, and copied).</summary>
    private const int ShownRows = 100;

    private readonly NotebookStyle          _style;
    private readonly Queue<Action<Action>>  _writing = new();
    private readonly List<CellOutput>       _shown   = [];
    private          bool                   _busy;
    private          int                    _generation;
    private          TextBlock?             _lastText;
    private          OutputKind?            _lastKind;

    public OutputView(NotebookStyle style)
    {
        _style = style;
        var copy = new MenuItem { Header = "_Copy Response" };
        copy.Click += (_, _) =>
                      {
                          try
                          {
                              Clipboard.SetText(string.Join("\n", _shown.Select(o => o.Text)));
                          }
                          catch (Exception ex)
                          {
                              App.Status("The response could not be copied: " + ex.Message);
                          }
                      };
        ContextMenu = new ContextMenu { Items = { copy } };
    }

    /// <summary>Whether anything is shown.</summary>
    public bool HasOutput => _shown.Count > 0;

    public void Clear()
    {
        _generation++;
        _writing.Clear();
        _busy = false;
        Children.Clear();
        _shown.Clear();
        _lastText = null;
        _lastKind = null;
    }

    /// <summary>Shows responses as they are (read back, not written now).</summary>
    public void AddRange(IEnumerable<CellOutput> outputs)
    {
        foreach (var output in outputs) Add(output, false);
    }

    /// <summary>Writes one more response (on the UI thread): by hand when the ghostwriter is on and <paramref name="write" />.</summary>
    public void Add(CellOutput output, bool write = true)
    {
        _shown.Add(output);
        bool animate = write && _style.Ghostwriter;

        // text of the same kind runs on in the block before it, as a console would
        if (output.Kind is OutputKind.Text or OutputKind.Warning or OutputKind.Error && _lastKind == output.Kind && _lastText is not null)
        {
            var block = _lastText;
            Enqueue(done => Write(block, block.Text + "\n" + output.Text, block.Text.Length + 1, animate, done));
            return;
        }

        if (output.Kind == OutputKind.Table && output.Columns is not null)
        {
            _lastText = null;
            _lastKind = null;
            var table = Table(output);
            Enqueue(done =>
                    {
                        Children.Add(table.Element);
                        Reveal(table.Rows, animate, done);
                    });
            return;
        }

        var text = Line(output.Kind);
        _lastText = text;
        _lastKind = output.Kind;
        Enqueue(done =>
                {
                    Children.Add(text);
                    Write(text, output.Text, 0, animate, done);
                });
    }

    // ---- one response after another --------------------------------------------------------------------------------

    private void Enqueue(Action<Action> write)
    {
        _writing.Enqueue(write);
        if (!_busy) Next();
    }

    private void Next()
    {
        if (_writing.Count == 0)
        {
            _busy = false;
            return;
        }

        _busy = true;
        int generation = _generation;
        _writing.Dequeue()(() =>
                           {
                               if (generation == _generation) Next();
                           });
    }

    /// <summary>Writes <paramref name="text" /> into <paramref name="block" /> from <paramref name="from" /> on, a few letters at a time (or at once).</summary>
    private void Write(TextBlock block, string text, int from, bool animate, Action done)
    {
        if (!animate || text.Length - from <= 1)
        {
            block.Text = text;
            done();
            return;
        }

        // about 90 letters a second, but never more than two seconds for one response; a hand does not keep a steady pace
        int    remaining = text.Length - from;
        double seconds   = Math.Clamp(remaining / 90.0, 0.15, 2.0);
        int    ticks     = Math.Max(1, (int)(seconds / 0.016));
        double perTick   = remaining / (double)ticks;
        var    random    = new Random(text.GetHashCode());
        double written   = from;
        int    generation = _generation;

        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
                      {
                          if (generation != _generation)
                          {
                              timer.Stop();
                              return;
                          }

                          written = Math.Min(text.Length, written + perTick * (0.4 + random.NextDouble() * 1.2));
                          bool finished = written >= text.Length - 0.5;
                          block.Text = finished ? text : text[..(int)written] + "▍";
                          if (!finished) return;

                          timer.Stop();
                          done();
                      };
        block.Text = text[..from] + "▍";
        timer.Start();
    }

    /// <summary>Shows the rows of a table one after another (or all at once).</summary>
    private void Reveal(IReadOnlyList<RowGroup> rows, bool animate, Action done)
    {
        if (!animate || rows.Count <= 1)
        {
            foreach (var row in rows) row.Show(true);
            done();
            return;
        }

        foreach (var row in rows) row.Show(false);
        int shown = 0, generation = _generation;
        double perTick = Math.Max(1, rows.Count / (Math.Clamp(rows.Count * 0.03, 0.2, 1.5) / 0.016));
        double acc = 0;
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
                      {
                          if (generation != _generation)
                          {
                              timer.Stop();
                              return;
                          }

                          acc += perTick;
                          while (shown < rows.Count && shown < acc) rows[shown++].Show(true);
                          if (shown < rows.Count) return;

                          timer.Stop();
                          done();
                      };
        timer.Start();
    }

    // ---- what is written --------------------------------------------------------------------------------------------

    private Brush InkOf(OutputKind kind) => _style.Brush(kind switch
                                                         {
                                                             OutputKind.Error   => _style.Motif.Error,
                                                             OutputKind.Warning => Blend(_style.Motif.Response, Color.FromRgb(0xD9, 0x8C, 0x1A)),
                                                             _                  => _style.Motif.Response
                                                         });

    private static Color Blend(Color a, Color b) => Color.FromRgb((byte)((a.R + b.R * 2) / 3), (byte)((a.G + b.G * 2) / 3), (byte)((a.B + b.B * 2) / 3));

    private TextBlock Line(OutputKind kind)
    {
        var block = new TextBlock
                    {
                        FontFamily           = _style.ResponseFont,
                        FontSize             = _style.ResponseSize,
                        FontWeight           = _style.ResponseWeight,
                        Foreground           = InkOf(kind),
                        LineHeight           = _style.LineHeight,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                        TextWrapping         = TextWrapping.Wrap
                    };
        TextOptions.SetTextFormattingMode(block, TextFormattingMode.Ideal);
        return block;
    }

    /// <summary>A table as columns of text kept to the lines: the header in the muted ink, then the rows; the summary under it.</summary>
    private (FrameworkElement Element, IReadOnlyList<RowGroup> Rows) Table(CellOutput output)
    {
        var columns = output.Columns!;
        var data    = output.Rows ?? [];
        var grid    = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        for (int c = 0; c < columns.Count; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var rows = new List<RowGroup>();
        int shown = Math.Min(data.Count, ShownRows);
        for (int r = 0; r <= shown; r++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(_style.LineHeight) });

        TextBlock Cell(string text, int row, int column, bool header)
        {
            var cell = Line(OutputKind.Value);
            cell.Text         = text;
            cell.TextWrapping = TextWrapping.NoWrap;
            cell.TextTrimming = TextTrimming.CharacterEllipsis;
            cell.MaxWidth     = 360;
            cell.Margin       = new Thickness(0, 0, 18, 0);
            cell.ToolTip      = text.Length > 40 ? text : null;
            if (header)
            {
                cell.Foreground      = _style.Brush(_style.Motif.Muted);
                cell.TextDecorations = TextDecorations.Underline;
            }

            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell);
            return cell;
        }

        for (int c = 0; c < columns.Count; c++) Cell(columns[c], 0, c, true);
        for (int r = 0; r < shown; r++)
        {
            var cells = new List<UIElement>();
            for (int c = 0; c < columns.Count; c++) cells.Add(Cell(c < data[r].Count ? data[r][c] : string.Empty, r + 1, c, false));
            rows.Add(new RowGroup(cells));
        }

        var panel = new StackPanel();
        panel.Children.Add(grid);

        string summary = output.Text[(output.Text.LastIndexOf('\n') + 1)..];
        if (data.Count > shown) summary = $"… {data.Count - shown:N0} more rows {summary}";
        var caption = Line(OutputKind.Text);
        caption.Foreground = _style.Brush(_style.Motif.Muted);
        caption.Text       = summary;
        panel.Children.Add(caption);

        // the first line of the text (a members listing says what it lists) goes above the table
        int newline = output.Text.IndexOf('\n');
        if (newline > 0 && output.Text[..newline].Contains(':') && !output.Text[..newline].Contains('|'))
        {
            var title = Line(OutputKind.Value);
            title.Text = output.Text[..newline];
            panel.Children.Insert(0, title);
        }

        return (panel, rows);
    }

    /// <summary>The cells of one row, shown and hidden together.</summary>
    private sealed class RowGroup(IReadOnlyList<UIElement> cells)
    {
        public void Show(bool shown)
        {
            foreach (var cell in cells) cell.Visibility = shown ? Visibility.Visible : Visibility.Hidden;
        }
    }
}
