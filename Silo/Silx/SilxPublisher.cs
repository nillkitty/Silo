using System.IO.Compression;
using System.Text.Json;
using Serilog;
using Silo.Model;
using Silo.Tasks;
using Silo.Ui.Windows;

namespace Silo.Silx;

/// <summary>How a Silo is published to a <c>.silx</c>: kept in the Silo itself (preference <c>silo.silx.settings</c>), so auto-publish repeats it.</summary>
public sealed class SilxPublishSettings
{
    /// <summary>The package id (<see cref="SilxManifest.Id" />): the same for every publish of this Silo.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>The .silx file to write. Relative paths are relative to the Silo's folder.</summary>
    public string OutputPath { get; set; } = "";

    public string  Title       { get; set; } = "";
    public string? Author      { get; set; }
    public string? Description { get; set; }

    /// <summary>Include the Silo document.</summary>
    public bool IncludeDocument { get; set; } = true;

    public bool OpenDocument { get; set; } = true;

    public SilxExperience Experience { get; set; } = new();

    /// <summary>The folder whose files become the package's <c>app/</c> (relative to the Silo's folder, or absolute).</summary>
    public string? ContentFolder { get; set; }

    /// <summary>The folder whose .dll files become the package's <c>assemblies/</c> (relative to the Silo's folder, or absolute).</summary>
    public string? CodeFolder { get; set; }

    public string? EntryType { get; set; }

    public string ToJson() => JsonSerializer.Serialize(this, SilxManifest.Json);

    public static SilxPublishSettings? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            return JsonSerializer.Deserialize<SilxPublishSettings>(json, SilxManifest.Json);
        }
        catch (JsonException ex)
        {
            Log.Warning(ex, "The Silo's Silx publish settings could not be read");
            return null;
        }
    }

    /// <summary>Settings for a Silo that was never published: the .silx beside it, titled after it.</summary>
    public static SilxPublishSettings DefaultFor(OpenSilo silo)
    {
        string name = Path.GetFileNameWithoutExtension(silo.FilePath ?? "Silo");
        return new SilxPublishSettings { Title = name, OutputPath = name + SilxPackage.Extension, Author = Environment.UserName };
    }

    /// <summary>A path from these settings made absolute against the Silo's folder.</summary>
    public static string? Absolute(OpenSilo silo, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (Path.IsPathRooted(path)) return Path.GetFullPath(path);

        var baseDir = Path.GetDirectoryName(silo.FilePath) ?? Environment.CurrentDirectory;
        return Path.GetFullPath(Path.Combine(baseDir, path));
    }

    /// <summary>A path to store: relative to the Silo's folder when it is inside it, so the Silo can move with its files.</summary>
    public static string Relative(OpenSilo silo, string path)
    {
        var baseDir = Path.GetDirectoryName(silo.FilePath);
        if (baseDir is null) return path;

        var rel = Path.GetRelativePath(baseDir, path);
        return rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? path : rel;
    }
}

/// <summary>Silo ▸ Publish to Silx... and Silo ▸ Auto-publish to Silx.</summary>
public static class SilxPublisher
{
    /// <summary>What is wrong with <paramref name="settings" /> for <paramref name="silo" />, or null when it can be published.</summary>
    public static string? Validate(OpenSilo silo, SilxPublishSettings settings)
    {
        if (silo.FilePath is null) return "Save the Silo to a file first.";
        if (SilxPublishSettings.Absolute(silo, settings.OutputPath) is not { } output) return "Choose the .silx file to write.";
        if (string.Equals(output, silo.FilePath, StringComparison.OrdinalIgnoreCase)) return "The .silx cannot replace the Silo itself.";

        if (settings.Experience.Kind != SilxExperienceKind.None)
        {
            if (SilxPublishSettings.Absolute(silo, settings.ContentFolder) is not { } content || !Directory.Exists(content))
                return "The experience needs a content folder (the files of the page, game or demo).";
            if (!File.Exists(Path.Combine(content, settings.Experience.Entry)))
                return $"The content folder has no {settings.Experience.Entry}.";
        }

        if (!string.IsNullOrWhiteSpace(settings.CodeFolder))
        {
            if (SilxPublishSettings.Absolute(silo, settings.CodeFolder) is not { } code || !Directory.Exists(code)) return "The code folder does not exist.";
            if (!Directory.EnumerateFiles(code, "*.dll").Any()) return "The code folder has no .dll files.";
            if (string.IsNullOrWhiteSpace(settings.EntryType)) return "Name the entry type (a class implementing ISilxEntry) of the code.";
        }

        if (!settings.IncludeDocument && settings.Experience.Kind == SilxExperienceKind.None && string.IsNullOrWhiteSpace(settings.CodeFolder))
            return "A Silx without the Silo needs an experience or code.";

        return null;
    }

    /// <summary>Silo ▸ Publish to Silx...: the dialog, then the publish. Unsaved changes are saved first (after asking).</summary>
    public static async Task PublishInteractiveAsync(OpenSilo silo)
    {
        var settings = silo.SilxSettings ?? SilxPublishSettings.DefaultFor(silo);
        if (!SilxPublishDialog.Edit(silo, settings, out settings)) return;

        silo.SilxSettings = settings;

        if (silo.IsDirty)
        {
            var (button, _) = PromptDialog.Show("Publish to Silx", $"{silo.Name} has unsaved changes. The Silx is made from the saved file.",
                                                ["Save and publish", "Publish the saved version", "Cancel"]);
            if (button == 2) return;
            if (button == 0)
            {
                try
                {
                    await silo.SaveAsync(false); // with auto-publish on, the save publishes too; that is the same file
                    if (silo.AutoPublishSilx) return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        await PublishAsync(silo, settings, true);
    }

    /// <summary>After a save with auto-publish on: publishes with the Silo's settings, quietly (the status bar says how it went).</summary>
    public static async Task AutoPublishAsync(OpenSilo silo)
    {
        var settings = silo.SilxSettings ?? SilxPublishSettings.DefaultFor(silo);
        if (Validate(silo, settings) is { } problem)
        {
            App.Status("Auto-publish to Silx skipped: " + problem);
            return;
        }

        await PublishAsync(silo, settings, false);
    }

    /// <summary>Writes the .silx. Returns false when it failed (after saying why).</summary>
    public static async Task<bool> PublishAsync(OpenSilo silo, SilxPublishSettings settings, bool interactive)
    {
        if (Validate(silo, settings) is { } problem)
        {
            if (interactive) MessageBox.Show(problem, "Publish to Silx", MessageBoxButton.OK, MessageBoxImage.Warning);
            else App.Status("Publish to Silx: " + problem);
            return false;
        }

        string siloPath = silo.FilePath!;
        string output   = SilxPublishSettings.Absolute(silo, settings.OutputPath)!;
        string? content = settings.Experience.Kind != SilxExperienceKind.None ? SilxPublishSettings.Absolute(silo, settings.ContentFolder) : null;
        string? code    = SilxPublishSettings.Absolute(silo, settings.CodeFolder);

        var manifest = new SilxManifest
                       {
                           Id           = settings.Id,
                           Title        = settings.Title,
                           Author       = settings.Author,
                           Description  = settings.Description,
                           PublishedUtc = DateTime.UtcNow,
                           Silo         = settings.IncludeDocument ? SilxManifest.SiloFolder + Path.GetFileName(siloPath) : null,
                           OpenDocument = settings.IncludeDocument && settings.OpenDocument,
                           Experience   = settings.Experience,
                           Code         = code is null ? null : new SilxCode { EntryType = settings.EntryType!.Trim() }
                       };

        try
        {
            await FileTasks.RunAsync($"Publishing {Path.GetFileName(output)}", "Silx", async task =>
                                                                                     {
                                                                                         await Task.Run(() => Write(output, manifest, settings.IncludeDocument ? siloPath : null, content, code));
                                                                                         task.SetResult(1, FileTasks.SizeOf(output));
                                                                                     });
            App.Status($"Published {Path.GetFileName(output)}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Publishing {silo} to {output} failed", siloPath, output);
            if (interactive) MessageBox.Show($"The Silx could not be written:\n{output}\n\n{ex.Message}", "Publish to Silx", MessageBoxButton.OK, MessageBoxImage.Error);
            else App.Status("Auto-publish to Silx failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>Builds the package in a temp file beside the target, then swaps it in, so a failed publish leaves the last one intact.</summary>
    private static void Write(string output, SilxManifest manifest, string? siloPath, string? contentFolder, string? codeFolder)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string temp = output + ".publishing";

        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry(SilxManifest.FileName, CompressionLevel.Optimal);
            using (var writer = new StreamWriter(entry.Open())) writer.Write(manifest.ToJson());

            if (siloPath is not null)
            {
                // read shared: the Silo is open (and its file may be being written by nobody else)
                var siloEntry = zip.CreateEntry(manifest.Silo!, CompressionLevel.Optimal);
                using var src = new FileStream(siloPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var dst = siloEntry.Open();
                src.CopyTo(dst);
            }

            if (contentFolder is not null) AddFolder(zip, contentFolder, SilxManifest.AppFolder, output);
            if (codeFolder is not null) AddFolder(zip, codeFolder, SilxManifest.CodeFolder, output);
        }

        File.Move(temp, output, true);
    }

    private static void AddFolder(ZipArchive zip, string folder, string prefix, string output)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            // never the package itself, if it is being written into its own content folder
            if (file.StartsWith(output, StringComparison.OrdinalIgnoreCase)) continue;

            string rel = Path.GetRelativePath(folder, file).Replace('\\', '/');
            zip.CreateEntryFromFile(file, prefix + rel, CompressionLevel.Optimal);
        }
    }
}
