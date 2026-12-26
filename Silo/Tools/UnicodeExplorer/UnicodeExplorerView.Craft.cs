using System.Globalization;
using System.Text;
using System.Windows.Controls;
using System.Windows.Input;
using Silo.Storage;
using Silo.Ui.Windows;
using Silo.Unicode;

namespace Silo.Tools.UnicodeExplorer;

/// <summary>
///     The Crafting pane: build a sequence of code points (emoji joined with ZWJ, a letter with combining marks, a flag, text in a direction override)
///     and see what it makes. The functional characters are on buttons, each with what it does; the recipes are sequences that show them at work. The
///     preview can put the sequence between left-to-right or right-to-left words, or in a narrow column, so the controls that act on their
///     neighbours (direction, line breaking) show what they do.
/// </summary>
public sealed partial class UnicodeExplorerView
{
    internal const string CraftPaneKey = "crafting";

    private const string CraftKey = "unicodeexplorer:craft";

    private readonly List<int>  _craft          = [];
    private int                 _craftSel       = -1; // the chip selected; what is inserted goes after it (at the end when none is)
    private readonly WrapPanel  _craftChips     = new() { Margin = new Thickness(2) };
    private readonly ScrollViewer _craftChipScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = true, MaxHeight = 150 };
    private readonly TextBlock  _craftPreview   = new() { FontFamily = UiKit.GlyphFont, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock  _craftStats     = UiKit.Text(string.Empty, muted: true);
    private readonly TextBox    _craftInput     = new() { MinWidth = 160, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
    private readonly ComboBox   _craftContext   = UiKit.Combo(190, "What the preview puts around the sequence");
    private double              _craftSize      = 48;
    private bool                _craftLoaded;

    /// <summary>The Crafting pane.</summary>
    internal UIElement CraftView { get; private set; } = null!;

    private UIElement BuildCraft()
    {
        var root = new DockPanel();

        // the sequence's actions
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var title = UiKit.Text("Sequence", weight: FontWeights.SemiBold);
        title.Margin = new Thickness(0, 0, 12, 0);
        bar.Children.Add(title);
        bar.Children.Add(UiKit.MenuBtn("Copy", CraftCopyItems, "Copy the sequence as text, as a string literal or as code points"));
        bar.Children.Add(UiKit.MenuBtn("Recipes", CraftRecipeItems, "Sequences that show the controls at work"));
        bar.Children.Add(UiKit.Btn("Look up", () => LookUp(CraftText()), "List the sequence's code points in the browser"));
        bar.Children.Add(UiKit.Btn("Add to collection", () => AddTextToTray(CraftText(), "the sequence"), "Collect the sequence's characters (each once)"));
        bar.Children.Add(UiKit.Btn("Clear", () => SetCraft([]), "Start again with nothing"));
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);

        // the preview, in its setting
        var previewFrame = new Border { BorderThickness = new Thickness(1), MinHeight = 90, Margin = new Thickness(0, 0, 0, 4) };
        previewFrame.SetResourceReference(Border.BorderBrushProperty, "Theme.Border");
        previewFrame.SetResourceReference(Border.BackgroundProperty, "Theme.Surface");
        _craftPreview.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Text");
        previewFrame.Child = _craftPreview;
        previewFrame.ToolTip = "Ctrl+Plus and Ctrl+Minus (or Ctrl and the wheel) make it larger or smaller";
        previewFrame.PreviewMouseWheel += (_, e) =>
                                          {
                                              if (Keyboard.Modifiers != ModifierKeys.Control) return;

                                              ZoomCraft(Math.Sign(e.Delta));
                                              e.Handled = true;
                                          };
        DockPanel.SetDock(previewFrame, Dock.Top);
        root.Children.Add(previewFrame);

        var statsRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        foreach (var (label, context) in new[]
                                         {
                                             ("Alone", CraftContext.Alone), ("Between left-to-right words", CraftContext.LeftToRight),
                                             ("Between right-to-left words", CraftContext.RightToLeft), ("In a narrow column", CraftContext.Narrow)
                                         })
            _craftContext.Items.Add(new ComboBoxItem { Content = label, Tag = context });
        _craftContext.SelectedIndex    =  0;
        _craftContext.SelectionChanged += (_, _) => RefreshCraftPreview();
        DockPanel.SetDock(_craftContext, Dock.Right);
        statsRow.Children.Add(_craftContext);
        statsRow.Children.Add(_craftStats);
        DockPanel.SetDock(statsRow, Dock.Top);
        root.Children.Add(statsRow);

        // the code points, one chip each
        var chipFrame = new Border { BorderThickness = new Thickness(1), MinHeight = 56, Margin = new Thickness(0, 0, 0, 4) };
        chipFrame.SetResourceReference(Border.BorderBrushProperty, "Theme.Border");
        chipFrame.SetResourceReference(Border.BackgroundProperty, "Theme.BackgroundAlt");
        _craftChipScroll.Content = _craftChips;
        chipFrame.Child          = _craftChipScroll;
        _craftChipScroll.PreviewKeyDown      += OnCraftKeyDown;
        _craftChipScroll.MouseLeftButtonDown += (_, e) =>
                                                {
                                                    _craftChipScroll.Focus();
                                                    if (ReferenceEquals(e.OriginalSource, _craftChipScroll) || ReferenceEquals(e.OriginalSource, _craftChips)) SelectCraft(-1);
                                                };
        DockPanel.SetDock(chipFrame, Dock.Top);
        root.Children.Add(chipFrame);

        // adding: typed text or code points, the character in the details
        var addRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var addButtons = new StackPanel { Orientation = Orientation.Horizontal };
        addButtons.Children.Add(UiKit.Btn("Insert", InsertCraftInput, "Insert what is typed after the selected chip (Enter)"));
        addButtons.Children.Add(UiKit.Btn("Insert inspected", () =>
                                                              {
                                                                  if (Inspected is { } c) CraftInsert([c.CodePoint]);
                                                                  else Say("Pick a character in the browser first.");
                                                              }, "Insert the character the details show"));
        DockPanel.SetDock(addButtons, Dock.Right);
        addRow.Children.Add(addButtons);
        _craftInput.ToolTip = "Text (its characters are inserted as they are), or code points: U+1F468 U+200D 1F469";
        _craftInput.PreviewKeyDown += (_, e) =>
                                      {
                                          if (e.Key != Key.Enter) return;
                                          InsertCraftInput();
                                          e.Handled = true;
                                      };
        addRow.Children.Add(_craftInput);
        DockPanel.SetDock(addRow, Dock.Top);
        root.Children.Add(addRow);

        // the controls, in groups
        var controls = new StackPanel { Margin = new Thickness(2) };
        foreach (var group in CraftingCatalog.Controls.GroupBy(c => c.Group))
        {
            var heading = UiKit.Text(group.Key, size: 12, weight: FontWeights.SemiBold);
            heading.Margin = new Thickness(0, 6, 0, 2);
            controls.Children.Add(heading);

            var wrap = new WrapPanel();
            foreach (var control in group) wrap.Children.Add(ControlButton(control));
            if (group.Key == "Variation") wrap.Children.Add(MenuButton("VS…", VariationItems, "Any of the 256 variation selectors"));
            if (group.Key == "Emoji")
            {
                wrap.Children.Add(SmallButton("Flag…", AskFlag, "A country or region's flag: two regional indicator letters (JP, FR, US…)"));
                wrap.Children.Add(SmallButton("Region flag…", AskSubdivisionFlag, "A subdivision's flag: the black flag, its code as tags, and the cancel tag (gbeng, gbsct, gbwls)"));
                wrap.Children.Add(SmallButton("Tags…", AskTags, "Text as invisible tag characters"));
            }

            controls.Children.Add(wrap);
        }

        var controlFrame = new Border { BorderThickness = new Thickness(1) };
        controlFrame.SetResourceReference(Border.BorderBrushProperty, "Theme.Border");
        controlFrame.Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = controls };
        root.Children.Add(controlFrame);

        root.PreviewKeyDown += (_, e) =>
                               {
                                   if (e.OriginalSource is TextBox || ZoomStep(e.Key, Keyboard.Modifiers) is not { } step) return;

                                   ZoomCraft(step);
                                   e.Handled = true;
                               };

        RefreshCraft();
        return root;

        Button SmallButton(string text, Action click, string tip)
        {
            var b = UiKit.Btn(text, click, tip);
            b.Padding = new Thickness(6, 2, 6, 2);
            b.Margin  = new Thickness(0, 0, 4, 4);
            return b;
        }

        Button MenuButton(string text, Func<IEnumerable<Control>> items, string tip)
        {
            var b = UiKit.MenuBtn(text, items, tip);
            b.Padding = new Thickness(6, 2, 6, 2);
            b.Margin  = new Thickness(0, 0, 4, 4);
            return b;
        }

        Button ControlButton(CraftControl control)
        {
            var b = SmallButton(control.Short, () => CraftInsert([new CodePoint(control.CodePoint)]), $"{new CodePoint(control.CodePoint).Hex} {control.Name}\n{control.Explain}");
            b.FontFamily = UiKit.GlyphFont;
            b.MinWidth   = 34;
            return b;
        }
    }

    // ---- the sequence --------------------------------------------------------------------------------------------

    private string CraftText() => string.Concat(_craft.Select(v => new CodePoint(v).Text));

    /// <summary>Inserts code points after the selected chip (at the end when none is), selects the last of them and shows the pane.</summary>
    internal void CraftInsert(IEnumerable<CodePoint> codePoints)
    {
        var values = codePoints.Select(c => c.Value).ToList();
        if (values.Count == 0) return;

        int at = _craftSel >= 0 && _craftSel < _craft.Count ? _craftSel + 1 : _craft.Count;
        _craft.InsertRange(at, values);
        _craftSel = at + values.Count - 1;
        CraftChanged();
        ShowPane?.Invoke(CraftPaneKey);
    }

    private void InsertCraftInput()
    {
        var list = CodePoint.ParseList(_craftInput.Text);
        if (list.Count == 0)
        {
            Say("Type some text, or code points like U+200D.");
            return;
        }

        CraftInsert(list);
        _craftInput.Clear();
    }

    private void SetCraft(IEnumerable<int> values)
    {
        _craft.Clear();
        _craft.AddRange(values);
        _craftSel = -1;
        CraftChanged();
    }

    private void RemoveCraft(int index)
    {
        if (index < 0 || index >= _craft.Count) return;

        _craft.RemoveAt(index);
        _craftSel = Math.Min(index, _craft.Count - 1);
        CraftChanged();
    }

    private void MoveCraft(int index, int by)
    {
        int to = index + by;
        if (index < 0 || index >= _craft.Count || to < 0 || to >= _craft.Count) return;

        (_craft[index], _craft[to]) = (_craft[to], _craft[index]);
        _craftSel = to;
        CraftChanged();
    }

    private void SelectCraft(int index)
    {
        _craftSel = index >= 0 && index < _craft.Count ? index : -1;
        RefreshCraftChips();
        if (_craftSel >= 0 && _db is not null) Inspect(_craft[_craftSel]);
    }

    private void CraftChanged()
    {
        RefreshCraft();
        SaveCraft();
    }

    // ---- showing it ----------------------------------------------------------------------------------------------

    private void RefreshCraft()
    {
        RefreshCraftChips();
        RefreshCraftPreview();
    }

    private void RefreshCraftChips()
    {
        _craftChips.Children.Clear();
        for (int i = 0; i < _craft.Count; i++) _craftChips.Children.Add(CraftChip(i));

        if (_craft.Count == 0)
            _craftChips.Children.Add(new TextBlock
                                     {
                                         Text = "Empty: pick a recipe, press the controls below, type text or code points, or Send to Crafting from the browser or the collection.",
                                         Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap
                                     }.Themed(TextBlock.ForegroundProperty, "Theme.TextMuted"));
    }

    private Border CraftChip(int index)
    {
        int    value = _craft[index];
        var    cp    = new CodePoint(value);
        var    info  = _db?.Get(value);
        string glyph = CraftingCatalog.ShortFor(value) ?? (info is { CombiningClass: > 0 } || info?.Category is "Mn" or "Me"
                                                               ? new CodePoint(CraftingCatalog.DottedCircle).Text + cp.Text
                                                               : info?.Glyph ?? cp.Text);
        var chip = UiKit.Cell(glyph, 18, 58, 50, cp.Hex[2..]);
        chip.ToolTip = $"{cp.Hex}  {info?.Name ?? string.Empty}" + (CraftingCatalog.Find(value) is { } known ? "\n" + known.Explain : string.Empty) +
                       "\nAlt+Left / Alt+Right move it, Delete removes it";
        UiKit.Paint(chip, index == _craftSel);
        chip.MouseEnter += (_, _) => UiKit.Paint(chip, index == _craftSel, hot: true);
        chip.MouseLeave += (_, _) => UiKit.Paint(chip, index == _craftSel);
        chip.MouseLeftButtonDown += (_, e) =>
                                    {
                                        SelectCraft(index);
                                        _craftChipScroll.Focus();
                                        e.Handled = true;
                                    };
        chip.ContextMenu = new ContextMenu();
        chip.ContextMenuOpening += (_, _) =>
                                   {
                                       SelectCraft(index);
                                       var menu = chip.ContextMenu!;
                                       menu.Items.Clear();
                                       menu.Items.Add(UiKit.Item("Move Left", () => MoveCraft(index, -1), index > 0, gesture: "Alt+Left"));
                                       menu.Items.Add(UiKit.Item("Move Right", () => MoveCraft(index, 1), index < _craft.Count - 1, gesture: "Alt+Right"));
                                       menu.Items.Add(UiKit.Item("Remove", () => RemoveCraft(index), gesture: "Delete"));
                                       menu.Items.Add(UiKit.Rule());
                                       menu.Items.Add(UiKit.Item($"Go to {cp.Hex} in the Browser", () => ShowCodePoint(cp), tip: "Show this character in the full list of the browser"));
                                       menu.Items.Add(UiKit.Item("Find Related", () => FindRelated(cp)));
                                       menu.Items.Add(UiKit.Item("Add to Collection", () => AddToTray(cp)));
                                   };
        return chip;
    }

    private void RefreshCraftPreview()
    {
        string text    = CraftText();
        var    context = (_craftContext.SelectedItem as ComboBoxItem)?.Tag is CraftContext c ? c : CraftContext.Alone;

        _craftPreview.FontSize      = _craftSize;
        _craftPreview.FlowDirection = context == CraftContext.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _craftPreview.MaxWidth      = context == CraftContext.Narrow ? Math.Max(120, _craftSize * 4) : double.PositiveInfinity;
        _craftPreview.HorizontalAlignment = context == CraftContext.Narrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        _craftPreview.Text = context switch
                             {
                                 CraftContext.LeftToRight => $"abc {text} xyz",
                                 CraftContext.RightToLeft => $"אבג {text} דהו",
                                 CraftContext.Narrow      => $"{text} {text} {text}",
                                 _                        => text
                             };

        if (_craft.Count == 0)
        {
            _craftStats.Text = string.Empty;
            return;
        }

        int graphemes = new StringInfo(text).LengthInTextElements;
        _craftStats.Text = $"{_craft.Count:N0} code point{(_craft.Count == 1 ? "" : "s")} · {graphemes:N0} grapheme{(graphemes == 1 ? "" : "s")} (what a cursor steps over) · " +
                           $"{text.Length:N0} UTF-16 units · {Encoding.UTF8.GetByteCount(text):N0} UTF-8 bytes";
    }

    private void ZoomCraft(int step)
    {
        _craftSize = step == 0 ? 48 : Math.Clamp(_craftSize + step * Math.Max(4, Math.Round(_craftSize * 0.12)), 12, 200);
        RefreshCraftPreview();
    }

    private void OnCraftKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        switch (e.Key)
        {
            case Key.Delete or Key.Back when mods == ModifierKeys.None:
                RemoveCraft(_craftSel >= 0 ? _craftSel : _craft.Count - 1);
                break;
            case Key.Left when mods == ModifierKeys.Alt:
            case Key.System when e.SystemKey == Key.Left && mods == ModifierKeys.Alt:
                MoveCraft(_craftSel, -1);
                break;
            case Key.Right when mods == ModifierKeys.Alt:
            case Key.System when e.SystemKey == Key.Right && mods == ModifierKeys.Alt:
                MoveCraft(_craftSel, 1);
                break;
            case Key.Left when mods == ModifierKeys.None && _craft.Count > 0:
                SelectCraft(Math.Max(0, (_craftSel < 0 ? _craft.Count : _craftSel) - 1));
                break;
            case Key.Right when mods == ModifierKeys.None && _craft.Count > 0:
                SelectCraft(Math.Min(_craft.Count - 1, _craftSel + 1));
                break;
            case Key.C when mods == ModifierKeys.Control:
                CopyCraft(CraftText(), "sequence");
                break;
            case Key.V when mods == ModifierKeys.Control:
                PasteIntoCraft();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    // ---- menus and prompts ---------------------------------------------------------------------------------------

    private IEnumerable<Control> CraftCopyItems()
    {
        bool any = _craft.Count > 0;
        var  cps = _craft.Select(v => new CodePoint(v)).ToList();
        yield return UiKit.Item("Text", () => CopyCraft(CraftText(), "sequence"), any);
        yield return UiKit.Item("C# string literal", () => CopyCraft(StringLiterals.CSharp(cps), "C# string"), any);
        yield return UiKit.Item("JSON / JavaScript string", () => CopyCraft(StringLiterals.Json(cps), "JSON string"), any);
        yield return UiKit.Item("Code points (U+1F468 U+200D …)", () => CopyCraft(string.Join(' ', cps.Select(c => c.Hex)), "code points"), any);
        yield return UiKit.Rule();
        yield return UiKit.Item("Paste text", PasteIntoCraft, tip: "Insert the clipboard's characters after the selected chip (Ctrl+V)");
    }

    private void CopyCraft(string text, string what)
    {
        if (_craft.Count == 0) Say("The sequence is empty.");
        else Copy(text, what); // as built: the controls are what the sequence is about, so nothing is cleaned out
    }

    private void PasteIntoCraft()
    {
        string? text;
        try
        {
            text = Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Say("The clipboard is busy.");
            return;
        }

        if (string.IsNullOrEmpty(text)) Say("There is no text on the clipboard.");
        else CraftInsert(CodePoint.Enumerate(text));
    }

    private IEnumerable<Control> CraftRecipeItems()
    {
        foreach (var group in CraftingCatalog.Recipes.GroupBy(r => r.Group))
        {
            var sub = new MenuItem { Header = group.Key };
            foreach (var recipe in group)
            {
                var r    = recipe;
                var item = UiKit.Item(r.Name, () => UseRecipe(r), tip: r.Explain + "\n" + string.Join(' ', r.CodePoints.Select(v => new CodePoint(v).Hex)));
                sub.Items.Add(item);
            }

            yield return sub;
        }
    }

    private void UseRecipe(CraftRecipe recipe)
    {
        SetCraft(recipe.CodePoints);
        foreach (ComboBoxItem item in _craftContext.Items)
            if (item.Tag is CraftContext c && c == recipe.Context)
                _craftContext.SelectedItem = item;

        Say($"{recipe.Name}: {recipe.Explain}.");
    }

    private IEnumerable<Control> VariationItems()
    {
        for (int i = 0; i < 16; i++)
        {
            int v = 0xFE00 + i;
            yield return UiKit.Item($"VS{i + 1}  ({new CodePoint(v).Hex})", () => CraftInsert([new CodePoint(v)]));
        }

        yield return UiKit.Rule();
        yield return UiKit.Item("VS17 – VS256…", () =>
                                                 {
                                                     string? n = PromptDialog.Ask("Variation selector", "Which one (17 to 256)?", "Insert", "17");
                                                     if (int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out int k) && k is >= 17 and <= 256)
                                                         CraftInsert([new CodePoint(0xE0100 + k - 17)]);
                                                     else if (n is not null) Say("A variation selector from 17 to 256.");
                                                 }, tip: "The supplementary selectors (U+E0100–U+E01EF), used for ideographic variants");
    }

    private void AskFlag()
    {
        string? region = PromptDialog.Ask("Flag", "A two-letter region code (JP, FR, US, EU, UN):", "Insert", string.Empty);
        if (region is null) return;

        if (CraftingCatalog.Flag(region) is { } flag) CraftInsert(flag.Select(v => new CodePoint(v)));
        else Say("A flag needs two letters, A to Z.");
    }

    private void AskSubdivisionFlag()
    {
        string? code = PromptDialog.Ask("Region flag", "A subdivision code: gbeng (England), gbsct (Scotland), gbwls (Wales), ustx (Texas)…", "Insert", "gbeng");
        if (code is null) return;

        if (CraftingCatalog.SubdivisionFlag(code) is { } flag) CraftInsert(flag.Select(v => new CodePoint(v)));
        else Say("A subdivision code is 3 to 7 letters and digits, like gbeng.");
    }

    private void AskTags()
    {
        string? text = PromptDialog.Ask("Tags", "Text to write as invisible tag characters (ASCII; the cancel tag is not added):", "Insert", string.Empty);
        if (text is null) return;

        if (CraftingCatalog.Tags(text) is { } tags) CraftInsert(tags.Select(v => new CodePoint(v)));
        else Say("Tag characters exist only for printable ASCII.");
    }

    // ---- keeping it ----------------------------------------------------------------------------------------------

    private void SaveCraft()
    {
        if (!_craftLoaded) return;

        try
        {
            var stored = Stored.At<int[]>(CraftKey);
            if (!stored.IsAvailable) return;

            if (_craft.Count == 0) stored.Delete();
            else stored.Set(_craft.ToArray());
        }
        catch (Exception)
        {
            // the sequence still holds for this session
        }
    }

    /// <summary>Loads the sequence kept in the Silo (once a Silo is there); one built before it stays and is kept in it.</summary>
    private void LoadCraft()
    {
        try
        {
            if (Stored.At<int[]>(CraftKey).Get() is { Length: > 0 } saved)
            {
                _craft.Clear();
                _craft.AddRange(saved.Where(v => v is >= 0 and <= CodePoint.MaxValue));
                _craftSel = -1;
            }
        }
        catch (Exception)
        {
            // unreadable: start from what is there
        }

        _craftLoaded = true;
        RefreshCraft();
        if (_craft.Count > 0) SaveCraft();
    }
}
