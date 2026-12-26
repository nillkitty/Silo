using System.IO;
using System.Text.Json;
using Serilog;
using Silo.Ui.Windows;

namespace Silo.Silx;

/// <summary>
///     Whether program code in a Silx may run. Code runs with the person's full rights, so it is never run without asking;
///     "Always run this file" is remembered by the file's SHA-256 (any change to the file asks again), in
///     <c>%APPDATA%\Silo\silx-trust.json</c>.
/// </summary>
public static class SilxTrust
{
    private static readonly string TrustFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Silo", "silx-trust.json");

    /// <summary>Asks (unless this exact file was trusted before) whether to run the package's code. True: run it.</summary>
    public static bool Confirm(SilxPackage package)
    {
        var trusted = Load();
        if (trusted.Contains(package.Hash)) return true;

        var m    = package.Manifest;
        var dlls = Directory.EnumerateFiles(package.CodeDirectory, "*.dll", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();
        string message =
            $"\"{m.DisplayTitle}\"{(string.IsNullOrWhiteSpace(m.Author) ? "" : $" by {m.Author}")} contains program code:\n\n" +
            string.Join("\n", dlls.Take(8).Select(d => "    " + d)) + (dlls.Count > 8 ? $"\n    ... and {dlls.Count - 8} more" : "") +
            "\n\nIt would run with your full rights, like any program you start. Only run it if you trust where this file came from." +
            "\n\nIf you don't run it, the Silx still opens, without its code.";

        var (button, _) = PromptDialog.Show($"Run code from {Path.GetFileName(package.PackagePath)}?", message,
                                            ["Run once", "Always run this file", "Don't run"]);
        if (button == 1)
        {
            trusted.Add(package.Hash);
            Save(trusted);
        }

        return button is 0 or 1;
    }

    private static HashSet<string> Load()
    {
        try
        {
            if (File.Exists(TrustFile))
                return new HashSet<string>(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(TrustFile)) ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Reading the trusted Silx list failed");
        }

        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private static void Save(HashSet<string> trusted)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TrustFile)!);
            File.WriteAllText(TrustFile, JsonSerializer.Serialize(trusted.Order().ToList()));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Writing the trusted Silx list failed");
        }
    }
}
