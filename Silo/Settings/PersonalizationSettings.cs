using Newtonsoft.Json;

namespace Silo.Settings;

// The values behind Settings ▸ User Settings ▸ Display Preferences and Personalization, kept in %APPDATA%\Silo
// (UserSettings.Display, UserSettings.Personalization). A Personalization can also be copied into a Silo, as the
// person's own there or as the Silo's defaults for everyone (UserSettings.SiloPersonalization / SiloDefaultPersonalization),
// which Stored<T> reads by adding to the collections a new one already holds -- so the collections start empty, and a
// default is computed where the value is used instead.

/// <summary>Settings ▸ User Settings ▸ Display Preferences: what is shown, beyond the authoring and developer switches.</summary>
public sealed class DisplayPreferences
{
    /// <summary>Show an object's full name (with its path or qualifier) rather than its short one.</summary>
    public bool ShowFullNames { get; set; }

    /// <summary>Show Copy as URI in the menus of every object that has one, not only where it is the main copy.</summary>
    public bool AlwaysShowCopyAsUri { get; set; } = true;

    /// <summary>Show Copy Name in the menus of every object, not only where it is the main copy.</summary>
    public bool AlwaysShowCopyName { get; set; } = true;

    // authoring (Author level)
    public bool ShowObjectTypeNames        { get; set; } = true;
    public bool ShowDataBindingIndicator   { get; set; } = true;
    public bool ShowBindableAdornments     { get; set; } = true;
    public bool ShowActionBindingIndicator { get; set; } = true;
}

/// <summary>A font and colours the person chose for some parts of the app; each part is used only while it is switched on.</summary>
public sealed class DisplayProfile
{
    /// <summary>The parts of the app the profile can apply to, in the order they are listed.</summary>
    public static IReadOnlyList<string> Targets { get; } =
        ["Explorer Pane", "Terminal", "Property Pages", "Table Editor", "Default Lab Panes", "Diagram Editor"];

    /// <summary>The parts it does not apply to.</summary>
    public List<string> NotAppliedTo { get; set; } = [];

    public bool UseFontFace   { get; set; }
    public bool UseFontSize   { get; set; }
    public bool UseFontWeight { get; set; }
    public bool UseFontStyle  { get; set; }
    public bool UseForeground { get; set; }
    public bool UseBackground { get; set; }

    public string FontFace   { get; set; } = "Segoe UI";
    public double FontSize   { get; set; } = 12;
    public string FontWeight { get; set; } = "Normal";
    public string FontStyle  { get; set; } = "Normal";

    /// <summary>The text colour, <c>#RRGGBB</c>; empty for the theme's.</summary>
    public string Foreground { get; set; } = string.Empty;

    /// <summary>The background colour, <c>#RRGGBB</c>; empty for the theme's.</summary>
    public string Background { get; set; } = string.Empty;

    public bool AppliesTo(string target) => !NotAppliedTo.Contains(target);

    public void SetAppliesTo(string target, bool on)
    {
        NotAppliedTo.Remove(target);
        if (!on) NotAppliedTo.Add(target);
    }
}

/// <summary>One quantity on App ▸ User Prefs ▸ Units, and the units it can be shown in.</summary>
/// <param name="Name">What is measured: Length, Mass...</param>
/// <param name="Options">The choices, as they are listed; the first is the default unless <paramref name="Default" /> says otherwise.</param>
/// <param name="Default">The default choice.</param>
/// <param name="Per">For a rate (velocity, acceleration): the units of time it can be per; null for a plain quantity.</param>
/// <param name="PerDefault">The default unit of time.</param>
/// <param name="Squared">Whether the unit of time is squared (acceleration).</param>
public sealed record UnitQuantity(string Name, IReadOnlyList<string> Options, string Default, IReadOnlyList<string>? Per = null,
                                  string? PerDefault = null, bool Squared = false);

/// <summary>App ▸ User Prefs ▸ Units: the unit each kind of quantity is shown in, and how numbers are written.</summary>
public sealed class UnitSettings
{
    private static readonly string[] Distances = ["Meters", "Kilometers", "Centimeters", "Millimeters", "Miles", "Yards", "Feet", "Inches", "Nautical Miles"];
    private static readonly string[] Times     = ["Second", "Minute", "Hour", "Day"];

    /// <summary>Every quantity, in the order it is listed.</summary>
    public static IReadOnlyList<UnitQuantity> Quantities { get; } =
    [
        new("Length", ["Meter (m)", "Kilometer (km)", "Centimeter (cm)", "Millimeter (mm)", "Mile (mi)", "Yard (yd)", "Foot (ft)", "Inch (in)"], "Meter (m)"),
        new("Mass", ["Kilogram (kg)", "Gram (g)", "Milligram (mg)", "Tonne (t)", "Pound (lb)", "Ounce (oz)", "Stone (st)"], "Kilogram (kg)"),
        new("Volume", ["Liters (L)", "Milliliters (mL)", "Cubic Meters (m³)", "US Gallons (gal)", "Imperial Gallons (gal)", "US Fluid Ounces (fl oz)"], "Liters (L)"),
        new("Time", ["Seconds (s)", "Milliseconds (ms)", "Minutes (min)", "Hours (h)", "Days (d)"], "Seconds (s)"),
        new("Velocity", Distances, "Miles", Times, "Hour"),
        new("Acceleration", Distances, "Meters", Times, "Second", true),
        new("Brightness", ["Lumens (lm)", "Candela (cd)", "Lux (lx)", "Nits (cd/m²)"], "Lumens (lm)"),
        new("Amplitude", ["Decibels (dB)", "Linear (×)", "Nepers (Np)"], "Decibels (dB)"),
        new("Density", ["Grams/Deciliter (g/dL)", "Kilograms/Cubic Meter (kg/m³)", "Grams/Cubic Centimeter (g/cm³)", "Pounds/Cubic Foot (lb/ft³)"],
            "Grams/Deciliter (g/dL)"),
        new("Voltage", ["Volts (V)", "Millivolts (mV)", "Kilovolts (kV)"], "Volts (V)"),
        new("Current", ["Amperes (A)", "Milliamperes (mA)", "Microamperes (µA)"], "Amperes (A)"),
        new("DC Power", ["Watts (W)", "Milliwatts (mW)", "Kilowatts (kW)", "Horsepower (hp)"], "Watts (W)"),
        new("AC Power", ["Kilovolt-Amperes (kVA)", "Volt-Amperes (VA)", "Kilowatts (kW)"], "Kilovolt-Amperes (kVA)"),
        new("Inductance", ["Henry (H)", "Millihenry (mH)", "Microhenry (µH)"], "Henry (H)"),
        new("Frequency", ["Hertz (Hz)", "Kilohertz (kHz)", "Megahertz (MHz)", "Gigahertz (GHz)", "RPM"], "Hertz (Hz)"),
        new("Data Storage", ["Gigabyte (GB)", "Gibibyte (GiB)", "Megabyte (MB)", "Mebibyte (MiB)", "Terabyte (TB)", "Tebibyte (TiB)", "Bytes (B)", "Automatic"],
            "Gigabyte (GB)"),
        new("Data Transfer", ["Gigabyte (GB)", "Gibibyte (GiB)", "Megabyte (MB)", "Mebibyte (MiB)", "Terabyte (TB)", "Bytes (B)", "Automatic"], "Gigabyte (GB)"),
        new("Data Rate", ["Mebibytes per Second (MiB/s)", "Megabytes per Second (MB/s)", "Megabits per Second (Mbps)", "Gigabits per Second (Gbps)",
                          "Kilobytes per Second (KB/s)", "Automatic"], "Mebibytes per Second (MiB/s)"),
        new("Counts & Quantities", ["Locale Format (N0)", "Plain (0)", "Abbreviated (1.2K)"], "Locale Format (N0)"),
        new("Other Decimal Numbers", ["Standard Format (0)", "Locale Format (N)", "Scientific (E)", "Fixed, 2 places (F2)"], "Standard Format (0)"),
        new("Hexadecimal Numbers", ["'0x' Prefix", "'$' Prefix", "'h' Suffix", "'&H' Prefix", "No Prefix"], "'0x' Prefix"),
        new("Octal Numbers", ["'0' Prefix", "'0o' Prefix", "'o' Suffix", "No Prefix"], "'0' Prefix"),
        new("Binary Numbers", ["'%' Prefix", "'0b' Prefix", "'b' Suffix", "No Prefix"], "'%' Prefix")
    ];

    /// <summary>Quantity name (or <c>name.Per</c> for a rate's unit of time) -> the choice, where it differs from the default.</summary>
    public Dictionary<string, string> Choices { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string Get(UnitQuantity q)    => Choices.TryGetValue(q.Name,          out var v) && q.Options.Contains(v) ? v : q.Default;
    public string GetPer(UnitQuantity q) => Choices.TryGetValue(q.Name + ".Per", out var v) && q.Per?.Contains(v) == true ? v : q.PerDefault ?? string.Empty;

    public void Set(UnitQuantity q, string value)    => Choose(q.Name,          value, q.Default);
    public void SetPer(UnitQuantity q, string value) => Choose(q.Name + ".Per", value, q.PerDefault);

    private void Choose(string key, string value, string? fallback)
    {
        if (value == fallback) Choices.Remove(key);
        else Choices[key] = value;
    }

    /// <summary>The symbol of a rate: <c>mph</c>, <c>km/h</c>, <c>m/s²</c>.</summary>
    public static string RateSymbol(string distance, string time, bool squared)
    {
        string d = distance switch
                   {
                       "Meters"         => "m",
                       "Kilometers"     => "km",
                       "Centimeters"    => "cm",
                       "Millimeters"    => "mm",
                       "Miles"          => "mi",
                       "Yards"          => "yd",
                       "Feet"           => "ft",
                       "Inches"         => "in",
                       "Nautical Miles" => "nmi",
                       _                => distance
                   };
        string t = time switch
                   {
                       "Second" => "s",
                       "Minute" => "min",
                       "Hour"   => "h",
                       "Day"    => "d",
                       _        => time
                   };

        if (squared) return $"{d}/{t}²";
        return (d, t) switch
               {
                   ("mi", "h")  => "mph",
                   ("nmi", "h") => "kn",
                   ("ft", "s")  => "fps",
                   _            => $"{d}/{t}"
               };
    }
}

/// <summary>One kind of file on App ▸ User Prefs ▸ External Apps.</summary>
/// <param name="Group">The heading it is listed under.</param>
/// <param name="Name">What it is called there.</param>
/// <param name="Extension">The extension Windows' default program is looked up by (<c>.json</c>).</param>
/// <param name="Extensions">Every extension it covers.</param>
public sealed record ExternalAppKind(string Group, string Name, string Extension, IReadOnlyList<string> Extensions);

/// <summary>App ▸ User Prefs ▸ External Apps: the program each kind of file is opened with outside Silo.</summary>
public sealed class ExternalAppSettings
{
    /// <summary>Every kind of file, in the order it is listed.</summary>
    public static IReadOnlyList<ExternalAppKind> Kinds { get; } =
    [
        new("Linear, Scalar", "Text Files", ".txt", [".txt", ".log", ".md"]),
        new("Structured (Object, Array, Tree)", "JSON Files", ".json", [".json", ".jsonc"]),
        new("Structured (Object, Array, Tree)", "YAML Files", ".yaml", [".yaml", ".yml"]),
        new("Structured (Object, Array, Tree)", "XML Files", ".xml", [".xml", ".xsd", ".xslt"]),
        new("Tabular", "CSV Files", ".csv", [".csv"]),
        new("Tabular", "TSV Files", ".tsv", [".tsv", ".tab"]),
        new("Script", "PowerShell", ".ps1", [".ps1", ".psm1", ".psd1"]),
        new("Script", "JavaScript", ".js", [".js", ".mjs", ".cjs"]),
        new("Script", "TypeScript", ".ts", [".ts", ".mts", ".cts"]),
        new("Script", "Batch Files", ".bat", [".bat", ".cmd"]),
        new("Script", "VBScript", ".vbs", [".vbs"]),
        new("Script", "C# Script", ".csx", [".csx"]),
        new("Script", "F# Script", ".fsx", [".fsx"])
    ];

    /// <summary>Kind name -> the full path of the program that opens it; a kind that is not here opens with Windows' default.</summary>
    public Dictionary<string, string> Programs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The program chosen for a file, by its extension; null for Windows' default.</summary>
    public string? ProgramFor(string path)
    {
        string ext = System.IO.Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext)) return null;

        var kind = Kinds.FirstOrDefault(k => k.Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase));
        return kind is not null && Programs.TryGetValue(kind.Name, out var program) && !string.IsNullOrWhiteSpace(program) ? program : null;
    }
}

/// <summary>One place on App ▸ User Prefs ▸ System Paths: a folder of the person's and, for some, one shared by everyone on the computer.</summary>
public sealed record SystemPath(string Name, string UserPath, string? MachinePath)
{
    /// <summary>The folders, with <c>~</c> and environment variables expanded.</summary>
    [JsonIgnore]
    public IEnumerable<string> Expanded => new[] { UserPath, MachinePath }.OfType<string>().Select(Expand);

    public static string Expand(string path)
    {
        if (path.StartsWith('~')) path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
        return Environment.ExpandEnvironmentVariables(path);
    }
}

/// <summary>Settings ▸ User Settings ▸ Personalization.</summary>
public sealed class PersonalizationSettings
{
    /// <summary>The folders Silo looks in, in the order they are listed.</summary>
    public static IReadOnlyList<SystemPath> Paths { get; } =
    [
        new("Data Specifications", @"~\.Silo\DataSpecs", @"%ProgramData%\Silo\DataSpecs"),
        new("Universal Package Cache", @"~\.Silo\Pkg\Univ", @"%ProgramData%\Silo\Pkg\U"),
        new("Roaming User Preferences", @"%APPDATA%\Silo", null),
        new("Extensions", @"~\.Silo\Extensions", null),
        new("Auto-Load Modules", @"~\.Silo\AutoLoad", null)
    ];

    /// <summary>The Silo file formats a new Silo can be written in.</summary>
    public static IReadOnlyList<string> FileFormats { get; } = ["Simple", "Scaled"];

    /// <summary>The font and colours of the parts of the app it is applied to.</summary>
    public DisplayProfile Profile { get; set; } = new();

    /// <summary>Item kind or value kind -> its colour (<c>#RRGGBB</c>); a kind that is not here has the theme's.</summary>
    public Dictionary<string, string> Colors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // App ▸ View ▸ Layouts
    public bool SaveWindowPosition { get; set; } = true;
    public bool SaveWindowState    { get; set; } = true;
    public bool SavePaneLayouts    { get; set; } = true;
    public bool SaveFloatingPanes  { get; set; } = true;
    public bool ForceOnScreen      { get; set; } = true;

    public UnitSettings        Units        { get; set; } = new();
    public ExternalAppSettings ExternalApps { get; set; } = new();

    /// <summary>The <see cref="Paths" /> Silo does not look in.</summary>
    public List<string> PathsOff { get; set; } = [];

    // Silo ▸ User Prefs (the Silo architecture)
    public bool   UseDefaultTemplate     { get; set; } = true;
    public string DefaultTemplate        { get; set; } = Silo.Contracts.Core.DefaultNewSiloDialog.BlankName;
    public bool   UseDefaultFileFormat   { get; set; } = true;
    public string DefaultFileFormat      { get; set; } = "Simple";
    public bool   UseScalingThreshold    { get; set; } = true;
    public int    ScalingThresholdMb     { get; set; } = 85;

    public bool IsPathOn(string name) => !PathsOff.Contains(name);

    public void SetPathOn(string name, bool on)
    {
        PathsOff.Remove(name);
        if (!on) PathsOff.Add(name);
    }
}
