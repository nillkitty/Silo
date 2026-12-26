using System.Text.Json;
using System.Text.Json.Serialization;

namespace Silo.Silx;

/// <summary>How a Silx presents itself when it is run.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SilxExperienceKind
{
    /// <summary>No experience of its own: just the document (or the entry code's own windows).</summary>
    None,

    /// <summary>A borderless box over a dimmed screen, for showing something off; Escape or a click outside closes it.</summary>
    Lightbox,

    /// <summary>An ordinary, resizable window.</summary>
    Window,

    /// <summary>The whole screen, borderless (a game); F11 switches to a window and back.</summary>
    Fullscreen
}

/// <summary>The interactive part of a Silx: what is shown, and how.</summary>
public sealed class SilxExperience
{
    public SilxExperienceKind Kind { get; set; } = SilxExperienceKind.None;

    /// <summary>
    ///     The file to show, relative to the package's <c>app/</c> folder: a web page (<c>index.html</c>, the usual case, for a
    ///     demo or a 2D game on a canvas), an image, a video, or a <c>.drawio</c> diagram.
    /// </summary>
    public string Entry { get; set; } = "index.html";

    /// <summary>The window title (also the lightbox's caption); null uses the Silx's title.</summary>
    public string? Title { get; set; }

    /// <summary>Size of the lightbox or window, in device-independent pixels.</summary>
    public int Width { get; set; } = 960;

    public int Height { get; set; } = 600;

    /// <summary>The colour behind the content (CSS / WPF colour text), shown while it loads and around images.</summary>
    public string Background { get; set; } = "#000000";

    /// <summary>Escape closes the experience. A game that uses Escape itself turns this off (Alt+F4 always closes).</summary>
    public bool EscapeCloses { get; set; } = true;
}

/// <summary>Program code a Silx carries: .NET assemblies under <c>assemblies/</c> and the type that takes over its start.</summary>
public sealed class SilxCode
{
    /// <summary>The full name of a type that implements <see cref="ISilxEntry" />, in one of the package's assemblies.</summary>
    public string EntryType { get; set; } = "";
}

/// <summary>
///     <c>silx.json</c>, the manifest at the root of a <c>.silx</c> package. The package is a zip:
///     <code>
///     silx.json            this manifest
///     silo/&lt;name&gt;.silo     the Silo document, as it was when it was published
///     app/...              the experience's files (optional)
///     assemblies/...       program code (optional; runs only once the person trusts the file)
///     </code>
/// </summary>
public sealed class SilxManifest
{
    public const string FileName      = "silx.json";
    public const string SiloFolder    = "silo/";
    public const string AppFolder     = "app/";
    public const string CodeFolder    = "assemblies/";
    public const int    CurrentFormat = 1;

    public int Format { get; set; } = CurrentFormat;

    /// <summary>Stays the same across publishes of one Silo; keeps the experience's saved data (local storage) its own.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string  Title       { get; set; } = "";
    public string? Author      { get; set; }
    public string? Description { get; set; }

    public DateTime PublishedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>The Silo document inside the package (<c>silo/name.silo</c>); null for a Silx without one.</summary>
    public string? Silo { get; set; }

    /// <summary>Open the document in Silo's main window when the Silx runs (entry code may still decide otherwise).</summary>
    public bool OpenDocument { get; set; }

    public SilxExperience Experience { get; set; } = new();

    public SilxCode? Code { get; set; }

    internal static readonly JsonSerializerOptions Json = new()
                                                         {
                                                             WriteIndented          = true,
                                                             PropertyNamingPolicy   = JsonNamingPolicy.CamelCase,
                                                             DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                                                             Converters             = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
                                                         };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static SilxManifest Parse(string json) =>
        JsonSerializer.Deserialize<SilxManifest>(json, Json) ?? throw new InvalidDataException("The Silx manifest is empty.");

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? "Silx" : Title;
}
