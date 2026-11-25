using System.Globalization;
using System.IO;
using System.Text;
using DiscUtils;
using DiscUtils.Registry;
using DiscUtils.SquashFs;
using DiscUtils.Wim;
using Silo.Contracts.ConnectorServices;
using Silo.Providers.Archive;
using Silo.Providers.Data.Source;
using Silo.Providers.Format.Containers;
using Silo.Providers.Format.Tables;
using Silo.Providers.Reflection;
using Telefrag.DI;

namespace Silo.Providers.Format.Disks;

/// <summary>
///     A Windows imaging file (<c>.wim</c>, as Windows setup and DISM make them): the files of its images, in a folder for each
///     image when there are several. Read only.
/// </summary>
[Singleton(typeof(IFileFormat))]
public sealed class WimFormat() : RebuiltContainerFormat("Windows Imaging File", "wim", "application/x-ms-wim"), IContainerFormat
{
    public override bool CanWrite => false;

    private static (FileStream File, WimFile Wim) Open(string path)
    {
        DiscSetup.Ensure();
        var file = File.OpenRead(path);
        try
        {
            return (file, new WimFile(file));
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static string Folder(WimFile wim, int index) => wim.ImageCount == 1 ? string.Empty : $"Image {index + 1}";

    public override IReadOnlyList<ContainerEntry> List(string container, CancellationToken cancel = default)
    {
        var (file, wim) = Open(container);
        using (file)
        {
            var entries = new List<ContainerEntry>();
            for (var i = 0; i < wim.ImageCount; i++)
            {
                using var image = wim.GetImage(i);
                entries.AddRange(DiscFiles.Walk(image, Folder(wim, i), cancel));
            }

            return ContainerPaths.Complete(entries);
        }
    }

    public override Stream OpenEntry(string container, string entry)
    {
        var (file, wim) = Open(container);
        using (file)
        {
            string path = ContainerPaths.Normalize(entry);
            for (var i = 0; i < wim.ImageCount; i++)
            {
                string folder = Folder(wim, i);
                if (!ContainerPaths.IsSameOrInside(path, folder)) continue;

                using var image  = wim.GetImage(i);
                string    inside = ContainerPaths.Relative(path, folder).Replace('/', '\\');
                if (!image.FileExists(inside)) continue;

                using var source = image.OpenFile(inside, FileMode.Open, FileAccess.Read);
                return ContainerPaths.Buffer(source, source.Length);
            }
        }

        throw new FileNotFoundException($"\"{entry}\" is not in the image.", entry);
    }

    public override void CreateFrom(string container, string directory, CancellationToken cancel = default) =>
        throw new NotSupportedException("Windows imaging files are not made here (DISM makes them).");
}

/// <summary>
///     A SquashFS image (<c>.squashfs</c>, <c>.sqsh</c>; a Snap package is one too): the compressed, read-only file system Linux
///     live media and containers use. Read, and made anew from a folder when it is changed.
/// </summary>
[Singleton(typeof(IFileFormat))]
public sealed class SquashFsFormat() : RebuiltContainerFormat("SquashFS Image", "squashfs,sqsh,sfs,snap", "application/x-squashfs"), IContainerFormat
{
    public override IReadOnlyList<ContainerEntry> List(string container, CancellationToken cancel = default)
    {
        using var file   = File.OpenRead(container);
        using var reader = new SquashFileSystemReader(file);
        return ContainerPaths.Complete(DiscFiles.Walk(reader, string.Empty, cancel).ToList());
    }

    public override Stream OpenEntry(string container, string entry)
    {
        using var file   = File.OpenRead(container);
        using var reader = new SquashFileSystemReader(file);
        string    path   = ContainerPaths.Normalize(entry).Replace('/', '\\');
        if (!reader.FileExists(path)) throw new FileNotFoundException($"\"{entry}\" is not in the image.", entry);

        using var source = reader.OpenFile(path, FileMode.Open, FileAccess.Read);
        return ContainerPaths.Buffer(source, source.Length);
    }

    public override void CreateFrom(string container, string directory, CancellationToken cancel = default)
    {
        var builder = new SquashFileSystemBuilder();
        var root    = new DirectoryInfo(directory);
        foreach (var item in root.EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            cancel.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(root.FullName, item.FullName);
            if (item is DirectoryInfo) builder.AddDirectory(relative);
            else builder.AddFile(relative, item.FullName);
        }

        using var output = File.Create(container);
        builder.Build(output);
    }
}

/// <summary>
///     A Windows registry hive file (<c>NTUSER.DAT</c>, <c>SYSTEM</c>, <c>SOFTWARE</c>, a <c>.hiv</c> saved with <c>reg save</c>),
///     read offline: a folder for each key and a file for each value (text for strings and numbers, the bytes for binary data);
///     and a table of every value.
/// </summary>
[Singleton(typeof(IFileFormat))]
public sealed class RegistryHiveFormat : IContainerFormat, ITableFile
{
    public string DisplayName   => "Registry Hive";
    public string FileExtension => "hiv,hive";
    public string ContentType   => "application/x-ms-registry-hive";
    public bool   CanWrite      => false;

    /// <summary>Whether the file starts the way every hive does ("regf").</summary>
    public static bool Sniff(string path)
    {
        try
        {
            Span<byte> head = stackalloc byte[4];
            using var  file = File.OpenRead(path);
            return file.Read(head) == 4 && head.SequenceEqual("regf"u8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Opens a hive read-only (a hive Windows has loaded is locked; a copy of it reads fine).</summary>
    public static RegistryHive Open(string path)
    {
        DiscSetup.Ensure();
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return new RegistryHive(stream, DiscUtils.Streams.Ownership.Dispose);
    }

    /// <summary>Every key under <paramref name="key" /> (itself first), with its path below the root.</summary>
    public static IEnumerable<(string Path, RegistryKey Key)> Keys(RegistryKey key, string path = "")
    {
        yield return (path, key);
        foreach (string name in key.GetSubKeyNames())
        {
            var sub = key.OpenSubKey(name);
            if (sub is null) continue;
            foreach (var k in Keys(sub, path.Length == 0 ? name : path + "\\" + name)) yield return k;
        }
    }

    /// <summary>The file a value is seen as: its name ("(Default)" for the unnamed one) and an extension for its kind of data.</summary>
    public static string ValueFileName(RegistryKey key, string value)
    {
        string name = string.IsNullOrEmpty(value) ? "(Default)" : value;
        string safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        return safe + (key.GetValueType(value) is RegistryValueType.Binary or RegistryValueType.None ? ".bin" : ".txt");
    }

    /// <summary>A value's data as file content: text (one line per string of a multi-string) or its bytes.</summary>
    public static byte[] ValueBytes(RegistryKey key, string value)
    {
        object? data = key.GetValue(value, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return data switch
               {
                   byte[] b   => b,
                   string[] m => Encoding.UTF8.GetBytes(string.Join(Environment.NewLine, m)),
                   null       => [],
                   _          => Encoding.UTF8.GetBytes(Convert.ToString(data, CultureInfo.InvariantCulture) ?? string.Empty)
               };
    }

    public IReadOnlyList<ContainerEntry> List(string container, CancellationToken cancel = default)
    {
        using var hive    = Open(container);
        var       entries = new List<ContainerEntry>();
        foreach (var (path, key) in Keys(hive.Root))
        {
            cancel.ThrowIfCancellationRequested();
            string folder = path.Replace('\\', '/');
            var    time   = new DateTimeOffset(key.Timestamp, TimeSpan.Zero);
            if (folder.Length > 0) entries.Add(new ContainerEntry(folder, true, 0, time));
            foreach (string value in key.GetValueNames())
                entries.Add(new ContainerEntry(ContainerPaths.Combine(folder, ValueFileName(key, value)), false, ValueBytes(key, value).LongLength, time));
        }

        return ContainerPaths.Complete(entries);
    }

    public Stream OpenEntry(string container, string entry)
    {
        string    wanted = ContainerPaths.Normalize(entry);
        string    folder = ContainerPaths.Parent(wanted);
        using var hive   = Open(container);
        var       key    = folder.Length == 0 ? hive.Root : hive.Root.OpenSubKey(folder.Replace('/', '\\'));
        string    name   = wanted[(wanted.LastIndexOf('/') + 1)..];
        if (key?.GetValueNames().FirstOrDefault(v => string.Equals(ValueFileName(key, v), name, StringComparison.OrdinalIgnoreCase)) is { } value)
            return new MemoryStream(ValueBytes(key, value), false);

        throw new FileNotFoundException($"\"{entry}\" is not a value in the hive.", entry);
    }

    public void Create(string container) => throw new NotSupportedException("Registry hives are not made here.");

    public void Update(string container, IReadOnlyList<ContainerChange> changes, CancellationToken cancel = default) =>
        throw new NotSupportedException("Registry hives are read, not changed, here.");

    public IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null)
    {
        return
        [
            new TableResult("Values", TableUris.For(path, "Values"), () =>
            {
                using var hive = Open(path);
                var rows = Keys(hive.Root).SelectMany(k => k.Key.GetValueNames().Select(v => (IReadOnlyList<string>)
                                                       [k.Path, string.IsNullOrEmpty(v) ? "(Default)" : v, k.Key.GetValueType(v).ToString(), Display(k.Key, v)]))
                                          .ToList();
                return (["Key", "Name", "Type", "Data"], rows);
            })
        ];
    }

    private static string Display(RegistryKey key, string value)
    {
        object? data = key.GetValue(value, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return data switch
               {
                   byte[] b   => b.Length <= 64 ? Convert.ToHexString(b) : Convert.ToHexString(b, 0, 64) + "…",
                   string[] m => string.Join(" | ", m),
                   null       => string.Empty,
                   _          => Convert.ToString(data, CultureInfo.InvariantCulture) ?? string.Empty
               };
    }

    public IEnumerable<ITabularDataSource> Read(FileStream stream) => OpenTables(stream.Name, this);

    public IEnumerable<DataVerb> GetSupportedVerbs() => [];

    public override string ToString() => DisplayName;
}

/// <summary>A registry export (<c>.reg</c>): what Registry Editor writes and merges.</summary>
[Singleton(typeof(IFileFormat))]
public sealed class RegFileFormat() : KnownFileFormat("Registration Entries", "reg", "text/x-ms-regedit");
