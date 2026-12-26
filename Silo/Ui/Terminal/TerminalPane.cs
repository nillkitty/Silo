using System.Diagnostics;
using System.IO;
using Serilog;
using Silo.Tools;
using Telefrag.DI;

namespace Silo.Ui;

/// <summary>
///     The Terminal pane: the main window's terminal (<see cref="MainTerminal" />) docked at the bottom of the window, its log filling
///     the pane above the input line. It shares its history and log with the terminal in the status bar. View &gt; Terminal Pane and the
///     toolbar's Terminal Pane button show and hide it.
/// </summary>
[Singleton(typeof(ITool))]
public sealed class TerminalTool : ToolBase
{
    private TerminalLine? _line;

    /// <summary>The tool, asking the container for it if nothing has yet.</summary>
    public static TerminalTool? Current => Instance ?? App.Resolve<IEnumerable<ITool>>()?.OfType<TerminalTool>().FirstOrDefault();

    /// <summary>The pane tool (there is one; made by the container on first use).</summary>
    public static TerminalTool? Instance { get; private set; }

    /// <inheritdoc />
    protected override double PaneHeight => 240;

    /// <inheritdoc />
    protected override bool UsesPane => true;

    /// <inheritdoc />
    protected override UIElement OnBuildContent()
    {
        _line = new TerminalLine(docked: true);
        if (Application.Current?.MainWindow is MainWindow main) _line.Terminal = main.StatusStrip.Terminal.Terminal;
        return _line;
    }

    /// <summary>Shows the pane, or hides it when it is showing; a pane that opens gets the keyboard focus in its input line.</summary>
    public static void TogglePane()
    {
        if (Current is not { } tool) return;

        tool.Toggle();
        if (tool.IsChecked) tool.FocusLater();
    }

    /// <summary>Shows the pane (never hides it) with the cursor in its input line.</summary>
    public static void Reveal()
    {
        if (Current is not { } tool) return;

        tool.Show();
        tool.FocusLater();
    }

    private void FocusLater()
    {
        // the pane's content is put in the dock area a moment after it is shown
        Application.Current?.Dispatcher.BeginInvoke(new Action(() => _line?.FocusInput()), System.Windows.Threading.DispatcherPriority.Input);
    }

    public TerminalTool() : base("terminal")
    {
        DisplayName = "Terminal";
        GroupName   = "Diagnostics";
        Icon        = IconRef.FromKey("TerminalPane");
        Instance    = this;
    }
}

/// <summary>
///     Tools &gt; Open External Terminal: a console window (PowerShell 7 if it is installed, else Windows PowerShell, else a command prompt)
///     whose PATH starts with the folder Silo runs from, so <c>silo</c> runs this Silo's command line (Silo.com). It opens in the active
///     Silo's folder (else the person's profile folder).
/// </summary>
public static class ExternalTerminal
{
    /// <summary>The folder Silo.exe (and its console twin Silo.com) runs from.</summary>
    public static string SiloFolder => Path.GetDirectoryName(Environment.ProcessPath) is { Length: > 0 } dir ? dir : AppContext.BaseDirectory;

    public static void Open()
    {
        string folder = StartFolder();
        string silo   = SiloFolder.TrimEnd('\\');
        try
        {
            var start = ShellStart(silo);
            start.UseShellExecute  = false; // so the console gets the environment set here
            start.WorkingDirectory = folder;
            start.CreateNoWindow   = false;

            string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            bool   has  = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Any(p => string.Equals(p.Trim().TrimEnd('\\'), silo, StringComparison.OrdinalIgnoreCase));
            start.Environment["PATH"]      = has ? path : silo + Path.PathSeparator + path;
            start.Environment["SILO_HOME"] = silo;

            Process.Start(start);
            App.Status($"Opened a terminal in {folder} with Silo on the PATH");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Opening an external terminal failed");
            App.Alert("The terminal could not be opened: " + ex.Message);
        }
    }

    /// <summary>The active Silo's folder when it is a local file, else the person's profile folder.</summary>
    private static string StartFolder()
    {
        try
        {
            if (App.Instance?.ActiveSilo?.FilePath is { Length: > 0 } file && !file.Contains("://") && Path.GetDirectoryName(file) is { } dir && Directory.Exists(dir))
                return dir;
        }
        catch (ArgumentException)
        {
            // not a path
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private static ProcessStartInfo ShellStart(string silo)
    {
        string banner = $"Silo is on the PATH ({silo}). Try: silo help";

        foreach (string shell in new[] { "pwsh.exe", "powershell.exe" })
            if (Commanding.OpenTerminalFileCommand.OnPath(shell))
            {
                var ps = new ProcessStartInfo(shell);
                ps.ArgumentList.Add("-NoLogo");
                ps.ArgumentList.Add("-NoExit");
                ps.ArgumentList.Add("-Command");
                ps.ArgumentList.Add($"$Host.UI.RawUI.WindowTitle = 'Silo'; Write-Host '{banner.Replace("'", "''")}' -ForegroundColor Cyan");
                return ps;
            }

        // cmd.exe reads its own command line (an & in the folder's name is escaped, the rest is plain text to echo)
        return new ProcessStartInfo("cmd.exe") { Arguments = $"/K \"title Silo & echo {banner.Replace("&", "^&")}\"" };
    }
}
