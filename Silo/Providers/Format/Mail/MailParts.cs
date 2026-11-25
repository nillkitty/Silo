using System.IO;
using System.Text;
using MimeKit;
using Silo.Providers.Archive;
using Silo.Providers.Data.Source;
using Silo.Providers.Format.Tables;

namespace Silo.Providers.Format.Mail;

/// <summary>One file a mail message is seen as holding: its text, its HTML, its headers, an attachment, an inline part.</summary>
/// <param name="Path">Where it is ('/'-separated).</param>
/// <param name="Entity">The MIME part it comes from; null for the text, HTML and header files made from the message.</param>
/// <param name="Write">Writes the file's content.</param>
public sealed record MailEntry(string Path, MimeEntity? Entity, Action<Stream> Write)
{
    /// <summary>The content, in memory.</summary>
    public byte[] Bytes()
    {
        using var buffer = new MemoryStream();
        Write(buffer);
        return buffer.ToArray();
    }
}

/// <summary>A mail message seen as a folder of files, and as tables of its headers, addresses and attachments.</summary>
public static class MailParts
{
    public const string TextBody = "Message.txt";
    public const string HtmlBody = "Message.html";
    public const string Headers  = "Headers.txt";
    public const string Inline   = "Inline";

    /// <summary>The files of the message: Message.txt, Message.html, Headers.txt, each attachment, and the inline parts under Inline/.</summary>
    public static IReadOnlyList<MailEntry> Entries(MimeMessage message)
    {
        var list = new List<MailEntry>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (message.TextBody is { } text) list.Add(new MailEntry(Take(TextBody, used), null, s => WriteText(s, text)));
        if (message.HtmlBody is { } html) list.Add(new MailEntry(Take(HtmlBody, used), null, s => WriteText(s, html)));
        list.Add(new MailEntry(Take(Headers, used), null, s => message.Headers.WriteTo(s)));

        var counter = 0;
        foreach (var attachment in message.Attachments)
            list.Add(new MailEntry(Take(NameOf(attachment, ++counter), used), attachment, s => WriteEntity(s, attachment)));

        var bodies = new HashSet<MimeEntity>(ReferenceEqualityComparer.Instance);
        foreach (var part in message.BodyParts.OfType<TextPart>().Where(t => !t.IsAttachment && (t.IsPlain || t.IsHtml))) bodies.Add(part);

        foreach (var part in message.BodyParts.Where(p => !p.IsAttachment && !bodies.Contains(p) && p is MimePart))
            list.Add(new MailEntry(Inline + "/" + Take(NameOf(part, ++counter), used), part, s => WriteEntity(s, part)));

        return list;
    }

    /// <summary>The files as container entries.</summary>
    public static IReadOnlyList<ContainerEntry> List(MimeMessage message)
    {
        var modified = message.Date == DateTimeOffset.MinValue ? (DateTimeOffset?)null : message.Date;
        return ContainerPaths.Complete(Entries(message).Select(e => new ContainerEntry(e.Path, false, e.Bytes().LongLength, modified)));
    }

    /// <summary>One file of the message, as a stream of its own.</summary>
    public static Stream Open(MimeMessage message, string entry)
    {
        string wanted = ContainerPaths.Normalize(entry);
        var    found  = Entries(message).FirstOrDefault(e => string.Equals(e.Path, wanted, StringComparison.OrdinalIgnoreCase))
                        ?? throw new FileNotFoundException($"\"{entry}\" is not in the message.", entry);
        return new MemoryStream(found.Bytes(), false);
    }

    /// <summary>The name a part is saved as: its file name, else its content type's name, else one made from its type.</summary>
    public static string NameOf(MimeEntity entity, int counter)
    {
        string? name = entity switch
                       {
                           MessagePart { Message: { } inner } => Safe(inner.Subject is { Length: > 0 } s ? s : "Message " + counter) + ".eml",
                           MimePart part                      => part.FileName ?? part.ContentType.Name ?? NameFromLocation(part),
                           _                                  => null
                       };
        if (!string.IsNullOrWhiteSpace(name)) return Safe(name);

        string ext = MimeTypes.TryGetExtension(entity.ContentType.MimeType, out var e) ? e : ".bin";
        return $"part{counter}{ext}";
    }

    private static string? NameFromLocation(MimePart part)
    {
        if (part.ContentLocation is null) return null;

        string path = part.ContentLocation.IsAbsoluteUri ? part.ContentLocation.AbsolutePath : part.ContentLocation.OriginalString;
        string name = Path.GetFileName(Uri.UnescapeDataString(path.TrimEnd('/')));
        return name.Length > 0 ? name : null;
    }

    /// <summary>A name with the characters a file name cannot have replaced.</summary>
    public static string Safe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string safe  = new string(name.Select(c => invalid.Contains(c) || c == '/' ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return safe.Length == 0 ? "_" : safe.Length > 120 ? safe[..120] : safe;
    }

    private static string Take(string name, ISet<string> used)
    {
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name), candidate = name;
        for (var i = 2; !used.Add(candidate); i++) candidate = $"{stem} ({i}){ext}";
        return candidate;
    }

    private static void WriteText(Stream stream, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        stream.Write(bytes);
    }

    /// <summary>A part's decoded content (an attached message as the message itself).</summary>
    public static void WriteEntity(Stream stream, MimeEntity entity)
    {
        switch (entity)
        {
            case MessagePart { Message: { } inner }:
                inner.WriteTo(stream);
                break;
            case MimePart { Content: { } content }:
                content.DecodeTo(stream);
                break;
            default:
                entity.WriteTo(stream);
                break;
        }
    }

    // ---- tables ----------------------------------------------------------------------------------------------

    /// <summary>The message's headers, addresses and attachments as tables.</summary>
    public static IReadOnlyList<ITabularDataSource> Tables(MimeMessage message, string path, IDataProvider? owner)
    {
        var headers = new TableResult("Headers", TableUris.For(path, "Headers"),
                                      () => (["Name", "Value"], message.Headers.Select(h => (IReadOnlyList<string>)[h.Field, h.Value]).ToList()));

        var addresses = new TableResult("Addresses", TableUris.For(path, "Addresses"), () =>
        {
            var rows = new List<IReadOnlyList<string>>();
            void Add(string field, InternetAddressList list)
            {
                foreach (var mailbox in list.Mailboxes) rows.Add([field, mailbox.Name ?? string.Empty, mailbox.Address]);
            }

            Add("From", message.From);
            Add("Sender", message.Sender is null ? [] : new InternetAddressList([message.Sender]));
            Add("Reply-To", message.ReplyTo);
            Add("To", message.To);
            Add("Cc", message.Cc);
            Add("Bcc", message.Bcc);
            return (["Field", "Name", "Address"], rows);
        });

        var attachments = new TableResult("Attachments", TableUris.For(path, "Attachments"), () =>
        {
            var rows = Entries(message).Where(e => e.Entity is not null)
                                       .Select(e => (IReadOnlyList<string>)[e.Path, e.Entity!.ContentType.MimeType, e.Bytes().LongLength.ToString(),
                                                                             e.Entity.IsAttachment ? "attachment" : "inline", e.Entity.ContentId ?? string.Empty])
                                       .ToList();
            return (["Name", "Type", "Size", "Disposition", "Content-ID"], rows);
        });

        return [headers, addresses, attachments];
    }

    /// <summary>A row describing a message, for a mailbox's table of messages.</summary>
    public static IReadOnlyList<string> Row(int number, MimeMessage m, string name)
    {
        return
        [
            number.ToString(), m.Date == DateTimeOffset.MinValue ? string.Empty : m.Date.ToString("yyyy-MM-dd HH:mm:sszzz"), m.From.ToString(),
            m.To.ToString(), m.Cc.ToString(), m.Subject ?? string.Empty, m.Attachments.Count().ToString(), m.MessageId ?? string.Empty, name
        ];
    }

    public static readonly IReadOnlyList<string> RowColumns = ["No", "Date", "From", "To", "Cc", "Subject", "Attachments", "Message-ID", "File"];
}
