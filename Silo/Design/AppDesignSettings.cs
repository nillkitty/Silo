using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Silo.Design;

/// <summary>
///     Runtime-adjustable, persisted "how the app is built" values - the things a design menu
///     (see <see cref="DesignMenu"/>) lets an Author (or higher) tweak live instead of them
///     being buried as literals in XAML/code. Follows the same single-instance,
///     load-on-startup, save-on-change shape as <see cref="Silo.Theming.AppTheme"/>; see that
///     class's remarks for the underlying rationale.
/// </summary>
/// <remarks>
///     Each property here is meant to be bound from exactly one place: an implicit
///     <c>Style</c> setter (see the <c>AppIcon</c> style in <c>App.xaml</c> for
///     <see cref="IconSize"/>) so every instance of the thing it controls updates live and in
///     lockstep the moment a design-menu slider changes it, with no per-instance wiring. Adding
///     a new tunable here is: add the property (with the same clamp-and-notify shape as
///     <see cref="IconSize"/>), bind a Style setter to it, and give some element a
///     <see cref="DesignMenuItem.Slider"/> that calls its setter.
/// </remarks>
public sealed class AppDesignSettings : INotifyPropertyChanged
{
    public static AppDesignSettings Instance { get; } = new();

    private static readonly string SettingsFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Silo", "designsettings.json");

    private AppDesignSettings()
    {
    }

    /// <summary>
    ///     The <c>Viewbox</c> size (in DIPs) every <c>AppIcon</c> renders at, unless a specific
    ///     instance was given an explicit <c>Size=</c> in its markup (see
    ///     <c>AppIconExtension</c>). 24 matches what every icon in the app already rendered at
    ///     before this became adjustable.
    /// </summary>
    public double IconSize
    {
        get;
        set
        {
            double clamped = Math.Clamp(value, 10, 96);
            if (Math.Abs(field - clamped) < 0.01) return;
            field = clamped;
            _save();
            OnPropertyChanged();
        }
    } = 24;

    /// <summary>Loads the last-saved settings (falling back to the defaults above for anything missing or corrupt). Call once, early in startup.</summary>
    /// <summary>
    ///     The size of the icons in the Explorer tree (the default for every node; a node's own override, set from its
    ///     design menu, still wins). Separate from <see cref="IconSize" />, which is the left rail's.
    /// </summary>
    public double ExplorerIconSize
    {
        get;
        set
        {
            double clamped = Math.Clamp(value, 10, 96);
            if (Math.Abs(field - clamped) < 0.01) return;
            field = clamped;
            _save();
            OnPropertyChanged();
        }
    } = 16;

    /// <summary>
    ///     The size of the icons in the icon grids (the Icon Editor, Change Icon...): their zoom. The tiles grow with the icon,
    ///     so an icon always has room.
    /// </summary>
    public double PickerIconSize
    {
        get;
        set
        {
            double clamped = Math.Clamp(value, 12, 96);
            if (Math.Abs(field - clamped) < 0.01) return;
            field = clamped;
            _save();
            OnPropertyChanged();
        }
    } = 24;

    /// <summary>
    ///     Leave out the Silo's counted folders that hold nothing -- "Notebooks (0)", "Keypairs (0)" and the like -- so the
    ///     Explorer shows only what the Silo has. Their New commands stay on the Silo > New menu. Default: true.
    /// </summary>
    public bool HideEmptyCountedFolders
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _save();
            OnPropertyChanged();
        }
    } = true;

    /// <summary>
    ///     List an enum's values under it in the Explorer (View > Show Enum Members). Off, an enum is a leaf and its values are
    ///     in its editor. Default: false.
    /// </summary>
    public bool ShowEnumMembers
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _save();
            OnPropertyChanged();
        }
    }

    /// <summary>The Explorer's view (see <c>ExplorerViewPresets</c>): "grouped" or "flat".</summary>
    public string ExplorerViewId
    {
        get;
        set
        {
            string id = string.IsNullOrWhiteSpace(value) ? "grouped" : value;
            if (field == id) return;
            field = id;
            _save();
            OnPropertyChanged();
        }
    } = "grouped";

    public static void Apply()
    {
        try
        {
            if (File.Exists(SettingsFile) &&
                JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(SettingsFile)) is { } snapshot)
            {
                if (snapshot.IconSize is { } iconSize) Instance.IconSize = iconSize;
                if (snapshot.ExplorerIconSize is { } explorerIconSize) Instance.ExplorerIconSize = explorerIconSize;
                if (snapshot.PickerIconSize is { } pickerIconSize) Instance.PickerIconSize = pickerIconSize;
                if (snapshot.ExplorerViewId is { } viewId) Instance.ExplorerViewId = viewId;
                if (snapshot.HideEmptyCountedFolders is { } hideEmpty) Instance.HideEmptyCountedFolders = hideEmpty;
                if (snapshot.ShowEnumMembers is { } enumMembers) Instance.ShowEnumMembers = enumMembers;
            }
        }
        catch
        {
            /* corrupt or unreadable settings file - the defaults above still apply */
        }
    }

    private void _save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new Snapshot { IconSize = IconSize, ExplorerIconSize = ExplorerIconSize, PickerIconSize = PickerIconSize, ExplorerViewId = ExplorerViewId, HideEmptyCountedFolders = HideEmptyCountedFolders, ShowEnumMembers = ShowEnumMembers }));
        }
        catch
        {
            /* persistence is best-effort; the app still runs fine without it */
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private sealed class Snapshot
    {
        public double? IconSize { get; set; }

        public double? ExplorerIconSize { get; set; }

        public double? PickerIconSize { get; set; }

        public string? ExplorerViewId { get; set; }

        public bool? HideEmptyCountedFolders { get; set; }

        public bool? ShowEnumMembers { get; set; }
    }
}
