using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using Silo.DbModel.Sqlite;

namespace Silo.Silx;

/// <summary>
///     A <c>.silx</c> file opened to be run: its manifest, and the package extracted into a working directory (released and
///     deleted by <see cref="Dispose" />; one left by a crash is swept like any Silo working directory).
/// </summary>
public sealed class SilxPackage : IDisposable
{
    public const string Extension = ".silx";

    private SilxPackage(string path, string directory, SilxManifest manifest, string hash)
    {
        PackagePath = path;
        Directory   = directory;
        Manifest    = manifest;
        Hash        = hash;
    }

    /// <summary>The <c>.silx</c> file.</summary>
    public string PackagePath { get; }

    /// <summary>Where the package was extracted.</summary>
    public string Directory { get; }

    public SilxManifest Manifest { get; }

    /// <summary>SHA-256 of the file: what trusting it is remembered by.</summary>
    public string Hash { get; }

    /// <summary>The extracted Silo document, or null when the package has none.</summary>
    public string? DocumentPath => Manifest.Silo is { Length: > 0 } s && Resolve(s) is { } p && File.Exists(p) ? p : null;

    /// <summary>The extracted <c>app/</c> folder (may not exist).</summary>
    public string AppDirectory => Path.Combine(Directory, "app");

    /// <summary>The extracted <c>assemblies/</c> folder (may not exist).</summary>
    public string CodeDirectory => Path.Combine(Directory, "assemblies");

    /// <summary>Whether the package carries program code (any .dll under <c>assemblies/</c>).</summary>
    public bool HasCode => System.IO.Directory.Exists(CodeDirectory) &&
                           System.IO.Directory.EnumerateFiles(CodeDirectory, "*.dll", SearchOption.AllDirectories).Any();

    public static bool IsSilxPath(string? path) => path is not null && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>A path inside the package (forward slashes, as in the manifest), or null when it would leave it.</summary>
    public string? Resolve(string relative)
    {
        var full = Path.GetFullPath(Path.Combine(Directory, relative.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(Path.GetFullPath(Directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>Reads just the manifest, without extracting anything.</summary>
    public static SilxManifest ReadManifest(string path)
    {
        using var zip   = ZipFile.OpenRead(path);
        var       entry = zip.GetEntry(SilxManifest.FileName) ?? throw new InvalidDataException($"'{Path.GetFileName(path)}' is not a Silx: it has no {SilxManifest.FileName}.");
        using var reader = new StreamReader(entry.Open());
        return SilxManifest.Parse(reader.ReadToEnd());
    }

    /// <summary>Opens and extracts a <c>.silx</c> file. Entries that would land outside the working directory are refused.</summary>
    public static SilxPackage Open(string path)
    {
        path = Path.GetFullPath(path);
        var manifest = ReadManifest(path);
        if (manifest.Format > SilxManifest.CurrentFormat)
            throw new NotSupportedException($"This Silx needs a newer Silo (package format {manifest.Format}).");

        string hash;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            hash = Convert.ToHexString(SHA256.HashData(fs));

        var dir = SiloArchive.CreateWorkingDirectory();
        try
        {
            // ExtractToDirectory refuses entries that escape the folder ("..\..\x")
            ZipFile.ExtractToDirectory(path, dir, true);
        }
        catch
        {
            SiloArchive.DeleteWorkingDirectory(dir);
            throw;
        }

        return new SilxPackage(path, dir, manifest, hash);
    }

    public void Dispose()
    {
        SiloArchive.DeleteWorkingDirectory(Directory);
    }
}
