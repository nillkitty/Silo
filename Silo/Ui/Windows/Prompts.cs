using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Silo.Ui.Windows;

/// <summary>An entry of <see cref="Prompts.Choose" />: the value, what is shown, and a line about it.</summary>
public sealed record PromptChoice(string Value, string? Text = null, string? Detail = null)
{
    public string Shown => Text ?? Value;
}

/// <summary>
///     Purpose-made modal prompts, one for each kind of answer, in place of a bare text box: a number with its range and
///     up/down keys, a choice from a filtered list, a size, a colour, a name checked against the names already used, and
///     text checked as it is typed (with a preview). OK stays disabled while the answer is not valid, and the reason is
///     shown under the field rather than in a message box afterwards. <see cref="PromptDialog.Ask" /> is left for renames.
/// </summary>
public static class Prompts
{
    // ---- text ------------------------------------------------------------------------------------------------------

    /// <summary>
    ///     Asks for text, checked as it is typed. Returns null when cancelled.
    /// </summary>
    /// <param name="validate">Returns why the text cannot be used, or null when it can.</param>
    /// <param name="hint">A line of examples under the field.</param>
    /// <param name="preview">Turns the text into what it will give, shown live under the field.</param>
    /// <param name="suggestions">Values offered in a drop-down (the text can still be typed).</param>
    /// <param name="multiline">A box of several lines (Enter makes a new line; Ctrl+Enter is OK).</param>
    /// <param name="allowEmpty">Whether an empty answer is accepted (it is returned as an empty string).</param>
    public static string? Text(string title, string label, string initial = "", Func<string, string?>? validate = null, string? hint = null,
                               string ok = "OK", Func<string, string?>? preview = null, IEnumerable<string>? suggestions = null,
                               bool multiline = false, bool allowEmpty = false)
    {
        var dialog = new PromptWindow(title, label, ok);

        Control   input;
        Func<string> read;
        var list = suggestions?.Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (list is { Count: > 0 } && !multiline)
        {
            var combo = new ComboBox { IsEditable = true, IsTextSearchEnabled = true, MinWidth = 380, Text = initial };
            foreach (string s in list) combo.Items.Add(s);
            combo.Text = initial;
            input      = combo;
            read       = () => combo.Text ?? string.Empty;
            combo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => dialog.Revalidate()));
            combo.SelectionChanged += (_, _) => dialog.Dispatcher.BeginInvoke(new Action(dialog.Revalidate));
            dialog.Loaded += (_, _) =>
                             {
                                 combo.Focus();
                                 if (combo.Template.FindName("PART_EditableTextBox", combo) is TextBox t) t.SelectAll();
                             };
        }
        else
        {
            var box = new TextBox { Text = initial, MinWidth = 380 };
            if (multiline)
            {
                box.AcceptsReturn               = true;
                box.TextWrapping                = TextWrapping.Wrap;
                box.Height                      = 110;
                box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                box.PreviewKeyDown += (_, e) =>
                                      {
                                          if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
                                          {
                                              e.Handled = true;
                                              dialog.Accept();
                                          }
                                      };
            }

            input = box;
            read  = () => box.Text;
            box.TextChanged += (_, _) => dialog.Revalidate();
            dialog.Loaded += (_, _) =>
                             {
                                 box.Focus();
                                 box.SelectAll();
                             };
        }

        dialog.AddField(input);
        if (hint is not null) dialog.AddHint(hint);
        var shown = preview is null ? null : dialog.AddPreview();

        dialog.Validate = () =>
                          {
                              string text = read();
                              if (shown is not null)
                              {
                                  string? p = null;
                                  try
                                  {
                                      p = string.IsNullOrEmpty(text) ? null : preview!(text);
                                  }
                                  catch
                                  {
                                      /* a preview that cannot be made is simply not shown */
                                  }

                                  shown.Text       = p ?? string.Empty;
                                  shown.Visibility = string.IsNullOrEmpty(p) ? Visibility.Collapsed : Visibility.Visible;
                              }

                              if (!allowEmpty && string.IsNullOrWhiteSpace(text)) return string.Empty; // not valid, nothing to say
                              return validate?.Invoke(multiline ? text : text.Trim());
                          };

        if (!dialog.Run()) return null;
        string answer = read();
        return multiline ? answer : answer.Trim();
    }

    /// <summary>
    ///     Asks for the name of something new: the suggestion is selected, and a name already in
    ///     <paramref name="taken" /> (any case) is refused as it is typed.
    /// </summary>
    /// <param name="what">What is being named, for the messages (<c>diagram</c>).</param>
    /// <param name="where">Where it goes, shown under the field (<c>In New Silo</c>); null for nothing.</param>
    /// <param name="validate">More checks: why a name cannot be used, or null.</param>
    public static string? Name(string title, string what, string suggestion, IEnumerable<string>? taken = null, string ok = "Create",
                               string? where = null, Func<string, string?>? validate = null)
    {
        var used = new HashSet<string>(taken ?? [], StringComparer.CurrentCultureIgnoreCase);
        return Text(title, $"Name of the new {what}:", Unique(suggestion, used),
                    n => used.Contains(n) ? $"There is already a {what} called \"{n}\"." : validate?.Invoke(n),
                    where, ok);
    }

    /// <summary><paramref name="name" />, or "name 2", "name 3"... the first not in <paramref name="used" />.</summary>
    public static string Unique(string name, ICollection<string> used)
    {
        if (!used.Contains(name)) return name;
        for (var i = 2;; i++)
            if (!used.Contains($"{name} {i}"))
                return $"{name} {i}";
    }

    // ---- numbers ---------------------------------------------------------------------------------------------------

    /// <summary>Asks for a whole number from <paramref name="min" /> to <paramref name="max" />: a spin box (arrow keys, wheel). Null when cancelled.</summary>
    public static int? Number(string title, string label, int value, int min, int max, string ok = "OK", string? hint = null)
    {
        var dialog = new PromptWindow(title, label, ok);
        var spin   = new SpinBox(value, min, max);
        dialog.AddField(spin);
        dialog.AddHint(hint ?? $"From {min:N0} to {max:N0}.");
        spin.Changed    += (_, _) => dialog.Revalidate();
        dialog.Validate =  () => spin.Value is null ? $"Type a whole number from {min:N0} to {max:N0}." : null;
        dialog.Loaded   += (_, _) => spin.FocusText();
        return dialog.Run() ? spin.Value : null;
    }

    /// <summary>Asks for a width and a height (with common sizes, and a lock that keeps the proportions). Null when cancelled.</summary>
    public static (int Width, int Height)? Size(string title, string label, int width, int height, int max = 16384, string ok = "OK")
    {
        var dialog = new PromptWindow(title, label, ok);
        var w      = new SpinBox(width, 1, max) { Width  = 110 };
        var h      = new SpinBox(height, 1, max) { Width = 110 };
        var keep   = new CheckBox { Content = "Keep proportions", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        double ratio  = height == 0 ? 1 : (double)width / height;
        bool   moving = false;

        w.Changed += (_, _) =>
                     {
                         if (!moving && keep.IsChecked == true && w.Value is { } v)
                         {
                             moving  = true;
                             h.Value = Math.Clamp((int)Math.Round(v / ratio), 1, max);
                             moving  = false;
                         }

                         dialog.Revalidate();
                     };
        h.Changed += (_, _) =>
                     {
                         if (!moving && keep.IsChecked == true && h.Value is { } v)
                         {
                             moving  = true;
                             w.Value = Math.Clamp((int)Math.Round(v * ratio), 1, max);
                             moving  = false;
                         }

                         dialog.Revalidate();
                     };
        keep.Checked += (_, _) =>
                        {
                            if (w.Value is { } a && h.Value is > 0 and var b) ratio = (double)a / b;
                        };

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(w);
        row.Children.Add(new TextBlock { Text = "×", Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(h);
        row.Children.Add(new TextBlock { Text = "pixels", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(keep);
        dialog.AddField(row);

        var presets = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var (pw, ph) in new[] { (16, 16), (32, 32), (64, 64), (256, 256), (640, 480), (800, 600), (1280, 720), (1920, 1080) })
        {
            var b = new Button { Content = $"{pw}×{ph}", Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 4, 4) };
            b.Click += (_, _) =>
                       {
                           moving  = true;
                           w.Value = pw;
                           h.Value = ph;
                           moving  = false;
                           ratio   = (double)pw / ph;
                           dialog.Revalidate();
                       };
            presets.Children.Add(b);
        }

        dialog.AddField(presets);
        dialog.Validate =  () => w.Value is null || h.Value is null ? $"Width and height are whole numbers from 1 to {max:N0}." : null;
        dialog.Loaded   += (_, _) => w.FocusText();
        return dialog.Run() && w.Value is { } rw && h.Value is { } rh ? (rw, rh) : null;
    }

    // ---- choices ---------------------------------------------------------------------------------------------------

    /// <summary>
    ///     Asks to choose one of <paramref name="choices" /> from a list filtered by what is typed (double-click or Enter
    ///     picks). With <paramref name="allowCustom" /> what is typed can be used even when it is not listed. Null when
    ///     cancelled.
    /// </summary>
    public static string? Choose(string title, string label, IEnumerable<PromptChoice> choices, string? current = null, bool allowCustom = false,
                                 string ok = "OK", string? hint = null, Func<string, string?>? validateCustom = null)
    {
        var all    = choices.ToList();
        var dialog = new PromptWindow(title, label, ok);
        var filter = new TextBox { MinWidth = 380, Margin = new Thickness(0, 0, 0, 6) };
        var list   = new ListBox { Height = 220, MinWidth = 380 };
        list.ItemTemplate = ChoiceTemplate();

        void Fill()
        {
            string f        = filter.Text.Trim();
            object? keep    = list.SelectedItem;
            list.Items.Clear();
            foreach (var c in all)
                if (f.Length == 0 || c.Shown.Contains(f, StringComparison.CurrentCultureIgnoreCase) ||
                    c.Value.Contains(f, StringComparison.CurrentCultureIgnoreCase) || (c.Detail?.Contains(f, StringComparison.CurrentCultureIgnoreCase) ?? false))
                    list.Items.Add(c);

            if (keep is not null && list.Items.Contains(keep)) list.SelectedItem = keep;
            else if (list.Items.Count > 0 && !allowCustom) list.SelectedIndex = 0;
            else if (list.Items.Count > 0 && f.Length > 0) list.SelectedItem = list.Items.OfType<PromptChoice>().FirstOrDefault(c => c.Value.Equals(f, StringComparison.CurrentCultureIgnoreCase) || c.Shown.Equals(f, StringComparison.CurrentCultureIgnoreCase));
        }

        string? Answer()
        {
            if (list.SelectedItem is PromptChoice c) return c.Value;
            string typed = filter.Text.Trim();
            return allowCustom && typed.Length > 0 ? typed : null;
        }

        filter.TextChanged += (_, _) =>
                              {
                                  Fill();
                                  dialog.Revalidate();
                              };
        filter.PreviewKeyDown += (_, e) =>
                                 {
                                     if (e.Key is Key.Down or Key.Up && list.Items.Count > 0)
                                     {
                                         int i = list.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                                         list.SelectedIndex = Math.Clamp(i, 0, list.Items.Count - 1);
                                         list.ScrollIntoView(list.SelectedItem);
                                         e.Handled = true;
                                     }
                                 };
        list.SelectionChanged += (_, _) => dialog.Revalidate();
        list.MouseDoubleClick += (_, _) =>
                                 {
                                     if (list.SelectedItem is not null) dialog.Accept();
                                 };

        dialog.AddField(Labelled(allowCustom ? "Filter, or type your own:" : "Filter:", filter));
        dialog.AddField(list);
        if (hint is not null) dialog.AddHint(hint);

        Fill();
        if (current is not null)
        {
            var match = all.FirstOrDefault(c => c.Value.Equals(current, StringComparison.CurrentCultureIgnoreCase));
            if (match is not null)
            {
                list.SelectedItem = match;
                list.ScrollIntoView(match);
            }
            else if (allowCustom)
            {
                filter.Text = current;
            }
        }

        dialog.Validate = () =>
                          {
                              if (Answer() is not { } a) return string.Empty;
                              return list.SelectedItem is null ? validateCustom?.Invoke(a) : null;
                          };
        dialog.Loaded += (_, _) =>
                         {
                             filter.Focus();
                             filter.SelectAll();
                         };
        return dialog.Run() ? Answer() : null;
    }

    /// <summary>Choices from plain strings.</summary>
    public static IEnumerable<PromptChoice> Of(IEnumerable<string> values) => values.Select(v => new PromptChoice(v));

    private static DataTemplate ChoiceTemplate()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        var name  = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(PromptChoice.Shown)));
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(PromptChoice.Detail)));
        detail.SetValue(TextBlock.FontSizeProperty, 11.0);
        detail.SetValue(UIElement.OpacityProperty, 0.7);
        detail.SetBinding(UIElement.VisibilityProperty,
                          new System.Windows.Data.Binding(nameof(PromptChoice.Detail)) { Converter = new NullToCollapsed() });
        panel.AppendChild(name);
        panel.AppendChild(detail);
        return new DataTemplate { VisualTree = panel };
    }

    private sealed class NullToCollapsed : System.Windows.Data.IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    // ---- colours ---------------------------------------------------------------------------------------------------

    /// <summary>Asks for a colour: swatches, hue/saturation/brightness sliders and a #RRGGBB box, with a preview. Null when cancelled.</summary>
    public static Color? Colour(string title, Color? current)
    {
        var dialog  = new PromptWindow(title, "Pick a colour, or type it as #RRGGBB:", "OK");
        var preview = new Border { Width = 64, Height = 40, BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray, Margin = new Thickness(0, 0, 12, 0) };
        var hex     = new TextBox { Width = 100, VerticalAlignment = VerticalAlignment.Center };
        var hue     = Slider(0, 360);
        var sat     = Slider(0, 100);
        var val     = Slider(0, 100);
        Color   color   = current ?? Color.FromRgb(0x5B, 0x8D, 0xEF);
        bool    syncing = false;

        void Show(Color c, bool fromHex = false)
        {
            color              = c;
            preview.Background = new SolidColorBrush(c);
            syncing            = true;
            if (!fromHex) hex.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            var (hh, ss, vv) = ToHsv(c);
            hue.Value = hh;
            sat.Value = ss * 100;
            val.Value = vv * 100;
            syncing   = false;
            dialog.Revalidate();
        }

        void FromSliders(object? s, RoutedPropertyChangedEventArgs<double> e)
        {
            if (syncing) return;
            var c = FromHsv(hue.Value, sat.Value / 100, val.Value / 100);
            syncing            = true;
            color              = c;
            preview.Background = new SolidColorBrush(c);
            hex.Text           = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            syncing            = false;
            dialog.Revalidate();
        }

        hue.ValueChanged += FromSliders;
        sat.ValueChanged += FromSliders;
        val.ValueChanged += FromSliders;
        hex.TextChanged += (_, _) =>
                           {
                               if (syncing) return;
                               if (ParseHex(hex.Text) is { } c) Show(c, true);
                               else dialog.Revalidate();
                           };

        var swatches = new WrapPanel { MaxWidth = 400, Margin = new Thickness(0, 0, 0, 8) };
        foreach (string s in new[]
                 {
                     "#000000", "#404040", "#808080", "#C0C0C0", "#FFFFFF", "#D9415A", "#F07A3A", "#F0A030", "#E8D44D", "#4CAF6A",
                     "#2E8B57", "#3BB3C3", "#5B8DEF", "#2F5BB7", "#8E6CD9", "#E0457B", "#8B5A2B", "#6B7B8C"
                 })
        {
            var c = ParseHex(s)!.Value;
            var b = new Button
                    {
                        Width = 22, Height = 22, Margin = new Thickness(0, 0, 4, 4), Background = new SolidColorBrush(c), ToolTip = s,
                        BorderBrush = Brushes.Gray
                    };
            b.Click += (_, _) => Show(c);
            swatches.Children.Add(b);
        }

        dialog.AddField(swatches);
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(preview);
        top.Children.Add(hex);
        dialog.AddField(top);
        dialog.AddField(Labelled("Hue", hue, 80));
        dialog.AddField(Labelled("Saturation", sat, 80));
        dialog.AddField(Labelled("Brightness", val, 80));

        dialog.Validate =  () => ParseHex(hex.Text) is null ? "Write the colour as #RRGGBB." : null;
        dialog.Loaded   += (_, _) => hex.Focus();
        Show(color);
        return dialog.Run() ? color : null;
    }

    /// <summary>#RRGGBB (or RRGGBB, or #RGB) as a colour; null when it is not one.</summary>
    public static Color? ParseHex(string? text)
    {
        string t = (text ?? string.Empty).Trim().TrimStart('#');
        if (t.Length == 3) t = string.Concat(t.Select(c => $"{c}{c}"));
        if (t.Length != 6 || !int.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out int rgb)) return null;
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    private static Slider Slider(double min, double max) => new() { Minimum = min, Maximum = max, Width = 300, VerticalAlignment = VerticalAlignment.Center };

    private static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }

    private static Color FromHsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = (h % 360) switch
                        {
                            < 60  => (c, x, 0.0),
                            < 120 => (x, c, 0.0),
                            < 180 => (0.0, c, x),
                            < 240 => (0.0, x, c),
                            < 300 => (x, 0.0, c),
                            _     => (c, 0.0, x)
                        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    // ---- shared pieces ---------------------------------------------------------------------------------------------

    private static FrameworkElement Labelled(string label, FrameworkElement control, double width = 0)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        if (width > 0) text.Width = width;
        DockPanel.SetDock(text, Dock.Left);
        row.Children.Add(text);
        row.Children.Add(control);
        return row;
    }

    /// <summary>A whole-number box with up/down buttons; arrow keys and the wheel step it, Page Up/Down by ten.</summary>
    private sealed class SpinBox : DockPanel
    {
        private readonly TextBox _text = new() { VerticalContentAlignment = VerticalAlignment.Center, MinWidth = 70 };
        private readonly int     _min, _max;

        public event EventHandler? Changed;

        /// <summary>The number typed, when it is one in range; setting it shows it.</summary>
        public int? Value
        {
            get => int.TryParse(_text.Text.Trim().Replace(",", string.Empty), out int n) && n >= _min && n <= _max ? n : null;
            set
            {
                _text.Text = value?.ToString() ?? string.Empty;
                _text.CaretIndex = _text.Text.Length;
            }
        }

        public void FocusText()
        {
            _text.Focus();
            _text.SelectAll();
        }

        private void Step(int by)
        {
            int current = Value ?? Math.Clamp(0, _min, _max);
            Value = Math.Clamp(current + by, _min, _max);
            _text.SelectAll();
        }

        public SpinBox(int value, int min, int max)
        {
            _min = min;
            _max = max;
            var buttons = new UniformGrid { Rows = 2, Width = 18 };
            var up      = new RepeatButton { Content = "▴", FontSize = 8, Padding = new Thickness(0) };
            var down    = new RepeatButton { Content = "▾", FontSize = 8, Padding = new Thickness(0) };
            up.Click   += (_, _) => Step(1);
            down.Click += (_, _) => Step(-1);
            buttons.Children.Add(up);
            buttons.Children.Add(down);
            SetDock(buttons, Dock.Right);
            Children.Add(buttons);
            Children.Add(_text);

            _text.Text = value.ToString();
            _text.TextChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
            _text.PreviewKeyDown += (_, e) =>
                                    {
                                        int by = e.Key switch { Key.Up => 1, Key.Down => -1, Key.PageUp => 10, Key.PageDown => -10, _ => 0 };
                                        if (by == 0) return;
                                        Step(by);
                                        e.Handled = true;
                                    };
            _text.PreviewMouseWheel += (_, e) =>
                                       {
                                           Step(e.Delta > 0 ? 1 : -1);
                                           e.Handled = true;
                                       };
            HorizontalAlignment = HorizontalAlignment.Left;
            MinWidth            = 120;
        }
    }
}

/// <summary>The window behind <see cref="Prompts" />: a label, the fields, a line for what is wrong, OK and Cancel.</summary>
internal sealed class PromptWindow : Window
{
    private readonly StackPanel _fields = new();
    private readonly TextBlock  _error  = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button     _ok;
    private          bool       _accepted;

    /// <summary>Why the answer cannot be used (an empty string: it cannot, with nothing to say), or null when it can.</summary>
    public Func<string?>? Validate { get; set; }

    public void AddField(UIElement element) => _fields.Children.Add(element);

    public void AddHint(string text)
    {
        var hint = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0), MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");
        _fields.Children.Add(hint);
    }

    public TextBlock AddPreview()
    {
        var preview = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 18, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed, MaxWidth = 460 };
        _fields.Children.Add(preview);
        return preview;
    }

    public void Revalidate()
    {
        string? why = Validate?.Invoke();
        _ok.IsEnabled     = why is null;
        _error.Text       = why ?? string.Empty;
        _error.Visibility = string.IsNullOrEmpty(why) ? Visibility.Collapsed : Visibility.Visible;
    }

    public void Accept()
    {
        Revalidate();
        if (!_ok.IsEnabled) return;
        _accepted    = true;
        DialogResult = true;
    }

    public bool Run()
    {
        Revalidate();
        ShowDialog();
        return _accepted;
    }

    private static Window? Owner_()
    {
        if (Application.Current is not { } app) return null;
        foreach (Window w in app.Windows)
            if (w.IsActive && w.IsVisible)
                return w;
        return app.MainWindow is { IsVisible: true } main ? main : null;
    }

    public PromptWindow(string title, string label, string ok)
    {
        Title                 = title;
        SizeToContent         = SizeToContent.WidthAndHeight;
        ResizeMode            = ResizeMode.NoResize;
        ShowInTaskbar         = false;
        Owner                 = Owner_();
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Theme.Background");
        SetResourceReference(ForegroundProperty, "Theme.Text");

        _error.Foreground = new SolidColorBrush(Color.FromRgb(0xD9, 0x41, 0x5A)); // readable on light and dark themes

        _ok = new Button { Content = ok, IsDefault = true, MinWidth = 80, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
        _ok.Click += (_, _) => Accept();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Padding = new Thickness(12, 3, 12, 3) };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(16), MaxWidth = 520 };
        root.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        root.Children.Add(_fields);
        root.Children.Add(_error);
        root.Children.Add(buttons);
        Content = root;
    }
}
