using System.IO;
using DiscUtils;
using DiscUtils.Ntfs;
using DiscUtils.Partitions;
using DiscUtils.Streams;
using Silo.Contracts.ConnectorServices;
using Silo.Providers.Archive;
using Silo.Providers.Data.Source;
using Silo.Providers.Document;
using Silo.Providers.Format.Tables;
using Silo.Providers.Reflection;
using Telefrag.DI;

namespace Silo.Providers.Format.Disks;

/// <summary>Registers DiscUtils' disk, partition and file system types, once.</summary>
internal static class DiscSetup
{
    private static readonly Lazy<bool> Done = new(() =>
    {
        DiscUtils.Complete.SetupHelper.SetupComplete();
        return true;
    });

    public static void Ensure() => _ = Done.Value;
}

/// <summary>A file system found on a disk image, and the folder it is listed under ("" when it is the only one).</summary>
public sealed record DiskVolume(string Folder, string Description, DiscFileSystem FileSystem, long Size);

/// <summary>An opened disk image and the file systems on it; disposing it closes them all.</summary>
public sealed class DiskSession : IDisposable
{
    private readonly List<IDisposable> _owned = [];

    internal DiskSession(VirtualDisk disk)
    {
        Disk = disk;
        _owned.Add(disk);

        var found = new List<(string Description, DiscFileSystem FileSystem, long Size)>();
        var logical = new VolumeManager(disk).GetLogicalVolumes();
        foreach (var volume in logical)
        {
            var info = FileSystemManager.DetectFileSystems(volume).FirstOrDefault();
            if (info is null) continue;

            var fs = info.Open(volume);
            _owned.Add(fs);
            found.Add(($"{info.Name}{(fs.VolumeLabel is { Length: > 0 } label ? " " + label : string.Empty)}", fs, volume.Length));
        }

        if (found.Count == 0 && FileSystemManager.DetectFileSystems(disk.Content).FirstOrDefault() is { } whole)
        {
            var fs = whole.Open(disk.Content);
            _owned.Add(fs);
            found.Add((whole.Name, fs, disk.Capacity));
        }

        Volumes = found.Select((v, i) => new DiskVolume(found.Count == 1 ? string.Empty : SafeName($"{i + 1} - {v.Description}"), v.Description, v.FileSystem, v.Size)).ToList();
    }

    /// <summary>The disk.</summary>
    public VirtualDisk Disk { get; }

    /// <summary>The file systems on it, in partition order.</summary>
    public IReadOnlyList<DiskVolume> Volumes { get; }

    /// <summary>The file system a container path is in, and the path within it (with DiscUtils' '\' separators).</summary>
    public (DiskVolume Volume, string Path) Resolve(string entry)
    {
        string path = ContainerPaths.Normalize(entry);
        if (Volumes.Count == 1 && Volumes[0].Folder.Length == 0) return (Volumes[0], path.Replace('/', '\\'));

        foreach (var v in Volumes)
            if (ContainerPaths.IsSameOrInside(path, v.Folder))
                return (v, ContainerPaths.Relative(path, v.Folder).Replace('/', '\\'));

        throw new FileNotFoundException($"\"{entry}\" is on no volume of the disk.", entry);
    }

    private static string SafeName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    public void Dispose()
    {
        for (int i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose();
    }
}

/// <summary>Walking and changing the files of a DiscUtils file system as container entries.</summary>
public static class DiscFiles
{
    /// <summary>Every folder and file of the file system, under <paramref name="folder" />.</summary>
    public static IEnumerable<ContainerEntry> Walk(DiscFileSystem fs, string folder, CancellationToken cancel = default)
    {
        var pending = new Stack<string>();
        pending.Push(string.Empty);
        while (pending.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            string dir = pending.Pop();

            IEnumerable<string> dirs, files;
            try
            {
                dirs  = fs.GetDirectories(dir).ToList();
                files = fs.GetFiles(dir).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
            {
                continue; // a folder the file system cannot read is left out
            }

            foreach (string d in dirs)
            {
                if (IsMeta(d)) continue;
                pending.Push(d);
                yield return new ContainerEntry(Join(folder, d), true, 0, Time(fs, d));
            }

            foreach (string f in files)
            {
                if (IsMeta(f)) continue;
                long size = 0;
                try
                {
                    size = fs.GetFileLength(f);
                }
                catch (Exception ex) when (ex is IOException or NotSupportedException)
                {
                    // the size is not known
                }

                yield return new ContainerEntry(Join(folder, f), false, size, Time(fs, f));
            }
        }
    }

    // NTFS lists its own metadata files ($MFT, $Bitmap...) at the top; they are not anyone's files
    private static bool IsMeta(string path) => path.TrimStart('\\').StartsWith('$') && !path.TrimStart('\\').Contains('\\');

    private static DateTimeOffset? Time(DiscFileSystem fs, string path)
    {
        try
        {
            return new DateTimeOffset(fs.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or NotImplementedException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static string Join(string folder, string path) => ContainerPaths.Combine(folder, path.Replace('\\', '/'));

    /// <summary>Makes the container changes to a writable file system (paths already within it, '/'-separated).</summary>
    public static void Apply(DiscFileSystem fs, string path, ContainerChange change)
    {
        string p = path.Replace('/', '\\');
        switch (change)
        {
            case ContainerChange.AddFile add:
            {
                string? parent = Path.GetDirectoryName(p);
                if (!string.IsNullOrEmpty(parent) && !fs.DirectoryExists(parent)) fs.CreateDirectory(parent);
                if (fs.DirectoryExists(p)) fs.DeleteDirectory(p, true);
                using var source = File.OpenRead(add.SourceFile);
                using var target = fs.OpenFile(p, FileMode.Create, FileAccess.ReadWrite);
                source.CopyTo(target);
                break;
            }
            case ContainerChange.AddDirectory:
                if (!fs.DirectoryExists(p)) fs.CreateDirectory(p);
                break;
            case ContainerChange.Remove:
                if (fs.DirectoryExists(p)) fs.DeleteDirectory(p, true);
                else if (fs.FileExists(p)) fs.DeleteFile(p);
                break;
        }
    }

    /// <summary>The bytes the files under <paramref name="directory" /> take up.</summary>
    public static long SizeOf(string directory)
    {
        return new DirectoryInfo(directory).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => f.Length);
    }
}

/// <summary>
///     A virtual hard disk (or a raw disk or floppy image): seen as a folder of the files on its file systems -- a folder for
///     each volume when it has several -- and as a table of its volumes. NTFS and FAT volumes can be changed in place; a new
///     disk is made with one NTFS volume (one FAT volume for a floppy image).
/// </summary>
public abstract class DiskImageFormat(string displayName, string fileExtension, string contentType) : IContainerFormat, ITableFile
{
    /// <summary>
    ///     The size of a new, empty disk (one made from a folder is sized to what is in it); the files grow only as they are
    ///     written to, for every type but raw images.
    /// </summary>
    public const long EmptyCapacity = 1L << 30;

    public string DisplayName   { get; } = displayName;
    public string FileExtension { get; } = fileExtension;
    public string ContentType   { get; } = contentType;

    public virtual bool CanWrite => true;

    /// <summary>Opens the disk image and the file systems on it.</summary>
    public static DiskSession Open(string path, FileAccess access = FileAccess.Read)
    {
        DiscSetup.Ensure();
        var disk = VirtualDisk.OpenDisk(path, access) ?? throw new InvalidDataException($"{Path.GetFileName(path)} is not a disk image this application reads.");
        try
        {
            return new DiskSession(disk);
        }
        catch
        {
            disk.Dispose();
            throw;
        }
    }

    public IReadOnlyList<ContainerEntry> List(string container, CancellationToken cancel = default)
    {
        using var session = Open(container);
        var       entries = new List<ContainerEntry>();
        foreach (var v in session.Volumes)
        {
            if (v.Folder.Length > 0) entries.Add(new ContainerEntry(v.Folder, true, 0));
            entries.AddRange(DiscFiles.Walk(v.FileSystem, v.Folder, cancel));
        }

        return ContainerPaths.Complete(entries);
    }

    public Stream OpenEntry(string container, string entry)
    {
        using var session = Open(container);
        var (volume, path) = session.Resolve(entry);
        if (!volume.FileSystem.FileExists(path)) throw new FileNotFoundException($"\"{entry}\" is not on the disk.", entry);

        using var source = volume.FileSystem.OpenFile(path, FileMode.Open, FileAccess.Read);
        return ContainerPaths.Buffer(source, source.Length);
    }

    /// <summary>Makes a new, blank disk of <paramref name="capacity" /> bytes at <paramref name="path" /> (no partitions yet).</summary>
    protected abstract VirtualDisk CreateBlank(string path, long capacity);

    /// <summary>Makes a new, blank disk at <paramref name="path" /> (for converting one disk image into another).</summary>
    public VirtualDisk CreateBlankDisk(string path, long capacity)
    {
        DiscSetup.Ensure();
        return CreateBlank(path, capacity);
    }

    /// <summary>Partitions and formats a blank disk.</summary>
    protected virtual void Format(VirtualDisk disk)
    {
        BiosPartitionTable.Initialize(disk, WellKnownPartitionType.WindowsNtfs);
        var volume = new VolumeManager(disk).GetLogicalVolumes()[0];
        NtfsFileSystem.Format(volume, "Silo").Dispose();
    }

    public void Create(string container) => Make(container, EmptySize);

    /// <summary>The size of a new, empty disk of this type.</summary>
    protected virtual long EmptySize => EmptyCapacity;

    /// <summary>The size of a disk made to hold <paramref name="needed" /> bytes of files, with room for the file system and to spare.</summary>
    protected virtual long CapacityFor(long needed) => Math.Max(64L << 20, (long)(needed * 1.3) + (32L << 20));

    /// <summary>Makes a disk of the size the folder's files need (with room to spare), then puts them on it.</summary>
    public void CreateFrom(string container, string directory, CancellationToken cancel = default)
    {
        long needed = DiscFiles.SizeOf(directory);
        Make(container, CapacityFor(needed));
        Update(container, ContainerPaths.ChangesToAdd(directory), cancel);
    }

    private void Make(string container, long capacity)
    {
        DiscSetup.Ensure();
        if (File.Exists(container)) File.Delete(container);
        using var disk = CreateBlank(container, capacity);
        Format(disk);
    }

    public void Update(string container, IReadOnlyList<ContainerChange> changes, CancellationToken cancel = default)
    {
        if (!CanWrite) throw new NotSupportedException($"{DisplayName}s cannot be changed.");

        using var session = Open(container, FileAccess.ReadWrite);
        foreach (var change in changes)
        {
            cancel.ThrowIfCancellationRequested();
            string entry = change switch
                           {
                               ContainerChange.AddFile a      => a.Path,
                               ContainerChange.AddDirectory d => d.Path,
                               ContainerChange.Remove r       => r.Path,
                               _                              => string.Empty
                           };
            var (volume, path) = session.Resolve(entry);
            if (!volume.FileSystem.CanWrite) throw new NotSupportedException($"The {volume.Description} volume cannot be written to here.");
            DiscFiles.Apply(volume.FileSystem, path, change);
        }
    }

    // ---- the volumes as a table ------------------------------------------------------------------------------

    public IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null)
    {
        return
        [
            new TableResult("Volumes", TableUris.For(path, "Volumes"), () =>
            {
                using var session = Open(path);
                return (["Folder", "File System", "Label", "Size", "Writable", "Disk Capacity"],
                        session.Volumes.Select(v => (IReadOnlyList<string>)[v.Folder, v.FileSystem.FriendlyName, v.FileSystem.VolumeLabel ?? string.Empty,
                                                                             v.Size.ToString(), v.FileSystem.CanWrite ? "yes" : "no", session.Disk.Capacity.ToString()])
                               .ToList());
            })
        ];
    }

    public IEnumerable<ITabularDataSource> Read(FileStream stream) => OpenTables(stream.Name, this);

    public IEnumerable<DataVerb> GetSupportedVerbs() => [];

    public override string ToString() => DisplayName;
}

/// <summary>A Hyper-V virtual hard disk (<c>.vhdx</c>).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class VhdxFormat() : DiskImageFormat("Hyper-V Virtual Hard Disk", "vhdx,avhdx", "application/x-vhdx")
{
    protected override VirtualDisk CreateBlank(string path, long capacity) =>
        DiscUtils.Vhdx.Disk.InitializeDynamic(new FileStream(path, FileMode.Create, FileAccess.ReadWrite), Ownership.Dispose, capacity, null, BlockSize);

    // 1 MB blocks rather than the default 32 MB: a disk that holds a few files stays a few megabytes
    private const long BlockSize = 1L << 20;
}

/// <summary>A Virtual PC / Hyper-V virtual hard disk (<c>.vhd</c>).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class VhdFormat() : DiskImageFormat("Virtual Hard Disk", "vhd,avhd", "application/x-vhd")
{
    protected override VirtualDisk CreateBlank(string path, long capacity) =>
        DiscUtils.Vhd.Disk.InitializeDynamic(new FileStream(path, FileMode.Create, FileAccess.ReadWrite), Ownership.Dispose, capacity);
}

/// <summary>A VirtualBox disk image (<c>.vdi</c>).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class VdiFormat() : DiskImageFormat("VirtualBox Disk Image", "vdi", "application/x-virtualbox-vdi")
{
    protected override VirtualDisk CreateBlank(string path, long capacity) =>
        DiscUtils.Vdi.Disk.InitializeDynamic(new FileStream(path, FileMode.Create, FileAccess.ReadWrite), Ownership.Dispose, capacity);
}

/// <summary>A VMware virtual disk (<c>.vmdk</c>; a new one is a single sparse file).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class VmdkFormat() : DiskImageFormat("VMware Virtual Disk", "vmdk", "application/x-vmdk")
{
    protected override VirtualDisk CreateBlank(string path, long capacity) =>
        DiscUtils.Vmdk.Disk.Initialize(path, capacity, DiscUtils.Vmdk.DiskCreateType.MonolithicSparse);
}

/// <summary>
///     A raw disk or floppy image (<c>.img</c>, <c>.ima</c>, <c>.vfd</c>): the bytes of the disk, one after the other. A new one
///     is a 1.44 MB FAT floppy when what goes on it fits, else a disk of one FAT32 volume (which takes its full size on disk).
/// </summary>
[Singleton(typeof(IFileFormat))]
public sealed class RawDiskImageFormat() : DiskImageFormat("Disk Image", "img,ima,vfd,flp,dsk", "application/x-raw-disk-image")
{
    private const long FloppyBytes = 1_474_560;

    protected override VirtualDisk CreateBlank(string path, long capacity)
    {
        var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite);
        return capacity <= FloppyBytes
                   ? DiscUtils.Raw.Disk.Initialize(stream, Ownership.Dispose, FloppyDiskType.HighDensity)
                   : DiscUtils.Raw.Disk.Initialize(stream, Ownership.Dispose, capacity);
    }

    protected override void Format(VirtualDisk disk)
    {
        if (disk.Capacity <= FloppyBytes)
        {
            DiscUtils.Fat.FatFileSystem.FormatFloppy(disk.Content, FloppyDiskType.HighDensity, "SILO").Dispose();
            return;
        }

        BiosPartitionTable.Initialize(disk, WellKnownPartitionType.WindowsFat);
        DiscUtils.Fat.FatFileSystem.FormatPartition(disk, 0, "SILO").Dispose();
    }

    protected override long EmptySize => FloppyBytes;

    protected override long CapacityFor(long needed) =>
        needed + needed / 8 + 64 * 1024 <= FloppyBytes ? FloppyBytes : Math.Max(64L << 20, (long)(needed * 1.3) + (16L << 20));
}

/// <summary>An Apple disk image (<c>.dmg</c>; HFS+ volumes are read, not written).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class DmgFormat() : DiskImageFormat("Apple Disk Image", "dmg", "application/x-apple-diskimage")
{
    public override bool CanWrite => false;

    protected override VirtualDisk CreateBlank(string path, long capacity) => throw new NotSupportedException("Apple disk images are not made here.");
}
