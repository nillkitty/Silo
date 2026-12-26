using System.Globalization;

namespace Silo.Unicode;

/// <summary>
///     A character that does its work on its neighbours rather than standing for itself: a joiner, a variation selector, a direction control, a
///     combining mark. <see cref="Short" /> is what the Crafting pane shows for it (most of them have no glyph of their own).
/// </summary>
public sealed record CraftControl(int CodePoint, string Short, string Name, string Group, string Explain);

/// <summary>A ready-made sequence that shows one of the controls at work; <see cref="Context" /> is the setting it shows best in.</summary>
public sealed record CraftRecipe(string Name, string Group, int[] CodePoints, string Explain, CraftContext Context = CraftContext.Alone);

/// <summary>What the Crafting pane puts around the sequence in its preview, to show what it does to its neighbours.</summary>
public enum CraftContext
{
    /// <summary>The sequence by itself.</summary>
    Alone,

    /// <summary>Between left-to-right words: <c>abc ▮ xyz</c>.</summary>
    LeftToRight,

    /// <summary>Between right-to-left (Hebrew) words, in a right-to-left paragraph.</summary>
    RightToLeft,

    /// <summary>Several times in a narrow column, so it is seen where lines may (or may not) break.</summary>
    Narrow
}

/// <summary>
///     The Crafting pane's catalog: the functional characters (joiners, selectors, modifiers, tags, direction controls, invisible operators, format
///     controls, combining marks) and recipes that use them, and the builders for sequences that take an argument (flags, tag text).
/// </summary>
public static class CraftingCatalog
{
    public const int Zwj         = 0x200D;
    public const int CancelTag   = 0xE007F;
    public const int BlackFlag   = 0x1F3F4;
    public const int RegionalA   = 0x1F1E6;
    public const int DottedCircle = 0x25CC;

    /// <summary>Every control in the catalog, in groups, in the order the pane shows them.</summary>
    public static IReadOnlyList<CraftControl> Controls { get; } =
    [
        // joining and breaking
        new(0x200D, "ZWJ", "ZERO WIDTH JOINER", "Joiners", "Joins its neighbours into one: emoji into a single picture (👨‍👩‍👧), letters into their joined forms"),
        new(0x200C, "ZWNJ", "ZERO WIDTH NON-JOINER", "Joiners", "Keeps neighbours that would join apart: Persian and Arabic letters, ligatures (f‌i)"),
        new(0x2060, "WJ", "WORD JOINER", "Joiners", "An invisible no-break: the line is never broken here"),
        new(0x034F, "CGJ", "COMBINING GRAPHEME JOINER", "Joiners", "Separates combining marks that would otherwise be reordered, without joining or breaking anything"),
        new(0x200B, "ZWSP", "ZERO WIDTH SPACE", "Joiners", "An invisible place where a line may break"),
        new(0x00AD, "SHY", "SOFT HYPHEN", "Joiners", "Invisible unless the line breaks here; then it shows as a hyphen"),
        new(0x00A0, "NBSP", "NO-BREAK SPACE", "Joiners", "A space the line never breaks at"),
        new(0x202F, "NNBSP", "NARROW NO-BREAK SPACE", "Joiners", "A thin space the line never breaks at (French punctuation, numbers)"),
        new(0xFEFF, "BOM", "ZERO WIDTH NO-BREAK SPACE", "Joiners", "The byte-order mark at the start of a file; inside text, an old word joiner"),

        // variation selectors
        new(0xFE0E, "VS15", "VARIATION SELECTOR-15", "Variation", "Asks for the text (black and white) form of the character before it: ☺︎"),
        new(0xFE0F, "VS16", "VARIATION SELECTOR-16", "Variation", "Asks for the emoji (colored) form of the character before it: ☺️"),
        new(0xFE00, "VS1", "VARIATION SELECTOR-1", "Variation", "Picks a registered variant of the character before it (math symbols, Mongolian, CJK compatibility forms)"),

        // emoji modifiers and components
        new(0x1F3FB, "🏻", "EMOJI MODIFIER FITZPATRICK TYPE-1-2", "Emoji", "Light skin tone for the person or hand before it"),
        new(0x1F3FC, "🏼", "EMOJI MODIFIER FITZPATRICK TYPE-3", "Emoji", "Medium-light skin tone"),
        new(0x1F3FD, "🏽", "EMOJI MODIFIER FITZPATRICK TYPE-4", "Emoji", "Medium skin tone"),
        new(0x1F3FE, "🏾", "EMOJI MODIFIER FITZPATRICK TYPE-5", "Emoji", "Medium-dark skin tone"),
        new(0x1F3FF, "🏿", "EMOJI MODIFIER FITZPATRICK TYPE-6", "Emoji", "Dark skin tone"),
        new(0x1F9B0, "🦰", "EMOJI COMPONENT RED HAIR", "Emoji", "After a ZWJ: red hair (👩 ZWJ 🦰)"),
        new(0x1F9B1, "🦱", "EMOJI COMPONENT CURLY HAIR", "Emoji", "After a ZWJ: curly hair"),
        new(0x1F9B3, "🦳", "EMOJI COMPONENT WHITE HAIR", "Emoji", "After a ZWJ: white hair"),
        new(0x1F9B2, "🦲", "EMOJI COMPONENT BALD", "Emoji", "After a ZWJ: bald"),
        new(0x20E3, "◌⃣", "COMBINING ENCLOSING KEYCAP", "Emoji", "Puts the character before it on a key: 1️⃣ (digit, VS16, keycap)"),
        new(0xE007F, "CANCEL", "CANCEL TAG", "Emoji", "Ends a run of tag characters (subdivision flags: 🏴 + tags + cancel)"),

        // direction
        new(0x200E, "LRM", "LEFT-TO-RIGHT MARK", "Direction", "An invisible left-to-right letter: settles where neutral characters (punctuation) go"),
        new(0x200F, "RLM", "RIGHT-TO-LEFT MARK", "Direction", "An invisible right-to-left letter"),
        new(0x061C, "ALM", "ARABIC LETTER MARK", "Direction", "An invisible Arabic letter, for numbers and punctuation in Arabic text"),
        new(0x2066, "LRI", "LEFT-TO-RIGHT ISOLATE", "Direction", "Starts a left-to-right run that does not disturb the text around it (end it with PDI)"),
        new(0x2067, "RLI", "RIGHT-TO-LEFT ISOLATE", "Direction", "Starts a right-to-left run that does not disturb the text around it (end it with PDI)"),
        new(0x2068, "FSI", "FIRST STRONG ISOLATE", "Direction", "Starts an isolated run in the direction of its first letter (end it with PDI)"),
        new(0x2069, "PDI", "POP DIRECTIONAL ISOLATE", "Direction", "Ends the last LRI, RLI or FSI"),
        new(0x202A, "LRE", "LEFT-TO-RIGHT EMBEDDING", "Direction", "Starts a left-to-right embedding (end it with PDF; the isolates are preferred now)"),
        new(0x202B, "RLE", "RIGHT-TO-LEFT EMBEDDING", "Direction", "Starts a right-to-left embedding (end it with PDF)"),
        new(0x202D, "LRO", "LEFT-TO-RIGHT OVERRIDE", "Direction", "Forces everything after it left to right, even Hebrew and Arabic (end it with PDF)"),
        new(0x202E, "RLO", "RIGHT-TO-LEFT OVERRIDE", "Direction", "Forces everything after it right to left, even Latin: abc becomes cba (end it with PDF)"),
        new(0x202C, "PDF", "POP DIRECTIONAL FORMATTING", "Direction", "Ends the last LRE, RLE, LRO or RLO"),

        // combining marks
        new(0x0301, "◌́", "COMBINING ACUTE ACCENT", "Combining", "An acute accent on the character before it: é"),
        new(0x0300, "◌̀", "COMBINING GRAVE ACCENT", "Combining", "A grave accent on the character before it: è"),
        new(0x0302, "◌̂", "COMBINING CIRCUMFLEX ACCENT", "Combining", "A circumflex: ê"),
        new(0x0303, "◌̃", "COMBINING TILDE", "Combining", "A tilde: ñ"),
        new(0x0308, "◌̈", "COMBINING DIAERESIS", "Combining", "A diaeresis: ë"),
        new(0x030A, "◌̊", "COMBINING RING ABOVE", "Combining", "A ring: å"),
        new(0x0327, "◌̧", "COMBINING CEDILLA", "Combining", "A cedilla: ç"),
        new(0x0332, "◌̲", "COMBINING LOW LINE", "Combining", "Underlines the character before it; repeated, a whole word"),
        new(0x0336, "◌̶", "COMBINING LONG STROKE OVERLAY", "Combining", "Strikes the character before it through: s̶t̶r̶u̶c̶k̶"),
        new(0x0338, "◌̸", "COMBINING LONG SOLIDUS OVERLAY", "Combining", "A slash through the character before it: ≠"),
        new(0x20DD, "◌⃝", "COMBINING ENCLOSING CIRCLE", "Combining", "Draws a circle around the character before it"),
        new(0x20DE, "◌⃞", "COMBINING ENCLOSING SQUARE", "Combining", "Draws a square around the character before it"),
        new(0x20E0, "◌⃠", "COMBINING ENCLOSING CIRCLE BACKSLASH", "Combining", "A prohibition sign over the character before it"),

        // invisible math and other format controls
        new(0x2061, "f()", "FUNCTION APPLICATION", "Format", "Invisible: says the letters around it are a function and its argument (f⁡x)"),
        new(0x2062, "×", "INVISIBLE TIMES", "Format", "Invisible: says the letters around it are multiplied (xy)"),
        new(0x2063, ",", "INVISIBLE SEPARATOR", "Format", "Invisible: says the letters around it are a list (x_ij)"),
        new(0x2064, "+", "INVISIBLE PLUS", "Format", "Invisible: says the numbers around it are added (2¾)"),
        new(0xFFF9, "IAA", "INTERLINEAR ANNOTATION ANCHOR", "Format", "Starts annotated text (ruby): anchor, base, separator, annotation, terminator"),
        new(0xFFFA, "IAS", "INTERLINEAR ANNOTATION SEPARATOR", "Format", "Separates the annotated text from its annotation"),
        new(0xFFFB, "IAT", "INTERLINEAR ANNOTATION TERMINATOR", "Format", "Ends an annotation"),
        new(0xFFFC, "OBJ", "OBJECT REPLACEMENT CHARACTER", "Format", "Stands where an embedded object (a picture) is"),
        new(0x2FF0, "⿰", "IDEOGRAPHIC DESCRIPTION CHARACTER LEFT TO RIGHT", "Format", "Describes an ideograph made of the next two side by side: ⿰木木 is 林"),
        new(0x2FF1, "⿱", "IDEOGRAPHIC DESCRIPTION CHARACTER ABOVE TO BELOW", "Format", "Describes an ideograph made of the next two one above the other"),
        new(0x13430, "H:", "EGYPTIAN HIEROGLYPH VERTICAL JOINER", "Format", "Stacks the hieroglyphs around it one above the other"),
        new(0x13431, "H-", "EGYPTIAN HIEROGLYPH HORIZONTAL JOINER", "Format", "Puts the hieroglyphs around it side by side in one group")
    ];

    /// <summary>The ready-made sequences, one or more for each kind of control.</summary>
    public static IReadOnlyList<CraftRecipe> Recipes { get; } =
    [
        new("Family", "ZWJ sequences", [0x1F468, Zwj, 0x1F469, Zwj, 0x1F467], "Man, woman and girl joined by ZWJ into one family emoji"),
        new("Rainbow flag", "ZWJ sequences", [0x1F3F3, 0xFE0F, Zwj, 0x1F308], "White flag, VS16, ZWJ, rainbow"),
        new("Technologist, medium skin", "ZWJ sequences", [0x1F469, 0x1F3FD, Zwj, 0x1F4BB], "Woman, skin tone, ZWJ, laptop"),
        new("Red hair", "ZWJ sequences", [0x1F469, Zwj, 0x1F9B0], "Woman, ZWJ, the red hair component"),
        new("Heart on fire", "ZWJ sequences", [0x2764, 0xFE0F, Zwj, 0x1F525], "Heart, VS16, ZWJ, fire"),
        new("Waving hand, dark skin", "Modifiers", [0x1F44B, 0x1F3FF], "A skin tone modifier right after the hand"),
        new("Keycap one", "Modifiers", [0x0031, 0xFE0F, 0x20E3], "Digit, VS16, combining keycap"),
        new("Smiley as text", "Variation", [0x263A, 0xFE0E], "VS15: the black and white form"),
        new("Smiley as emoji", "Variation", [0x263A, 0xFE0F], "VS16: the colored form"),
        new("Flag: Japan", "Flags", [0x1F1EF, 0x1F1F5], "Two regional indicator letters, J and P"),
        new("Flag: England", "Flags", [BlackFlag, 0xE0067, 0xE0062, 0xE0065, 0xE006E, 0xE0067, CancelTag], "Black flag, the tags g b e n g, cancel tag"),
        new("Stacked accents", "Combining", [0x0065, 0x0301, 0x0302, 0x0303, 0x0308, 0x0336], "One e with five combining marks on it: one grapheme"),
        new("Circled A", "Combining", [0x0041, 0x20DD], "A letter in a combining enclosing circle"),
        new("Persian with ZWNJ", "Joiners", [0x0645, 0x06CC, 0x200C, 0x062E, 0x0648, 0x0627, 0x0647, 0x0645], "می‌خواهم: the ZWNJ keeps the first two letters from joining the rest", CraftContext.RightToLeft),
        new("Ligature broken", "Joiners", [0x0066, 0x200C, 0x0069], "f, ZWNJ, i: no fi ligature"),
        new("Soft hyphens", "Joiners", Seq("super­cali­fragil­istic"), "Breaks (with a hyphen) only where a line has to", CraftContext.Narrow),
        new("Word joiners", "Joiners", Seq("no⁠break⁠here⁠at⁠all"), "The line can never break inside it", CraftContext.Narrow),
        new("Override: reversed", "Direction", Seq("abc‮def‬"), "RLO forces def right to left: it shows as fed", CraftContext.LeftToRight),
        new("Isolated Hebrew", "Direction", Seq("⁧שלום!⁩"), "RLI…PDI: the exclamation stays with the Hebrew word", CraftContext.LeftToRight),
        new("Mark after a number", "Direction", Seq("שלום 123!‏"), "RLM: the ! follows the right-to-left text", CraftContext.LeftToRight),
        new("Function applied", "Format", [0x0066, 0x2061, 0x0078], "f, function application, x: f(x) without the brackets"),
        new("Described ideograph", "Format", [0x2FF0, 0x6728, 0x6728], "⿰木木 describes 林, two trees side by side")
    ];

    private static int[] Seq(string text) => CodePoint.Enumerate(text).Select(c => c.Value).ToArray();

    /// <summary>The catalog entry for a code point, or null.</summary>
    public static CraftControl? Find(int codePoint) => Controls.FirstOrDefault(c => c.CodePoint == codePoint);

    /// <summary>
    ///     A short label for a code point in a sequence: the catalog's, a variation selector's number (VS1–VS256), a tag's letter, a regional
    ///     indicator's letter; null for a character that shows well enough as itself.
    /// </summary>
    public static string? ShortFor(int codePoint)
    {
        if (Find(codePoint) is { } known) return known.Short;
        if (codePoint is >= 0xFE00 and <= 0xFE0F) return "VS" + (codePoint - 0xFE00 + 1).ToString(CultureInfo.InvariantCulture);
        if (codePoint is >= 0xE0100 and <= 0xE01EF) return "VS" + (codePoint - 0xE0100 + 17).ToString(CultureInfo.InvariantCulture);
        if (codePoint is >= 0xE0020 and <= 0xE007E) return "tag " + (char)(codePoint - 0xE0000);
        if (codePoint is >= RegionalA and <= RegionalA + 25) return "RI " + (char)('A' + codePoint - RegionalA);
        return null;
    }

    /// <summary>The flag of a two-letter region (<c>JP</c>): its two regional indicator letters; null when it is not two ASCII letters.</summary>
    public static int[]? Flag(string? region)
    {
        string r = (region ?? string.Empty).Trim().ToUpperInvariant();
        if (r.Length != 2 || !r.All(c => c is >= 'A' and <= 'Z')) return null;

        return [RegionalA + (r[0] - 'A'), RegionalA + (r[1] - 'A')];
    }

    /// <summary>
    ///     The flag of a subdivision (<c>gbeng</c>, <c>gb-sct</c>, <c>gbwls</c>): the black flag, the code as tag characters, and the cancel tag; null
    ///     when the code is not 3 to 7 letters and digits.
    /// </summary>
    public static int[]? SubdivisionFlag(string? code)
    {
        string c = new((code ?? string.Empty).Trim().ToLowerInvariant().Where(ch => ch != '-').ToArray());
        if (c.Length is < 3 or > 7 || !c.All(ch => ch is >= 'a' and <= 'z' or >= '0' and <= '9')) return null;

        return [BlackFlag, .. Tags(c)!, CancelTag];
    }

    /// <summary>Text as tag characters (printable ASCII only, U+E0020–U+E007E), without the cancel tag; null when it has anything else.</summary>
    public static int[]? Tags(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Any(ch => ch is < ' ' or > '~')) return null;

        return text.Select(ch => 0xE0000 + ch).ToArray();
    }
}
