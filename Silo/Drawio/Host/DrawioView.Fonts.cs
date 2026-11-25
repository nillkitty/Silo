using System.Text.Json;
using System.Text.Json.Nodes;

namespace Silo.Drawio.Host;

// The active diagram pane (the one the main window's Font menu works on) and what font its selection uses.
public sealed partial class DrawioView
{
    /// <summary>The diagram pane the person used last, while it is still shown; null when none is.</summary>
    public static DrawioView? Active { get; private set; }

    /// <summary>Raised when <see cref="Active" /> changes.</summary>
    public static event EventHandler? ActiveChanged;

    /// <summary>
    ///     The font of the selected cells: their <c>fontFamily</c>, "" when they use the default, null when nothing is selected
    ///     or they differ.
    /// </summary>
    public string? SelectionFont { get; private set; }

    /// <summary>Whether anything is selected in the editor.</summary>
    public bool HasSelection { get; private set; }

    private void InitActiveTracking()
    {
        IsKeyboardFocusWithinChanged += (_, e) =>
                                        {
                                            if (e.NewValue is true) MakeActive();
                                        };
        IsVisibleChanged += (_, e) =>
                            {
                                if (e.NewValue is false) Deactivate();
                            };
        Unloaded += (_, _) => Deactivate();
    }

    private void MakeActive()
    {
        if (ReferenceEquals(Active, this) || _disposed) return;
        Active = this;
        ActiveChanged?.Invoke(null, EventArgs.Empty);
    }

    private void Deactivate()
    {
        if (!ReferenceEquals(Active, this)) return;
        Active = null;
        ActiveChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Reads the selection's font from a <c>silo.selection</c> event; the person working in the editor also makes it the active pane.</summary>
    private void TrackSelection(DrawioMessage m)
    {
        MakeActive();

        var fonts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        if (m.Get("cells") is { ValueKind: JsonValueKind.Array } cells)
        {
            foreach (var cell in cells.EnumerateArray())
            {
                count++;
                string style = cell.TryGetProperty("style", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
                fonts.Add(FontOf(style));
            }
        }

        HasSelection  = count > 0;
        SelectionFont = fonts.Count == 1 ? fonts.First() : null;
    }

    /// <summary>The <c>fontFamily</c> of a style string ("" when it has none).</summary>
    internal static string FontOf(string style)
    {
        foreach (string token in style.Split(';'))
        {
            int eq = token.IndexOf('=');
            if (eq > 0 && token.AsSpan(0, eq).Trim().Equals("fontFamily", StringComparison.Ordinal))
                return Uri.UnescapeDataString(token[(eq + 1)..].Trim());
        }

        return "";
    }

    /// <summary>
    ///     Sets style keys on the selected cells as one undoable edit (a null value removes the key). While a label is being
    ///     edited, a font goes to the selected text instead.
    /// </summary>
    public Task<DrawioMessage?> PluginSetSelectionStyleAsync(IReadOnlyDictionary<string, string?> keys)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in keys) obj[key] = value;
        return SendPluginAsync("setSelectionStyle", new JsonObject { ["keys"] = obj });
    }

    /// <summary>Gives the selection a font (null: back to the default) and remembers it as the selection's font.</summary>
    public async Task SetSelectionFontAsync(string? family)
    {
        await PluginSetSelectionStyleAsync(new Dictionary<string, string?> { ["fontFamily"] = family });
        SelectionFont = family ?? "";
    }
}
