using System.Windows.Media;

namespace Silo.Design;

/// <summary>
///     The accent of the two-tone icons in <c>Resources/Paths.xaml</c>. A two-tone icon "Icon042Name" has the parts its source SVG drew
///     in purple (#7738c8) also as "Icon042Name.Accent". That purple is a placeholder, not a colour: an <c>AppIcon</c> draws the accent
///     in <see cref="BrushProperty" /> when something (a badge, a label) set one on it or on a container, and otherwise in a colour of
///     the project palette. The palette is spread over all the two-tone icons in the order of their keys (<see cref="ForPosition" />),
///     so each gets its own colour: spread over the numbers in the keys instead, the many icons numbered 001 to 050 all came out red.
/// </summary>
public static class IconAccents
{
    /// <summary>What an icon's accent geometry is keyed by: the icon's own key with this after it.</summary>
    public const string Suffix = ".Accent";

    /// <summary>
    ///     The colour to draw the accents in, instead of the palette's: set it on an icon, or on anything holding icons (it is
    ///     inherited), to make the accents match a badge or a label. Null (the default) leaves each accent its palette colour.
    /// </summary>
    public static readonly DependencyProperty BrushProperty =
        DependencyProperty.RegisterAttached("Brush", typeof(Brush), typeof(IconAccents),
                                            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The canonical project colours, from the first two-tone icon to the last.</summary>
    public static readonly Color[] Palette =
    [
        Color.FromRgb(0xFF, 0x99, 0x99), Color.FromRgb(0xFF, 0x33, 0x33), Color.FromRgb(0xFF, 0xAF, 0x25), Color.FromRgb(0xFF, 0xFF, 0x33),
        Color.FromRgb(0x99, 0xFF, 0x99), Color.FromRgb(0x99, 0xFF, 0xFF), Color.FromRgb(0x66, 0xB2, 0xFF), Color.FromRgb(0x33, 0x33, 0xFF),
        Color.FromRgb(0x7F, 0x00, 0xFF), Color.FromRgb(0xFF, 0x00, 0xFF), Color.FromRgb(0xFF, 0x00, 0x80)
    ];

    private static Dictionary<Geometry, TwoTone>? _byIcon;

    public static Brush? GetBrush(DependencyObject element) => (Brush?)element.GetValue(BrushProperty);

    public static void SetBrush(DependencyObject element, Brush? value) => element.SetValue(BrushProperty, value);

    /// <summary>The palette colour at <paramref name="position" /> (0 the first colour, 1 the last): a straight blend of the two around it.</summary>
    public static Color ForPosition(double position)
    {
        double t = Math.Clamp(position, 0, 1) * (Palette.Length - 1);
        int    i = Math.Min((int)t, Palette.Length - 2);
        double f = t - i;
        Color  a = Palette[i], b = Palette[i + 1];

        static byte Mix(byte x, byte y, double f) => (byte)Math.Round(x + (y - x) * f);
        return Color.FromRgb(Mix(a.R, b.R, f), Mix(a.G, b.G, f), Mix(a.B, b.B, f));
    }

    /// <summary>The two tones of an icon geometry from the app's resources; null for an icon with no accent.</summary>
    public static TwoTone? Of(Geometry? icon)
    {
        if (icon is null || Application.Current is not { } app) return null;

        // not kept while empty: asked before the app's dictionaries are merged, a later ask finds them
        var index = _byIcon ?? Index(app.Resources);
        if (index.Count > 0) _byIcon = index;
        return index.GetValueOrDefault(icon);
    }

    // the geometries of the icons with an accent, found once (a resource dictionary hands out the same instance for a key every time),
    // each given its place on the palette by its rank among them
    private static Dictionary<Geometry, TwoTone> Index(ResourceDictionary resources)
    {
        var found = new Dictionary<Geometry, (string Key, Geometry Accent)>(ReferenceEqualityComparer.Instance);

        void Add(ResourceDictionary dictionary)
        {
            foreach (object key in dictionary.Keys)
            {
                if (key is not string accentKey || !accentKey.EndsWith(Suffix, StringComparison.Ordinal)) continue;

                string iconKey = accentKey[..^Suffix.Length];
                if (dictionary[iconKey] is Geometry icon && dictionary[accentKey] is Geometry accent) found.TryAdd(icon, (iconKey, accent));
            }

            foreach (var merged in dictionary.MergedDictionaries) Add(merged);
        }

        Add(resources);

        var ranked = found.OrderBy(f => f.Value.Key, StringComparer.Ordinal).ToList();
        var index  = new Dictionary<Geometry, TwoTone>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < ranked.Count; i++)
        {
            var brush = new SolidColorBrush(ForPosition(ranked.Count > 1 ? i / (double)(ranked.Count - 1) : 0));
            brush.Freeze();
            index[ranked[i].Key] = new TwoTone(ranked[i].Key, ranked[i].Value.Accent, brush);
        }
        return index;
    }
}

/// <summary>An icon split in two: the body (drawn in the text colour) and the accent (in the accent colour), and its palette colour.</summary>
public sealed class TwoTone(Geometry icon, Geometry accent, Brush paletteBrush)
{
    private Geometry? _body;

    /// <summary>The whole icon: its bounds are what both parts are scaled by, so the accent stays where it belongs.</summary>
    public Geometry Icon { get; } = icon;

    public Geometry Accent { get; } = accent;

    /// <summary>The icon's own colour on the palette (<see cref="IconAccents.ForPosition" />), for when nothing gives its accent one.</summary>
    public Brush PaletteBrush { get; } = paletteBrush;

    /// <summary>The icon without its accent (made on first use): drawing the whole icon under the accent left a dark fringe around it.</summary>
    public Geometry Body
    {
        get
        {
            if (_body is null)
            {
                var size = Icon.Bounds;
                double tolerance = Math.Max(size.Width, size.Height) / 1000;
                _body = Geometry.Combine(Icon, Accent, GeometryCombineMode.Exclude, null, tolerance, ToleranceType.Absolute);
                _body.Freeze();
            }
            return _body;
        }
    }
}
