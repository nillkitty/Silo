using System.Runtime.CompilerServices;
using Silo.Model;
using Silo.Settings;

namespace Silo.Projects;

/// <summary>What a Silo keeps of its project mode (<see cref="SiloProjectMode" />): the mode's key.</summary>
public sealed class ProjectModeSettings
{
    public string Mode { get; set; } = SiloProjectMode.Default.Key;
}

/// <summary>
///     The project mode of the active Silo: read from the Silo (<c>settings.silo.projectMode</c>, shared by everyone who opens
///     it), changed by <see cref="Choose" /> (Silo ▸ Project Mode, the Silo node's right-click menu, the dashboard, a new Silo's dialog), and put on the main window.
/// </summary>
/// <remarks>
///     A Silo opened in its mode is not rearranged: the window it was saved with already looks the way the person left it. Only
///     choosing a mode arranges the panels; a Silo that was never saved with a layout gets its mode's home document when it opens.
/// </remarks>
public static class ProjectModes
{
    private static readonly ConditionalWeakTable<OpenSilo, SiloProjectMode> Cache = new();

    /// <summary>Where the mode is kept in a Silo.</summary>
    public static SiloSettings<ProjectModeSettings> Stored { get; } = new("silo.projectMode");

    /// <summary>The active Silo's mode; <see cref="SiloProjectMode.Default" /> with no Silo open.</summary>
    public static SiloProjectMode Active
    {
        get
        {
            if (SiloSettings.ActiveSilo is not { } silo) return SiloProjectMode.Default;
            return Cache.GetValue(silo, _ => SiloProjectMode.Find(Stored.Load().Mode));
        }
    }

    /// <summary>Raised (on the UI thread) when the active Silo's mode was changed.</summary>
    public static event Action? Changed;

    /// <summary>
    ///     Puts <paramref name="mode" /> on the active Silo: keeps it in the Silo (when the Silo can be written), arranges the main
    ///     window as the mode says and opens its home.
    /// </summary>
    public static void Choose(SiloProjectMode mode)
    {
        mode.Required();
        if (SiloSettings.ActiveSilo is not { } silo)
        {
            App.Status("Open a Silo first: the project mode is kept in it");
            return;
        }

        if (Stored.IsWritable) Stored.Update(s => s.Mode = mode.Key);
        else App.Status($"{silo.Name} is read-only: the {mode.Name} mode is used until it closes, but not kept");

        Cache.AddOrUpdate(silo, mode);
        Apply(mode);
        Changed?.Invoke();
        App.Status($"Project mode: {mode.Name}");
    }

    /// <summary>Arranges the main window for <paramref name="mode" /> and opens its home (nothing without the main window).</summary>
    public static void Apply(SiloProjectMode mode)
    {
        if (Application.Current?.MainWindow is MainWindow window) window.ApplyProjectMode(mode);
    }

    /// <summary>Opens the home of the active Silo's mode, if it has one (a Silo opened with no saved layout).</summary>
    public static void OpenHome() => OpenHome(Active);

    /// <summary>Opens the home document of <paramref name="mode" />.</summary>
    public static void OpenHome(SiloProjectMode mode)
    {
        switch (mode.Home)
        {
            case ModeHome.Dashboard:
                DashboardView.Open();
                break;
            case ModeHome.Notebook:
                Notebooks.NotebookDocuments.OpenLatestOrNew();
                break;
            case ModeHome.Playground:
                Notebooks.PlaygroundDocuments.OpenLatestOrNew();
                break;
        }
    }

    /// <summary>Forgets what was read for <paramref name="silo" /> (it was closed, or its settings were replaced).</summary>
    public static void Forget(OpenSilo silo) => Cache.Remove(silo);
}
