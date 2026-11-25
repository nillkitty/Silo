using System.Runtime.InteropServices;
using System.Text;

namespace Silo.Platform;

/// <summary>What Windows opens a kind of file with (the person's choice in Settings ▸ Apps ▸ Default apps).</summary>
public static class FileAssociations
{
    private const int AssocStrCommand         = 1;
    private const int AssocStrExecutable      = 2;
    private const int AssocStrFriendlyAppName = 4;
    private const int AssocFInitIgnoreUnknown = 0x400;

    /// <summary>The name of the program that opens files with <paramref name="extension" /> (<c>.json</c>), or null when none does.</summary>
    public static string? DefaultAppName(string extension) => Query(extension, AssocStrFriendlyAppName);

    /// <summary>The full path of the program that opens files with <paramref name="extension" />, or null when none does.</summary>
    public static string? DefaultAppPath(string extension) => Query(extension, AssocStrExecutable);

    /// <summary>
    ///     The command line Windows runs for <paramref name="verb" /> (the default one when null) on files with
    ///     <paramref name="extension" />, with <c>%1</c> for the file; null when there is none (a packaged app has none).
    /// </summary>
    public static string? Command(string extension, string? verb = null) => Query(extension, AssocStrCommand, verb);

    /// <summary>The name Windows shows for a program (its file description), or its file name.</summary>
    public static string ProgramName(string path)
    {
        try
        {
            if (System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } description) return description;
        }
        catch
        {
            // not there, or not a program: the file name will do
        }

        return Path.GetFileNameWithoutExtension(path);
    }

    private static string? Query(string extension, int what, string? verb = null)
    {
        if (!OperatingSystem.IsWindows()) return null;

        try
        {
            uint size = 0;
            if (AssocQueryString(AssocFInitIgnoreUnknown, what, extension, verb, null, ref size) != 1 || size == 0) return null;

            var text = new StringBuilder((int)size);
            return AssocQueryString(AssocFInitIgnoreUnknown, what, extension, verb, text, ref size) == 0 && text.Length > 0 ? text.ToString() : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    // S_FALSE (1) with a null buffer: size holds the length needed
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int str, string assoc, string? extra, StringBuilder? output, ref uint size);
}
