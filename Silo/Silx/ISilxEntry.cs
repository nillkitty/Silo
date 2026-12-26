using Silo.Model;

namespace Silo.Silx;

/// <summary>
///     Program code that takes over the start of a Silx. Put a class implementing this in an assembly under the package's
///     <c>assemblies/</c> folder and name it in the manifest (<c>code.entryType</c>). When the person agrees to run the code,
///     Silo calls <see cref="RunAsync" /> instead of doing what the manifest says; the entry decides whether the document
///     opens, what is shown, or does something else entirely. <see cref="SilxContext.RunDefaultAsync" /> does what the
///     manifest says, for an entry that only adds to it.
/// </summary>
/// <remarks>
///     Called on the UI thread, with a public parameterless constructor. The Silx process ends when its last window
///     closes; an entry that shows nothing should call <see cref="SilxContext.Exit" /> when it is done.
/// </remarks>
public interface ISilxEntry
{
    Task RunAsync(SilxContext context);
}

/// <summary>What a Silx's entry code can do with its host.</summary>
public sealed class SilxContext
{
    private readonly SilxRuntime _runtime;

    internal SilxContext(SilxRuntime runtime)
    {
        _runtime = runtime;
    }

    public SilxManifest Manifest => _runtime.Package.Manifest;

    /// <summary>The <c>.silx</c> file being run.</summary>
    public string PackagePath => _runtime.Package.PackagePath;

    /// <summary>Where the package was extracted (deleted when the Silx exits).</summary>
    public string PackageDirectory => _runtime.Package.Directory;

    /// <summary>The package's <c>app/</c> folder, extracted.</summary>
    public string AppDirectory => _runtime.Package.AppDirectory;

    /// <summary>The extracted Silo document, or null when the package has none.</summary>
    public string? DocumentPath => _runtime.Package.DocumentPath;

    /// <summary>Opens the package's Silo document in Silo's main window (creating the window). Null when there is none, or it failed.</summary>
    public Task<OpenSilo?> OpenDocumentAsync() => _runtime.OpenDocumentAsync();

    /// <summary>Shows the manifest's experience (or <paramref name="experience" /> instead) and returns its window; null when there is none to show.</summary>
    public SilxWindow? ShowExperience(SilxExperience? experience = null) => _runtime.ShowExperience(experience ?? Manifest.Experience);

    /// <summary>Shows any WPF content as a lightbox, window or fullscreen experience.</summary>
    public SilxWindow Show(UIElement content, SilxExperienceKind kind, double width = 960, double height = 600, string? title = null)
    {
        var w = new SilxWindow(content, kind, title ?? Manifest.DisplayTitle, width, height, SilxWindow.BrushOf(Manifest.Experience.Background));
        w.Show();
        return w;
    }

    /// <summary>Does what the manifest says: opens the document if it asks for that, and shows the experience.</summary>
    public Task RunDefaultAsync() => _runtime.RunDefaultAsync();

    /// <summary>Ends the Silx (its windows close).</summary>
    public void Exit() => Application.Current.Shutdown();
}
