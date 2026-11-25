using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using DiscUtils;
using DiscUtils.Registry;
using Registry = Microsoft.Win32.Registry;
using Silo.Connectors.Containers;
using Silo.Providers.Conversion;
using Silo.Providers.Reflection;
using Telefrag.DI;

namespace Silo.Providers.Format.Disks;

/// <summary>
///     Turns one kind of virtual disk into another (VHD, VHDX, VDI, VMDK, a raw image, from a DMG too), block by block: the
///     partitions and file systems come across as they are. Blocks of zeros are not written, so a dynamic disk stays small.
/// </summary>
[Singleton(typeof(IFileConverter))]
public sealed class DiskImageConverter : IFileConverter
{
    private const int Block = 1 << 20;

    public string DisplayName => "Virtual disks (DiscUtils)";

    public IFileFormat? SourceFormat(string input) => Formats.ForFile(input).OfType<DiskImageFormat>().FirstOrDefault();

    public IReadOnlyList<IFileFormat> TargetsFor(string input)
    {
        if (SourceFormat(input) is not { } source) return [];
        return Formats.All.OfType<DiskImageFormat>().Where(f => f.CanWrite && f.GetType() != source.GetType()).Cast<IFileFormat>().ToList();
    }

    public IReadOnlyList<string> Inspect(string input)
    {
        using var session = DiskImageFormat.Open(input);
        var       lines   = new List<string> { $"Capacity: {session.Disk.Capacity:N0} bytes", $"Partitions: {(session.Disk.IsPartitioned ? session.Disk.Partitions.Count : 0)}" };
        lines.AddRange(session.Volumes.Select(v => $"Volume: {v.Description}, {v.Size:N0} bytes"));
        return lines;
    }

    public FileConversion Convert(string input, IFileFormat target, string output, CancellationToken cancel = default)
    {
        if (target is not DiskImageFormat { CanWrite: true } format) throw new NotSupportedException($"Disks are not written as {target.DisplayName}.");

        DiscSetup.Ensure();
        using var source = VirtualDisk.OpenDisk(input, FileAccess.Read) ?? throw new InvalidDataException($"{Path.GetFileName(input)} is not a disk image.");
        if (File.Exists(output)) File.Delete(output);

        long written = 0;
        using (var copy = format.CreateBlankDisk(output, source.Capacity))
        {
            var from   = source.Content;
            var to     = copy.Content;
            var buffer = new byte[Block];
            from.Position = 0;
            for (long at = 0; at < source.Capacity; at += Block)
            {
                cancel.ThrowIfCancellationRequested();
                int length = (int)Math.Min(Block, source.Capacity - at);
                int read   = 0;
                while (read < length)
                {
                    int n = from.Read(buffer, read, length - read);
                    if (n == 0) break;
                    read += n;
                }

                if (buffer.AsSpan(0, read).IndexOfAnyExcept((byte)0) < 0) continue;

                to.Position = at;
                to.Write(buffer, 0, read);
                written += read;
            }
        }

        return new FileConversion(output, [$"{source.Capacity:N0} bytes of disk; {written:N0} bytes of it held data and were written."]);
    }
}

/// <summary>Writes a registry hive file out as a <c>.reg</c> export, under <c>HKEY_LOCAL_MACHINE\&lt;hive name&gt;</c> (where it would be loaded).</summary>
[Singleton(typeof(IFileConverter))]
public sealed class RegistryHiveConverter : IFileConverter
{
    public string DisplayName => "Registry hive to .reg";

    public IFileFormat? SourceFormat(string input) => Formats.ForFile(input).OfType<RegistryHiveFormat>().FirstOrDefault()
                                                      ?? (File.Exists(input) && RegistryHiveFormat.Sniff(input) ? Formats.Of<RegistryHiveFormat>() : null);

    public IReadOnlyList<IFileFormat> TargetsFor(string input) => SourceFormat(input) is null ? [] : [Formats.Of<RegFileFormat>()];

    public FileConversion Convert(string input, IFileFormat target, string output, CancellationToken cancel = default)
    {
        using var hive   = RegistryHiveFormat.Open(input);
        string    root   = @"HKEY_LOCAL_MACHINE\" + Path.GetFileNameWithoutExtension(input);
        var       text   = new StringBuilder("Windows Registry Editor Version 5.00\r\n");
        var       values = 0;
        foreach (var (path, key) in RegistryHiveFormat.Keys(hive.Root))
        {
            cancel.ThrowIfCancellationRequested();
            text.Append("\r\n[").Append(path.Length == 0 ? root : root + "\\" + path).Append("]\r\n");
            foreach (string name in key.GetValueNames())
            {
                text.Append(name.Length == 0 ? "@" : Quote(name)).Append('=').Append(Data(key, name)).Append("\r\n");
                values++;
            }
        }

        File.WriteAllText(output, text.ToString(), Encoding.Unicode);
        return new FileConversion(output, [$"{values:N0} values written under {root}."]);
    }

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string Data(RegistryKey key, string name)
    {
        var    type = key.GetValueType(name);
        object? data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return type switch
               {
                   RegistryValueType.String                       => Quote(data as string ?? string.Empty),
                   RegistryValueType.Dword                        => "dword:" + System.Convert.ToUInt32(data, CultureInfo.InvariantCulture).ToString("x8"),
                   RegistryValueType.ExpandString                 => Hex(2, Encoding.Unicode.GetBytes((data as string ?? string.Empty) + "\0")),
                   RegistryValueType.MultiString                  => Hex(7, Encoding.Unicode.GetBytes(string.Join("\0", data as string[] ?? []) + "\0\0")),
                   RegistryValueType.Qword                        => Hex(11, BitConverter.GetBytes(System.Convert.ToUInt64(data, CultureInfo.InvariantCulture))),
                   _                                              => Hex(type == RegistryValueType.Binary ? null : (int)type, data as byte[] ?? [])
               };
    }

    private static string Hex(int? kind, byte[] bytes)
    {
        string head = kind is null ? "hex:" : $"hex({kind:x}):";
        return head + string.Join(",", bytes.Select(b => b.ToString("x2")));
    }
}

/// <summary>
///     The virtual disks Windows keeps for the person: each WSL distribution's disk, Docker Desktop's disks, and the disks in
///     Hyper-V's default folder. Each opens as an archive (a WSL disk only while that distribution is not running).
/// </summary>
[Singleton(typeof(IDiscovery<DestinationEntry>))]
public sealed class VirtualDiskDiscovery : IDiscovery<DestinationEntry>
{
    public string        DisplayName => "Virtual Disks (WSL, Docker, Hyper-V)";
    public DiscoveryType Type        => DiscoveryType.Quick;

    public async IAsyncEnumerable<Discovered<DestinationEntry>> DiscoverAsync([EnumeratorCancellation] CancellationToken cancel)
    {
        await Task.Yield();
        foreach (var (name, path, detail) in Find())
        {
            cancel.ThrowIfCancellationRequested();
            var uri = ContainerUris.For(ContainerUris.ArchiveScheme, path);
            yield return new Discovered<DestinationEntry>(this, uri, new DestinationEntry(name, uri, detail));
        }
    }

    /// <summary>The disks found: a name, the file, and where it was found.</summary>
    public static IEnumerable<(string Name, string Path, string Detail)> Find()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using (var lxss = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
            if (lxss is not null)
                foreach (string id in lxss.GetSubKeyNames())
                {
                    using var distro = lxss.OpenSubKey(id);
                    if (distro?.GetValue("BasePath") is not string basePath) continue;

                    string disk = Path.Combine(basePath.Replace(@"\\?\", string.Empty), "ext4.vhdx");
                    if (File.Exists(disk) && seen.Add(disk)) yield return (distro.GetValue("DistributionName") as string ?? id, disk, "WSL distribution");
                }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (string disk in Files(Path.Combine(local, "Docker", "wsl"), "*.vhdx"))
            if (seen.Add(disk)) yield return ($"Docker: {Path.GetFileName(Path.GetDirectoryName(disk))}", disk, "Docker Desktop");

        string hyperV = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows", "Virtual Hard Disks");
        foreach (string pattern in new[] { "*.vhdx", "*.vhd" })
        foreach (string disk in Files(hyperV, pattern))
            if (seen.Add(disk)) yield return (Path.GetFileNameWithoutExtension(disk), disk, "Hyper-V");
    }

    private static IEnumerable<string> Files(string folder, string pattern)
    {
        if (!Directory.Exists(folder)) return [];
        try
        {
            return Directory.GetFiles(folder, pattern, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3 });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
