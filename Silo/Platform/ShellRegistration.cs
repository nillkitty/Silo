using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Serilog;

namespace Silo.Platform;

/// <summary>
///     Registers Silo's file types and URL protocol with Windows, for the current user only (<c>HKCU\Software\Classes</c>,
///     no elevation):
///     <list type="bullet">
///         <item><c>.silo</c> -- a Silo document. Silo is the default program.</item>
///         <item><c>.silx</c> -- a Silo executable (see <c>Silo/Silx</c>). Silo is the default program; "Open the Silo inside" opens it without running it.</item>
///         <item><c>silo:</c> -- addresses of places in Silo. Silo is the default handler.</item>
///         <item><c>.drawio</c> -- offered in "Open with" (as the stand-alone draw.io window, <c>/DRAW</c>), never made the default.</item>
///     </list>
/// </summary>
/// <remarks>
///     "Default" means the extension's own default value points at Silo's ProgID. Windows still honours a choice the person
///     made in Settings ▸ Default apps (the protected <c>UserChoice</c> key), which no program may overwrite -- so an existing
///     choice for one of these types is left as it is. Run at startup of the stock instance; writing values that are already
///     there is cheap, and it keeps the commands pointing at wherever <c>silo.exe</c> now lives.
/// </remarks>
public static class ShellRegistration
{
    public const string DocumentProgId   = "Silo.Document";
    public const string ExecutableProgId = "Silo.Executable";
    public const string DrawioProgId     = "Silo.Drawio";
    public const string Protocol         = "silo";

    private const string Classes = @"Software\Classes";

    /// <summary>The GUI program to register: <c>silo.exe</c> beside the running copy (never the console <c>silo.com</c>).</summary>
    public static string? ProgramPath
    {
        get
        {
            var self = Environment.ProcessPath;
            if (self is null) return null;

            var exe = Path.ChangeExtension(self, ".exe");
            return File.Exists(exe) ? exe : null;
        }
    }

    /// <summary>Whether the running copy is worth registering: not a build output under the temp folder.</summary>
    public static bool IsRegistrableCopy(string exe) =>
        !Path.GetFullPath(exe).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase);

    /// <summary>Registers (or, with <paramref name="register" /> false, removes) Silo's types. Never throws; returns false on failure.</summary>
    public static bool Apply(bool register)
    {
        if (!OperatingSystem.IsWindows()) return false;

        try
        {
            if (register)
            {
                if (ProgramPath is not { } exe || !IsRegistrableCopy(exe)) return false;
                Register(exe);
            }
            else
            {
                Unregister();
            }

            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Registering Silo's file types failed");
            return false;
        }
    }

    private static void Register(string exe)
    {
        string open = $"\"{exe}\" \"%1\"";
        string icon = $"\"{exe}\",0";

        // .silo: a Silo document
        WriteProgId(DocumentProgId, "Silo Document", icon, ("open", null, open));
        WriteExtension(".silo", DocumentProgId, "application/x-silo", makeDefault: true);

        // .silx: a Silo executable; "Open the Silo inside" opens its document without running anything
        WriteProgId(ExecutableProgId, "Silo Executable", icon, ("open", "&Run", open),
                    ("inspect", "Open the Silo &inside", $"\"{exe}\" /NORUN \"%1\""));
        WriteExtension(".silx", ExecutableProgId, "application/x-silx", makeDefault: true);

        // .drawio: listed in Open with, not the default
        WriteProgId(DrawioProgId, "draw.io Diagram (Silo)", icon, ("open", "Open in Silo's draw.io &window", $"\"{exe}\" /DRAW \"%1\""));
        WriteExtension(".drawio", DrawioProgId, null, makeDefault: false);

        // silo: addresses
        using (var key = Registry.CurrentUser.CreateSubKey($@"{Classes}\{Protocol}"))
        {
            key.SetValue("", "URL:Silo Protocol");
            key.SetValue("URL Protocol", "");
            using (var di = key.CreateSubKey("DefaultIcon")) di.SetValue("", icon);
            using (var cmd = key.CreateSubKey(@"shell\open\command")) cmd.SetValue("", open);
        }
    }

    private static void WriteProgId(string progId, string friendlyName, string icon, params (string Verb, string? Label, string Command)[] verbs)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"{Classes}\{progId}");
        key.SetValue("", friendlyName);
        using (var di = key.CreateSubKey("DefaultIcon")) di.SetValue("", icon);

        using var shell = key.CreateSubKey("shell");
        shell.SetValue("", verbs[0].Verb);
        foreach (var (verb, label, command) in verbs)
        {
            using var v = shell.CreateSubKey(verb);
            if (label is not null) v.SetValue("", label);
            using var cmd = v.CreateSubKey("command");
            cmd.SetValue("", command);
        }
    }

    private static void WriteExtension(string extension, string progId, string? contentType, bool makeDefault)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"{Classes}\{extension}");

        // the default only when nothing else claims the extension here (another program's per-user default is not taken over)
        if (makeDefault && key.GetValue("") is not string { Length: > 0 }) key.SetValue("", progId);
        if (contentType is not null && key.GetValue("Content Type") is null) key.SetValue("Content Type", contentType);

        using var openWith = key.CreateSubKey("OpenWithProgids");
        openWith.SetValue(progId, Array.Empty<byte>(), RegistryValueKind.None);
    }

    private static void Unregister()
    {
        foreach (var progId in new[] { DocumentProgId, ExecutableProgId, DrawioProgId, Protocol })
            Registry.CurrentUser.DeleteSubKeyTree($@"{Classes}\{progId}", false);

        foreach (var (extension, progId) in new[] { (".silo", DocumentProgId), (".silx", ExecutableProgId), (".drawio", DrawioProgId) })
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{Classes}\{extension}", true);
            if (key is null) continue;

            using (var openWith = key.OpenSubKey("OpenWithProgids", true)) openWith?.DeleteValue(progId, false);
            if (key.GetValue("") as string == progId) key.DeleteValue("", false);
        }
    }

    private const int ShcneAssocChanged = 0x08000000;
    private const int ShcnfIdList       = 0x0000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
}
