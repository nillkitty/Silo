using Silo.Platform;
using Silo.Providers.Reflection;

namespace Silo.Providers.Format;

/// <summary>
///     The counterpart of <see cref="KnownFileFormat" /> for the kinds of file the application does not know itself but a
///     program on this machine is registered to open: one per extension, made from what Windows says about it
///     (<see cref="SystemFileTypes" />) and called "&lt;AppName&gt; document". <see cref="Formats" /> lists one for each
///     such extension that no other format claims.
/// </summary>
public sealed class SystemMappedFileFormat(SystemFileType type) : IFileFormat
{
    /// <summary>What Windows says about the extension.</summary>
    public SystemFileType Registration { get; } = type;

    public string DisplayName   => Registration.DisplayName;
    public string FileExtension => Registration.Extension;

    /// <summary>The registered MIME type; empty when none is (so <see cref="Formats.ContentTypeOf" /> passes it by).</summary>
    public string ContentType => Registration.MimeType ?? string.Empty;

    /// <summary>What the program that opens the files is called.</summary>
    public string AppName => Registration.AppName;

    /// <summary>The verb opening a file runs (<c>open</c>, <c>edit</c>, <c>play</c>); null when none is named.</summary>
    public string? ActionName => Registration.ActionName;

    /// <summary>The command line of <see cref="ActionName" />, with <c>%1</c> for the file; null for a packaged app.</summary>
    public string? ShellCommand => Registration.ShellCommand;

    /// <summary>The full path of the program; null for a packaged app.</summary>
    public string? TargetExe => Registration.TargetExe;

    /// <summary>A format for each extension a program is registered for, in extension order.</summary>
    public static IEnumerable<SystemMappedFileFormat> All()
    {
        return SystemFileTypes.All.Select(t => new SystemMappedFileFormat(t));
    }

    /// <summary>The display name.</summary>
    public override string ToString()
    {
        return DisplayName;
    }
}
