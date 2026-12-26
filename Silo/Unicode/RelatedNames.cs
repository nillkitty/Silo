namespace Silo.Unicode;

/// <summary>
///     Characters related by the patterns of their names: LEFTWARDS ARROW, RIGHTWARDS ARROW, UPWARDS ARROW and DOWNWARDS ARROW differ only by a word
///     from one family of paired words, as do LATIN CAPITAL LETTER A and LATIN SMALL LETTER A, or BLACK STAR and WHITE STAR. A name's
///     <see cref="Signature" /> puts every such word as its family, so names that differ only within families have the same signature.
/// </summary>
public static class RelatedNames
{
    /// <summary>The families of words that stand in for one another in character names (directions, case, fill, weight, counts...).</summary>
    public static IReadOnlyList<string[]> Families { get; } =
    [
        ["LEFT", "RIGHT", "UP", "DOWN"],
        ["LEFTWARDS", "RIGHTWARDS", "UPWARDS", "DOWNWARDS"],
        ["LEFTWARD", "RIGHTWARD", "UPWARD", "DOWNWARD"],
        ["NORTH", "SOUTH", "EAST", "WEST"],
        ["NORTHEAST", "NORTHWEST", "SOUTHEAST", "SOUTHWEST"],
        ["UPPER", "LOWER"],
        ["TOP", "BOTTOM"],
        ["ABOVE", "BELOW"],
        ["HIGH", "LOW"],
        ["CAPITAL", "SMALL"],
        ["BLACK", "WHITE"],
        ["OPENING", "CLOSING"],
        ["OPEN", "CLOSED"],
        ["LIGHT", "HEAVY"],
        ["SINGLE", "DOUBLE", "TRIPLE", "QUADRUPLE"],
        ["HORIZONTAL", "VERTICAL"],
        ["CLOCKWISE", "ANTICLOCKWISE", "COUNTERCLOCKWISE"],
        ["LESS", "GREATER"],
        ["PRECEDES", "SUCCEEDS"],
        ["SUBSET", "SUPERSET"],
        ["PLUS", "MINUS"],
        ["SUPERSCRIPT", "SUBSCRIPT"],
        ["FULLWIDTH", "HALFWIDTH"],
        ["RISING", "FALLING"],
        ["ASCENDING", "DESCENDING"],
        ["BEGIN", "START", "END"],
        [
            "ZERO", "ONE", "TWO", "THREE", "FOUR", "FIVE", "SIX", "SEVEN", "EIGHT", "NINE", "TEN", "ELEVEN", "TWELVE", "THIRTEEN", "FOURTEEN", "FIFTEEN",
            "SIXTEEN", "SEVENTEEN", "EIGHTEEN", "NINETEEN", "TWENTY"
        ]
    ];

    private static readonly Dictionary<string, int> FamilyOf = BuildIndex();

    private static Dictionary<string, int> BuildIndex()
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int f = 0; f < Families.Count; f++)
            foreach (string word in Families[f])
                index.TryAdd(word, f);
        return index;
    }

    /// <summary>
    ///     The name with each word of a family put as the family (<c>LEFTWARDS ARROW</c> → <c>#1 ARROW</c>); null when no word of the name is in a family
    ///     (nothing can be related to it by name). Words are separated by spaces and hyphens, which are kept (LEFT-POINTING is not LEFT POINTING).
    /// </summary>
    public static string? Signature(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        var  sb    = new System.Text.StringBuilder(name.Length);
        bool any   = false;
        int  start = 0;
        string upper = name.Trim().ToUpperInvariant();
        for (int i = 0; i <= upper.Length; i++)
        {
            if (i < upper.Length && upper[i] is not (' ' or '-')) continue;

            string word = upper[start..i];
            if (FamilyOf.TryGetValue(word, out int family))
            {
                sb.Append('#').Append(family);
                any = true;
            }
            else sb.Append(word);

            if (i < upper.Length) sb.Append(upper[i]);
            start = i + 1;
        }

        return any ? sb.ToString() : null;
    }

    /// <summary>Whether two names differ only by words of the same families (a name is not related to itself).</summary>
    public static bool AreRelated(string? a, string? b)
    {
        return !string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase) && Signature(a) is { } sa && sa == Signature(b);
    }
}

public sealed partial class UnicodeDatabase
{
    private Dictionary<string, List<int>>? _bySignature; // built the first time it is asked for (two threads at once only build it twice)

    /// <summary>
    ///     The characters related to one by name (see <see cref="RelatedNames" />), in code point order, without the character itself; empty when its
    ///     name has no word of a family. Only characters with names of their own take part (not ideographs or Hangul syllables).
    /// </summary>
    public IReadOnlyList<int> FindRelated(int codePoint)
    {
        var record = FindRecord(codePoint);
        if (record is not { Rule: NameRule.Literal } || RelatedNames.Signature(record.NameOf(codePoint)) is not { } signature) return [];

        var index = _bySignature ??= BuildSignatureIndex();
        return index.TryGetValue(signature, out var all) ? all.Where(cp => cp != codePoint).ToList() : [];
    }

    private Dictionary<string, List<int>> BuildSignatureIndex()
    {
        var index = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var r in _records)
        {
            if (r.Rule != NameRule.Literal) continue;

            for (int cp = r.Start; cp <= r.End; cp++)
            {
                if (RelatedNames.Signature(r.NameOf(cp)) is not { } signature) continue;

                if (!index.TryGetValue(signature, out var list)) index[signature] = list = [];
                list.Add(cp);
            }
        }

        return index;
    }
}
