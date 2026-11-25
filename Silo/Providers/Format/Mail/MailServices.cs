using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using MimeKit;
using Newtonsoft.Json.Linq;
using Silo.Providers.Adapter;
using Silo.Providers.Conversion;
using Silo.Providers.Reflection;
using Telefrag.DI;

namespace Silo.Providers.Format.Mail;

/// <summary>
///     Turns mail files into one another: a TNEF attachment (<c>winmail.dat</c>), an Apple Mail <c>.emlx</c> or a message inside
///     a PKCS #7 file into an <c>.eml</c>; a message into a one-message mailbox; a message's or an MHTML page's HTML into an
///     <c>.html</c> file (pictures and styles inlined), and its text into a <c>.txt</c>.
/// </summary>
[Singleton(typeof(IFileConverter))]
public sealed class MailConverter : IFileConverter
{
    public string DisplayName => "Mail (MimeKit)";

    public IFileFormat? SourceFormat(string input) => FormatOf(input);

    private static IFileFormat? FormatOf(string input)
    {
        if (TnefFormat.IsWinmail(input)) return Formats.Of<TnefFormat>();
        return Formats.ForFile(input).FirstOrDefault(f => f is MimeMessageFormat or MboxFormat or Pkcs7Format);
    }

    public IReadOnlyList<IFileFormat> TargetsFor(string input)
    {
        return FormatOf(input) switch
               {
                   EmlFormat         => [Formats.Of<MboxFormat>(), Formats.Of<HtmlFormat>(), Formats.Of<PlainTextFormat>()],
                   MimeMessageFormat => [Formats.Of<EmlFormat>(), Formats.Of<HtmlFormat>(), Formats.Of<PlainTextFormat>()],
                   Pkcs7Format       => [Formats.Of<EmlFormat>()],
                   _                 => []
               };
    }

    public IReadOnlyList<string> Inspect(string input)
    {
        var message = Message(input);
        return
        [
            $"From: {message.From}", $"To: {message.To}", $"Subject: {message.Subject}", $"Date: {message.Date:yyyy-MM-dd HH:mm}",
            $"Attachments: {message.Attachments.Count()}", $"Text: {(message.TextBody is null ? "no" : "yes")}, HTML: {(message.HtmlBody is null ? "no" : "yes")}"
        ];
    }

    public FileConversion Convert(string input, IFileFormat target, string output, CancellationToken cancel = default)
    {
        var message = Message(input);
        var notes   = new List<string>();
        switch (target)
        {
            case EmlFormat:
                message.WriteTo(output, cancel);
                break;
            case MboxFormat:
            {
                using var file = File.Create(output);
                MboxFormat.WriteMbox(file, [message]);
                break;
            }
            case HtmlFormat:
                File.WriteAllText(output, InlinedHtml(message, notes), Encoding.UTF8);
                break;
            case PlainTextFormat:
                File.WriteAllText(output, message.TextBody ?? HtmlText(message.HtmlBody) ?? string.Empty, Encoding.UTF8);
                if (message.TextBody is null) notes.Add("The message has no plain text; the text was taken out of its HTML.");
                break;
            default:
                throw new NotSupportedException($"Mail is not written as {target.DisplayName}.");
        }

        return new FileConversion(output, notes);
    }

    /// <summary>The message a mail file holds (for a PKCS #7 file, its content, which must be a message).</summary>
    public static MimeMessage Message(string input)
    {
        switch (FormatOf(input))
        {
            case MimeMessageFormat format:
                return format.Load(input);
            case Pkcs7Format:
            {
                var content = Pkcs7Format.Load(input);
                if (content.Content is null) throw new InvalidDataException(content.DecryptError ?? "The file has no content in it (a detached signature).");
                using var stream = new MemoryStream(content.Content);
                return MimeMessage.Load(stream);
            }
            default:
                throw new InvalidDataException($"{Path.GetFileName(input)} is not a mail file.");
        }
    }

    /// <summary>The message's HTML with the pictures and styles it refers to by <c>cid:</c> or location put inline as <c>data:</c> URIs.</summary>
    public static string InlinedHtml(MimeMessage message, List<string>? notes = null)
    {
        string html = message.HtmlBody ?? "<pre>" + System.Net.WebUtility.HtmlEncode(message.TextBody ?? string.Empty) + "</pre>";
        foreach (var part in message.BodyParts.OfType<MimePart>().Where(p => !p.ContentType.IsMimeType("text", "html") && p.Content is not null))
        {
            using var buffer = new MemoryStream();
            part.Content.DecodeTo(buffer);
            string data = $"data:{part.ContentType.MimeType};base64,{System.Convert.ToBase64String(buffer.ToArray())}";
            int    before = html.Length;
            if (part.ContentId is { Length: > 0 } cid) html = html.Replace("cid:" + cid, data, StringComparison.OrdinalIgnoreCase);
            if (part.ContentLocation is { } location) html = html.Replace(location.OriginalString, data, StringComparison.OrdinalIgnoreCase);
            if (html.Length == before && part.IsAttachment) notes?.Add($"{part.FileName ?? part.ContentType.MimeType} is an attachment the HTML does not show; it was left out.");
        }

        return html;
    }

    private static string? HtmlText(string? html)
    {
        if (html is null) return null;
        string text = System.Text.RegularExpressions.Regex.Replace(html, "<(script|style)[^>]*>.*?</\\1>", string.Empty, System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        text = System.Text.RegularExpressions.Regex.Replace(text, "<br\\s*/?>|</p>|</div>|</tr>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        text = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", string.Empty);
        return System.Net.WebUtility.HtmlDecode(text).Trim();
    }
}

/// <summary>
///     Turns mail messages into JSON (their headers, addresses, text, HTML and a list of their parts) and into their MIME text;
///     and MIME text into messages.
/// </summary>
public class MimeMessageAdapter : AdapterBase
{
    public override Type[] ConversionsFor(Type inputType)
    {
        if (typeof(MimeMessage).IsAssignableFrom(inputType)) return [typeof(JObject), typeof(string)];
        return inputType == typeof(string) || inputType == typeof(byte[]) ? [typeof(MimeMessage)] : [];
    }

    protected override object? Convert(object value, Type target)
    {
        switch (value)
        {
            case MimeMessage message when target == typeof(string):
                return message.ToString();
            case MimeMessage message:
                return ToJson(message);
            case string text:
                return MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(text)));
            case byte[] bytes:
                return MimeMessage.Load(new MemoryStream(bytes));
            default:
                return null;
        }
    }

    /// <summary>The message as JSON.</summary>
    public static JObject ToJson(MimeMessage message)
    {
        static JArray Addresses(InternetAddressList list) =>
            new(list.Mailboxes.Select(m => new JObject { ["name"] = m.Name ?? string.Empty, ["address"] = m.Address }));

        return new JObject
               {
                   ["messageId"]   = message.MessageId,
                   ["date"]        = message.Date == DateTimeOffset.MinValue ? null : message.Date.ToString("O"),
                   ["subject"]     = message.Subject,
                   ["from"]        = Addresses(message.From),
                   ["to"]          = Addresses(message.To),
                   ["cc"]          = Addresses(message.Cc),
                   ["bcc"]         = Addresses(message.Bcc),
                   ["headers"]     = new JArray(message.Headers.Select(h => new JObject { ["name"] = h.Field, ["value"] = h.Value })),
                   ["text"]        = message.TextBody,
                   ["html"]        = message.HtmlBody,
                   ["parts"]       = new JArray(MailParts.Entries(message).Where(e => e.Entity is not null)
                                                         .Select(e => new JObject { ["name"] = e.Path, ["type"] = e.Entity!.ContentType.MimeType, ["attachment"] = e.Entity.IsAttachment }))
               };
    }
}

/// <summary>
///     The mail folders of Mozilla Thunderbird profiles on this computer (local folders and the copies of IMAP accounts),
///     which are mailbox files: each found folder of mailboxes is a destination.
/// </summary>
[Singleton(typeof(IDiscovery<DestinationEntry>))]
public sealed class ThunderbirdMailDiscovery : IDiscovery<DestinationEntry>
{
    public string        DisplayName => "Thunderbird Mail Folders";
    public DiscoveryType Type        => DiscoveryType.Quick;

    public async IAsyncEnumerable<Discovered<DestinationEntry>> DiscoverAsync([EnumeratorCancellation] CancellationToken cancel)
    {
        await Task.Yield();
        foreach (var (name, path) in Find())
        {
            cancel.ThrowIfCancellationRequested();
            var uri = new Uri(path);
            yield return new Discovered<DestinationEntry>(this, uri, new DestinationEntry(name, uri, "Thunderbird mailboxes"));
        }
    }

    /// <summary>Each profile's account folders (<c>Mail/*</c>, <c>ImapMail/*</c>).</summary>
    public static IEnumerable<(string Name, string Path)> Find()
    {
        string profiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Thunderbird", "Profiles");
        if (!Directory.Exists(profiles)) yield break;

        foreach (string profile in SafeDirectories(profiles))
        foreach (string kind in new[] { "Mail", "ImapMail" })
        {
            string root = Path.Combine(profile, kind);
            if (!Directory.Exists(root)) continue;

            foreach (string account in SafeDirectories(root))
                yield return ($"{Path.GetFileName(account)} ({Path.GetFileName(profile)})", account);
        }
    }

    private static IEnumerable<string> SafeDirectories(string path)
    {
        try
        {
            return Directory.GetDirectories(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
