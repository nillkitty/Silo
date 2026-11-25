using System.IO;
using System.Text;
using MimeKit;
using MimeKit.IO;
using MimeKit.IO.Filters;
using MimeKit.Tnef;
using Silo.Contracts.ConnectorServices;
using Silo.Providers.Archive;
using Silo.Providers.Data.Source;
using Silo.Providers.Document;
using Silo.Providers.Format.Containers;
using Silo.Providers.Format.Tables;
using Silo.Providers.Reflection;
using Telefrag.DI;

namespace Silo.Providers.Format.Mail;

/// <summary>
///     A file that holds one mail message (MIME), seen as a folder of its text, HTML, headers, attachments and inline parts,
///     and as tables of its headers, addresses and attachments.
/// </summary>
public abstract class MimeMessageFormat(string displayName, string fileExtension, string contentType)
    : IContainerFormat, IDocumentProvider<MimeMessage>, ITableFile, Diagramming.IBindableFormat
{
    /// <summary>A bound diagram node reads the message as JSON (see <see cref="MimeMessageAdapter.ToJson" />).</summary>
    public object? Bind(Uri uri) => uri.IsFile ? MimeMessageAdapter.ToJson(Load(uri.LocalPath)) : null;

    // without it MimeKit parses multipart/signed and application/pkcs7-mime as plain parts
    static MimeMessageFormat() => MimeKit.Cryptography.CryptographyModule.Initialize();

    public string DisplayName   { get; } = displayName;
    public string FileExtension { get; } = fileExtension;
    public string ContentType   { get; } = contentType;

    public virtual bool CanWrite => false;

    /// <summary>The message in the file.</summary>
    public abstract MimeMessage Load(string path);

    public IReadOnlyList<ContainerEntry> List(string container, CancellationToken cancel = default) => MailParts.List(Load(container));

    public Stream OpenEntry(string container, string entry) => MailParts.Open(Load(container), entry);

    public virtual void Create(string container) => throw new NotSupportedException($"{DisplayName}s are not made here.");

    public virtual void Update(string container, IReadOnlyList<ContainerChange> changes, CancellationToken cancel = default) =>
        throw new NotSupportedException($"{DisplayName}s cannot be changed.");

    public IEnumerable<MimeMessage> Read(FileStream stream)
    {
        yield return Load(stream.Name);
    }

    public IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null) => MailParts.Tables(Load(path), path, owner);

    IEnumerable<ITabularDataSource> IDocumentProvider<ITabularDataSource>.Read(FileStream stream) => OpenTables(stream.Name, this);

    public IEnumerable<DataVerb> GetSupportedVerbs() => [];

    public override string ToString() => DisplayName;
}

/// <summary>
///     An email message (<c>.eml</c>): read, written, and changed as a folder -- a file put in becomes an attachment (or, named
///     Message.txt or Message.html, the text or HTML of the message), and an attachment taken out is removed.
/// </summary>
/// <remarks>A changed message is built again from its text, HTML, attachments and inline parts, so a signature it had no longer holds.</remarks>
[Singleton(typeof(IFileFormat))]
public sealed class EmlFormat() : MimeMessageFormat("Email Message", "eml", "message/rfc822"), IDocumentWriter<MimeMessage>
{
    public override bool CanWrite => true;

    public override MimeMessage Load(string path) => MimeMessage.Load(path);

    public void Write(Stream stream, IEnumerable<MimeMessage> documents)
    {
        foreach (var m in documents.Take(1)) m.WriteTo(stream);
    }

    public override void Create(string container)
    {
        var message = new MimeMessage { Subject = "New message", Date = DateTimeOffset.Now };
        message.From.Add(new MailboxAddress(Environment.UserName, $"{Environment.UserName}@localhost"));
        message.Body = new TextPart("plain") { Text = string.Empty };
        Save(message, container);
    }

    public override void Update(string container, IReadOnlyList<ContainerChange> changes, CancellationToken cancel = default)
    {
        var message = Load(container);
        var builder = new BodyBuilder { TextBody = message.TextBody, HtmlBody = message.HtmlBody };
        var entries = MailParts.Entries(message).Where(e => e.Entity is not null).ToList();
        var kept    = entries.ToDictionary(e => e.Path, e => e.Entity!, StringComparer.OrdinalIgnoreCase);

        foreach (var change in changes)
        {
            cancel.ThrowIfCancellationRequested();
            switch (change)
            {
                case ContainerChange.AddFile { Path: var p, SourceFile: var source } when IsBody(p, MailParts.TextBody):
                    builder.TextBody = File.ReadAllText(source);
                    break;
                case ContainerChange.AddFile { Path: var p, SourceFile: var source } when IsBody(p, MailParts.HtmlBody):
                    builder.HtmlBody = File.ReadAllText(source);
                    break;
                case ContainerChange.AddFile add:
                {
                    string path = ContainerPaths.Normalize(add.Path);
                    kept[path] = new MimePart(MimeTypes.GetMimeType(add.SourceFile))
                                 {
                                     FileName                = Path.GetFileName(path),
                                     Content                 = new MimeContent(new MemoryStream(File.ReadAllBytes(add.SourceFile))),
                                     ContentDisposition      = new ContentDisposition(path.StartsWith(MailParts.Inline + "/", StringComparison.OrdinalIgnoreCase) ? ContentDisposition.Inline : ContentDisposition.Attachment),
                                     ContentTransferEncoding = ContentEncoding.Base64
                                 };
                    break;
                }
                case ContainerChange.Remove { Path: var p } when IsBody(p, MailParts.TextBody):
                    builder.TextBody = null;
                    break;
                case ContainerChange.Remove { Path: var p } when IsBody(p, MailParts.HtmlBody):
                    builder.HtmlBody = null;
                    break;
                case ContainerChange.Remove remove:
                {
                    string path = ContainerPaths.Normalize(remove.Path);
                    foreach (string key in kept.Keys.Where(k => ContainerPaths.IsSameOrInside(k, path)).ToList()) kept.Remove(key);
                    break;
                }
            }
        }

        foreach (var (path, entity) in kept)
        {
            if (path.StartsWith(MailParts.Inline + "/", StringComparison.OrdinalIgnoreCase)) builder.LinkedResources.Add(entity);
            else builder.Attachments.Add(entity);
        }

        message.Body = builder.ToMessageBody();
        Save(message, container);
    }

    private static bool IsBody(string path, string name) => string.Equals(ContainerPaths.Normalize(path), name, StringComparison.OrdinalIgnoreCase);

    private static void Save(MimeMessage message, string path)
    {
        string next = Staging.BesideFile(path);
        try
        {
            message.WriteTo(next);
            File.Move(next, path, true);
        }
        finally
        {
            if (File.Exists(next)) File.Delete(next);
        }
    }
}

/// <summary>An Apple Mail message (<c>.emlx</c>): the size of the message on the first line, the message, then a property list.</summary>
[Singleton(typeof(IFileFormat))]
public sealed class EmlxFormat() : MimeMessageFormat("Apple Mail Message", "emlx", "message/x-emlx")
{
    public override MimeMessage Load(string path)
    {
        var bytes   = File.ReadAllBytes(path);
        int newline = Array.IndexOf(bytes, (byte)'\n');
        if (newline < 0 || !int.TryParse(Encoding.ASCII.GetString(bytes, 0, newline).Trim(), out int length))
            throw new InvalidDataException("The file does not start with the size of the message, as an .emlx does.");

        length = Math.Min(length, bytes.Length - newline - 1);
        using var stream = new MemoryStream(bytes, newline + 1, length, false);
        return MimeMessage.Load(stream);
    }
}

/// <summary>A web page saved with its pictures and styles in one MIME file (<c>.mhtml</c>), seen as a folder of those files.</summary>
[Singleton(typeof(IFileFormat))]
public sealed class MhtmlFormat() : MimeMessageFormat("MHTML Web Archive", "mhtml,mht", "multipart/related"), IWebDocumentFormat
{
    public override MimeMessage Load(string path) => MimeMessage.Load(path);
}

/// <summary>
///     A mailbox file (<c>.mbox</c>): many messages, one after the other. Seen as a folder of <c>.eml</c> files (which can be
///     added and removed) and as a table of its messages.
/// </summary>
[Singleton(typeof(IFileFormat))]
public sealed class MboxFormat : IContainerFormat, IDocumentProvider<MimeMessage>, IDocumentWriter<MimeMessage>, ITableFile
{
    static MboxFormat() => MimeKit.Cryptography.CryptographyModule.Initialize();

    public string DisplayName   => "Mailbox";
    public string FileExtension => "mbox,mbx";
    public string ContentType   => "application/mbox";
    public bool   CanWrite      => true;

    /// <summary>Whether the file starts the way a mailbox does (with a <c>From </c> line), for mailboxes that have no extension.</summary>
    public static bool Sniff(string path)
    {
        try
        {
            Span<byte> head = stackalloc byte[5];
            using var  file = File.OpenRead(path);
            return file.Read(head) == 5 && head.SequenceEqual("From "u8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The messages of the mailbox, in order, with the file name each is listed under.</summary>
    public static IReadOnlyList<(string Name, MimeMessage Message)> Messages(string path, CancellationToken cancel = default)
    {
        using var stream = File.OpenRead(path);
        var       parser = new MimeParser(stream, MimeFormat.Mbox);
        var       list   = new List<(string, MimeMessage)>();
        var       used   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!parser.IsEndOfStream)
        {
            cancel.ThrowIfCancellationRequested();
            var    message = parser.ParseMessage(cancel);
            string stem    = $"{list.Count + 1:0000} - {MailParts.Safe(message.Subject is { Length: > 0 } s ? s : "(no subject)")}";
            string name    = stem + ".eml";
            for (var i = 2; !used.Add(name); i++) name = $"{stem} ({i}).eml";
            list.Add((name, message));
        }

        return list;
    }

    public IReadOnlyList<ContainerEntry> List(string container, CancellationToken cancel = default)
    {
        return Messages(container, cancel).Select(m => new ContainerEntry(m.Name, false, Size(m.Message), m.Message.Date == DateTimeOffset.MinValue ? null : m.Message.Date)).ToList();
    }

    public Stream OpenEntry(string container, string entry)
    {
        string wanted = ContainerPaths.Normalize(entry);
        var    found  = Messages(container).FirstOrDefault(m => string.Equals(m.Name, wanted, StringComparison.OrdinalIgnoreCase));
        if (found.Message is null) throw new FileNotFoundException($"\"{entry}\" is not in the mailbox.", entry);

        var buffer = new MemoryStream();
        found.Message.WriteTo(buffer);
        buffer.Position = 0;
        return buffer;
    }

    public void Create(string container) => File.WriteAllBytes(container, []);

    public void Update(string container, IReadOnlyList<ContainerChange> changes, CancellationToken cancel = default)
    {
        var messages = Messages(container, cancel).ToList();
        foreach (var change in changes)
        {
            cancel.ThrowIfCancellationRequested();
            switch (change)
            {
                case ContainerChange.AddFile add:
                {
                    var    message = MimeMessage.Load(add.SourceFile);
                    string name    = ContainerPaths.Normalize(add.Path);
                    int    at      = messages.FindIndex(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (at >= 0) messages[at] = (name, message);
                    else messages.Add((name, message));
                    break;
                }
                case ContainerChange.Remove remove:
                    messages.RemoveAll(m => string.Equals(m.Name, ContainerPaths.Normalize(remove.Path), StringComparison.OrdinalIgnoreCase));
                    break;
            }
        }

        string next = Staging.BesideFile(container);
        try
        {
            using (var output = File.Create(next)) WriteMbox(output, messages.Select(m => m.Message));
            File.Move(next, container, true);
        }
        finally
        {
            if (File.Exists(next)) File.Delete(next);
        }
    }

    /// <summary>Writes messages as a mailbox: each after a <c>From </c> line, with its own lines that start "From " quoted.</summary>
    public static void WriteMbox(Stream output, IEnumerable<MimeMessage> messages)
    {
        foreach (var message in messages)
        {
            string sender = message.From.Mailboxes.FirstOrDefault()?.Address ?? "MAILER-DAEMON";
            var    date   = (message.Date == DateTimeOffset.MinValue ? DateTimeOffset.Now : message.Date).UtcDateTime;
            var    marker = Encoding.ASCII.GetBytes($"From {sender} {date:ddd MMM d HH:mm:ss yyyy}\n");
            output.Write(marker);

            using (var filtered = new FilteredStream(output))
            {
                filtered.Add(new MboxFromFilter());
                message.WriteTo(UnixLines, filtered);
                filtered.Flush();
            }

            output.Write("\n"u8);
        }
    }

    private static readonly FormatOptions UnixLines = MakeUnixLines();

    private static FormatOptions MakeUnixLines()
    {
        var options = FormatOptions.Default.Clone();
        options.NewLineFormat = NewLineFormat.Unix;
        return options;
    }

    public IEnumerable<MimeMessage> Read(FileStream stream) => Messages(stream.Name).Select(m => m.Message);

    public void Write(Stream stream, IEnumerable<MimeMessage> documents) => WriteMbox(stream, documents);

    public IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null)
    {
        return
        [
            new TableResult(Path.GetFileNameWithoutExtension(path), TableUris.For(path, "Messages"),
                            () => (MailParts.RowColumns, Messages(path).Select((m, i) => MailParts.Row(i + 1, m.Message, m.Name)).ToList()))
        ];
    }

    IEnumerable<ITabularDataSource> IDocumentProvider<ITabularDataSource>.Read(FileStream stream) => OpenTables(stream.Name, this);

    public IEnumerable<DataVerb> GetSupportedVerbs() => [];

    private static long Size(MimeMessage message)
    {
        using var counter = new MeasuringStream();
        message.WriteTo(counter);
        return counter.Length;
    }

    public override string ToString() => DisplayName;
}

/// <summary>
///     A TNEF attachment (<c>winmail.dat</c>, <c>.tnef</c>): what Outlook sends when it wraps a message's formatting and
///     attachments for itself. Seen as the message it holds.
/// </summary>
[Singleton(typeof(IFileFormat))]
public sealed class TnefFormat() : MimeMessageFormat("Outlook TNEF Attachment", "tnef", "application/vnd.ms-tnef")
{
    /// <summary>Whether a file is a TNEF attachment by its name (Outlook names them <c>winmail.dat</c>).</summary>
    public static bool IsWinmail(string path) => string.Equals(Path.GetFileName(path), "winmail.dat", StringComparison.OrdinalIgnoreCase);

    // TNEF names its text's Windows code page (1252...), which .NET only knows once the code pages are registered
    private static readonly Lazy<bool> CodePages = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return true;
    });

    public override MimeMessage Load(string path)
    {
        _ = CodePages.Value;
        var       part    = new TnefPart { Content = new MimeContent(new MemoryStream(File.ReadAllBytes(path))) };
        using var message = part.LoadTnefMessage(null, CancellationToken.None);
        return message.ConvertToMime(null, CancellationToken.None).Message; // the result is not disposed: that would dispose the message it hands back
    }
}
