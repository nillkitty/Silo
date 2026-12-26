using Silo.Remote;

namespace Silo.Hosting;

/// <summary>
///     The command line of a GUI start: at most one document (a path or a URL) and the <c>/P</c> and <c>/DRAW</c> switches.
///     <c>silo.exe [/P] [path-or-url]</c> or <c>silo.exe /DRAW [diagram-file]</c>
/// </summary>
/// <param name="Target">The path or URL to open, if any.</param>
/// <param name="IsUrl">True when <paramref name="Target" /> is a remote location.</param>
/// <param name="Solo"><c>/P</c> (also <c>-p</c>, <c>--solo</c>): open the document in its own process, even if it is a normal Silo.</param>
/// <param name="Draw">
///     <c>/DRAW</c> (also <c>-draw</c>, <c>--draw</c>): open only a stand-alone draw.io window, on <paramref name="Target" />
///     if given, with no main Silo window.
/// </param>
/// <param name="NoRun"><c>/NORUN</c>: for a <c>.silx</c>, open the Silo inside without running anything.</param>
public sealed record LaunchArgs(string? Target, bool IsUrl, bool Solo, bool Draw = false, bool NoRun = false)
{
    /// <summary>Whether <paramref name="target" /> is a <c>silo:</c> address (a place in Silo, not a file).</summary>
    public static bool IsSiloAddress(string? target) =>
        target is not null && target.StartsWith("silo:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(target, UriKind.Absolute, out _);

    /// <summary>Whether <paramref name="arg" /> is the <c>/DRAW</c> switch.</summary>
    public static bool IsDrawSwitch(string arg) =>
        arg.Equals("/DRAW", StringComparison.OrdinalIgnoreCase) || arg.Equals("-draw", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--draw", StringComparison.OrdinalIgnoreCase);

    public static LaunchArgs Parse(string[] args)
    {
        string? target = null;
        var     solo   = false;
        var     draw   = false;
        var     noRun  = false;

        foreach (var arg in args)
        {
            if (arg.Equals("/P", StringComparison.OrdinalIgnoreCase) || arg.Equals("-p", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--solo", StringComparison.OrdinalIgnoreCase))
            {
                solo = true;
                continue;
            }

            if (arg.Equals("/NORUN", StringComparison.OrdinalIgnoreCase) || arg.Equals("--norun", StringComparison.OrdinalIgnoreCase))
            {
                noRun = true;
                continue;
            }

            if (IsDrawSwitch(arg))
            {
                draw = true;
                continue;
            }

            // Any other switch (-x, --gui, /x) is not a document.
            if (arg.StartsWith('-') || (arg.Length == 2 && arg[0] == '/')) continue;

            target ??= arg.Trim().Trim('"');
        }

        return new LaunchArgs(target, target is not null && SiloLocation.IsRemote(target), solo, draw, noRun);
    }
}
