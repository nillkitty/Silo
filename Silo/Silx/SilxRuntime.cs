using System.Reflection;
using System.Runtime.Loader;
using System.Windows.Controls;
using Serilog;
using Silo.Drawio.Host;
using Silo.Drawio.Mx;
using Silo.Drawio.Options;
using Silo.Model;

namespace Silo.Silx;

/// <summary>
///     Runs a <c>.silx</c> file (a <see cref="Hosting.LaunchMode.Silx" /> process): extracts it, and then either hands the start
///     to its entry code (<see cref="ISilxEntry" />, only once the person trusts the file) or does what the manifest says --
///     open the Silo inside in the main window, and/or show the experience. With <c>/NORUN</c> nothing runs: just the Silo
///     inside is opened, for a look at what the Silx carries.
/// </summary>
public sealed class SilxRuntime
{
    private readonly ILogger _log = Log.ForContext<SilxRuntime>();

    private SilxRuntime(SilxPackage package)
    {
        Package = package;
    }

    public SilxPackage Package { get; }

    /// <summary>The runtime of this process, once a Silx is running in it.</summary>
    public static SilxRuntime? Current { get; private set; }

    /// <summary>Starts the Silx at <paramref name="path" />. The process ends when the last window closes (or at once if nothing was shown).</summary>
    public static async Task StartAsync(string path, bool noRun)
    {
        var app = Application.Current;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown; // prompts come and go before the first real window

        SilxPackage package;
        try
        {
            package = SilxPackage.Open(path);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Opening the Silx {path} failed", path);
            MessageBox.Show($"The Silx could not be opened:\n{path}\n\n{ex.Message}", AppIdentity.AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            app.Shutdown(1);
            return;
        }

        var runtime = Current = new SilxRuntime(package);
        app.Exit += (_, _) => package.Dispose();

        try
        {
            if (noRun)
            {
                if (await runtime.OpenDocumentAsync() is null)
                    MessageBox.Show($"\"{package.Manifest.DisplayTitle}\" has no Silo inside.", AppIdentity.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (package.HasCode && package.Manifest.Code is { EntryType.Length: > 0 } code && SilxTrust.Confirm(package))
            {
                var entry = runtime.LoadEntry(code.EntryType);
                await entry.RunAsync(new SilxContext(runtime));
            }
            else
            {
                await runtime.RunDefaultAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Running the Silx {path} failed", path);
            MessageBox.Show($"\"{package.Manifest.DisplayTitle}\" failed to start:\n\n{ex.Message}", AppIdentity.AppName, MessageBoxButton.OK,
                            MessageBoxImage.Error);
        }

        // from here on the process lives as long as its windows do
        if (app.Windows.Count == 0) app.Shutdown();
        else app.ShutdownMode = ShutdownMode.OnLastWindowClose;
    }

    /// <summary>Opens the document if the manifest asks for it, and shows the experience. Neither: the document opens anyway, so the Silx shows something.</summary>
    internal async Task RunDefaultAsync()
    {
        var m           = Package.Manifest;
        bool experience = m.Experience.Kind != SilxExperienceKind.None;

        if (m.OpenDocument || !experience) await OpenDocumentAsync();
        if (experience) ShowExperience(m.Experience);
    }

    /// <summary>Opens the package's Silo in the main window, making that window if this process has none yet.</summary>
    internal async Task<OpenSilo?> OpenDocumentAsync()
    {
        if (Package.DocumentPath is not { } doc) return null;

        if (Application.Current.MainWindow is not global::Silo.MainWindow main)
        {
            main = new global::Silo.MainWindow();
            Application.Current.MainWindow = main;
            main.Show();
        }

        main.Activate();
        return await Commanding.OpenSiloCommand.OpenPathAsync(doc);
    }

    /// <summary>Shows an experience; null when it has nothing to show (no kind, or its entry file is missing).</summary>
    internal SilxWindow? ShowExperience(SilxExperience experience)
    {
        if (experience.Kind == SilxExperienceKind.None) return null;

        var m = Package.Manifest;
        if (Package.Resolve(SilxManifest.AppFolder + experience.Entry) is not { } entryPath || !File.Exists(entryPath))
        {
            MessageBox.Show($"\"{m.DisplayTitle}\" is missing its experience file ({experience.Entry}).", AppIdentity.AppName, MessageBoxButton.OK,
                            MessageBoxImage.Warning);
            return null;
        }

        string    title  = experience.Title is { Length: > 0 } t ? t : m.DisplayTitle;
        UIElement content;
        SilxWebView? web = null;

        if (entryPath.EndsWith(".drawio", StringComparison.OrdinalIgnoreCase))
        {
            // a diagram to present: the read-only viewer
            var view = new DrawioView(DrawioProfiles.ModelReadOnly) { Title = title };
            _ = view.LoadXmlAsync(DrawioDocument.Parse(File.ReadAllText(entryPath)).ToXml());
            content = view;
        }
        else
        {
            web     = new SilxWebView(m, Package.AppDirectory, experience.Entry);
            content = web;
        }

        var window = new SilxWindow(content, experience.Kind, title, experience.Width, experience.Height,
                                    SilxWindow.BrushOf(experience.Background), experience.EscapeCloses);

        if (web is not null)
        {
            web.CloseRequested        += (_, _) => window.Close();
            web.FullscreenRequested   += (_, on) => window.SetFullscreen(on);
            web.TitleChanged          += (_, text) => window.Title = text;
            web.OpenDocumentRequested += async (_, _) => await OpenDocumentAsync();
            window.StateChanged       += (_, _) => web.Raise("fullscreen", new System.Text.Json.Nodes.JsonObject { ["on"] = window.IsFullscreen });
            window.Closed             += (_, _) => web.Dispose();
        }
        else if (content is IDisposable disposable)
        {
            window.Closed += (_, _) => disposable.Dispose();
        }

        window.Show();
        return window;
    }

    /// <summary>Loads the package's assemblies (in a load context of their own, sharing Silo's) and makes the entry.</summary>
    private ISilxEntry LoadEntry(string entryType)
    {
        var context = new SilxLoadContext(Package.CodeDirectory);
        foreach (var dll in Directory.EnumerateFiles(Package.CodeDirectory, "*.dll", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var asm = context.LoadFromAssemblyPath(dll);
                if (asm.GetType(entryType, false) is { } type)
                {
                    if (!typeof(ISilxEntry).IsAssignableFrom(type))
                        throw new InvalidOperationException($"{entryType} does not implement {nameof(ISilxEntry)}.");

                    _log.Information("Silx entry {type} from {dll}", entryType, Path.GetFileName(dll));
                    return (ISilxEntry)Activator.CreateInstance(type)!;
                }
            }
            catch (BadImageFormatException)
            {
                // a native or non-.NET DLL beside the managed ones
            }
        }

        throw new TypeLoadException($"The entry type {entryType} is not in the Silx's assemblies.");
    }

    /// <summary>
    ///     Resolves the package's own assemblies from its folder; anything Silo itself has (Silo, WPF, the runtime) comes
    ///     from Silo, so the entry sees the same <see cref="ISilxEntry" /> type.
    /// </summary>
    private sealed class SilxLoadContext(string directory) : AssemblyLoadContext("Silx", false)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => AssemblyName.ReferenceMatchesDefinition(name, a.GetName())) is { } loaded)
                return loaded;

            var path = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }
}
