using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Silo.Contracts.ConnectorServices;
using Silo.Providers.Archive;
using Silo.Providers.Data.Source;
using Silo.Providers.Document;
using Silo.Providers.Format.Tables;
using Silo.Providers.Reflection;
using Telefrag.DI;

namespace Silo.Providers.Format.Mail;

/// <summary>What a PKCS #7 / CMS file holds, read once.</summary>
/// <param name="Kind">"Signed", "Signed (detached)" or "Encrypted".</param>
/// <param name="Content">The signed content, or the decrypted content; null when detached, or when no certificate here can decrypt it.</param>
/// <param name="Signed">The signed data, for a signed file.</param>
/// <param name="Enveloped">The encrypted data, for an encrypted file.</param>
/// <param name="DecryptError">Why an encrypted file could not be decrypted.</param>
public sealed record Pkcs7Content(string Kind, byte[]? Content, SignedCms? Signed, EnvelopedCms? Enveloped, string? DecryptError)
{
    /// <summary>The certificates the file carries.</summary>
    public IReadOnlyList<X509Certificate2> Certificates =>
        (Signed?.Certificates ?? Enveloped?.Certificates)?.Cast<X509Certificate2>().ToList() ?? [];
}

/// <summary>
///     An S/MIME or CMS file: <c>.p7m</c> (signed or encrypted content) and <c>.p7s</c> (a signature). Seen as a folder of its
///     content (decrypted with a certificate from the person's store when it is encrypted to them), the certificates it carries
///     and a summary of its signatures; and as tables of its signers, certificates and recipients.
/// </summary>
[Singleton(typeof(IFileFormat))]
public sealed class Pkcs7Format : IContainerFormat, ITableFile
{
    public const string Summary = "Signature.txt";

    public string DisplayName   => "PKCS #7 Signed or Encrypted Data";
    public string FileExtension => "p7m,p7s";
    public string ContentType   => "application/pkcs7-mime";
    public bool   CanWrite      => false;

    /// <summary>Reads the file (DER, or base64 / PEM text).</summary>
    public static Pkcs7Content Load(string path)
    {
        byte[] der = Der(File.ReadAllBytes(path));
        try
        {
            var signed = new SignedCms();
            signed.Decode(der);
            byte[] content = signed.ContentInfo.Content;
            return new Pkcs7Content(signed.Detached || content.Length == 0 ? "Signed (detached)" : "Signed", content.Length == 0 ? null : content, signed, null, null);
        }
        catch (CryptographicException)
        {
            // not signed data: encrypted, perhaps
        }

        var enveloped = new EnvelopedCms();
        enveloped.Decode(der);
        try
        {
            enveloped.Decrypt();
            return new Pkcs7Content("Encrypted", enveloped.ContentInfo.Content, null, enveloped, null);
        }
        catch (CryptographicException ex)
        {
            return new Pkcs7Content("Encrypted", null, null, enveloped, ex.Message);
        }
    }

    private static byte[] Der(byte[] bytes)
    {
        if (bytes.Length > 0 && bytes[0] == 0x30) return bytes;

        string text = Encoding.ASCII.GetString(bytes);
        var    body = string.Concat(text.Split('\n').Where(l => !l.StartsWith("-----", StringComparison.Ordinal)).Select(l => l.Trim()));
        try
        {
            return Convert.FromBase64String(body);
        }
        catch (FormatException)
        {
            throw new InvalidDataException("The file is neither DER nor base64 PKCS #7 data.");
        }
    }

    /// <summary>Checks every signature (and, unless only the signature is asked for, the signers' certificate chains); one line each.</summary>
    public static IReadOnlyList<string> Verify(Pkcs7Content content)
    {
        if (content.Signed is not { } signed) return [content.Kind + ": nothing signed to check."];
        if (content.Content is null) return ["The signature is detached: the content it signs is not in the file, so it cannot be checked here."];

        var lines = new List<string>();
        foreach (SignerInfo signer in signed.SignerInfos)
        {
            string who = signer.Certificate?.GetNameInfo(X509NameType.SimpleName, false) ?? "(unknown signer)";
            try
            {
                signer.CheckSignature(true);
                string chain;
                try
                {
                    signer.CheckSignature(false);
                    chain = "the certificate is trusted";
                }
                catch (CryptographicException ex)
                {
                    chain = "the certificate is not trusted here: " + ex.Message.Trim();
                }

                lines.Add($"{who}: the signature is valid; {chain}.");
            }
            catch (CryptographicException ex)
            {
                lines.Add($"{who}: the signature is NOT valid: {ex.Message.Trim()}");
            }
        }

        return lines;
    }

    // ---- as a folder -----------------------------------------------------------------------------------------

    private static List<(string Path, Func<byte[]> Bytes)> Entries(Pkcs7Content content)
    {
        var list = new List<(string, Func<byte[]>)>();
        if (content.Content is { } data) list.Add(("Content" + ExtensionOf(data), () => data));

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cert in content.Certificates)
        {
            string stem = MailParts.Safe(cert.GetNameInfo(X509NameType.SimpleName, false) is { Length: > 0 } cn ? cn : cert.Thumbprint);
            string name = stem + ".cer";
            for (var i = 2; !used.Add(name); i++) name = $"{stem} ({i}).cer";
            list.Add(("Certificates/" + name, () => cert.Export(X509ContentType.Cert)));
        }

        list.Add((Summary, () => Encoding.UTF8.GetBytes(Describe(content))));
        return list;
    }

    private static string ExtensionOf(byte[] data)
    {
        string head = Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 512));
        return head.Contains("Content-Type:", StringComparison.OrdinalIgnoreCase) ? ".eml" : ".bin";
    }

    private static string Describe(Pkcs7Content content)
    {
        var text = new StringBuilder().AppendLine(content.Kind);
        if (content.DecryptError is { } error) text.AppendLine("Not decrypted: " + error.Trim());
        foreach (string line in Verify(content)) text.AppendLine(line);
        return text.ToString();
    }

    public IReadOnlyList<ContainerEntry> List(string container, CancellationToken cancel = default)
    {
        return ContainerPaths.Complete(Entries(Load(container)).Select(e => new ContainerEntry(e.Path, false, e.Bytes().LongLength)));
    }

    public Stream OpenEntry(string container, string entry)
    {
        string wanted = ContainerPaths.Normalize(entry);
        var    found  = Entries(Load(container)).FirstOrDefault(e => string.Equals(e.Path, wanted, StringComparison.OrdinalIgnoreCase));
        if (found.Bytes is null) throw new FileNotFoundException($"\"{entry}\" is not in the file.", entry);
        return new MemoryStream(found.Bytes(), false);
    }

    public void Create(string container) => throw new NotSupportedException("PKCS #7 files are not made here.");

    public void Update(string container, IReadOnlyList<ContainerChange> changes, CancellationToken cancel = default) =>
        throw new NotSupportedException("PKCS #7 files cannot be changed.");

    // ---- as tables -------------------------------------------------------------------------------------------

    public IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null)
    {
        var signers = new TableResult("Signers", TableUris.For(path, "Signers"), () =>
        {
            var content = Load(path);
            var rows = content.Signed?.SignerInfos.Cast<SignerInfo>()
                              .Select(s => (IReadOnlyList<string>)[s.Certificate?.Subject ?? string.Empty, s.Certificate?.Issuer ?? string.Empty,
                                                                    s.Certificate?.SerialNumber ?? string.Empty, SigningTime(s), s.DigestAlgorithm.FriendlyName ?? s.DigestAlgorithm.Value ?? string.Empty])
                              .ToList() ?? [];
            return (["Subject", "Issuer", "Serial", "Signed", "Digest"], rows);
        });

        var certificates = new TableResult("Certificates", TableUris.For(path, "Certificates"), () =>
            (["Subject", "Issuer", "Serial", "Not Before", "Not After", "Thumbprint"],
             Load(path).Certificates.Select(c => (IReadOnlyList<string>)[c.Subject, c.Issuer, c.SerialNumber, c.NotBefore.ToString("yyyy-MM-dd"), c.NotAfter.ToString("yyyy-MM-dd"), c.Thumbprint]).ToList()));

        var recipients = new TableResult("Recipients", TableUris.For(path, "Recipients"), () =>
            (["Type", "Identifier", "Key Encryption"],
             Load(path).Enveloped?.RecipientInfos.Cast<RecipientInfo>()
                       .Select(r => (IReadOnlyList<string>)[r.RecipientIdentifier.Type.ToString(), RecipientId(r.RecipientIdentifier), r.KeyEncryptionAlgorithm.Oid.FriendlyName ?? r.KeyEncryptionAlgorithm.Oid.Value ?? string.Empty])
                       .ToList() ?? []));

        return [signers, certificates, recipients];
    }

    private static string SigningTime(SignerInfo signer)
    {
        foreach (var attribute in signer.SignedAttributes)
            if (attribute.Values.Count > 0 && attribute.Values[0] is Pkcs9SigningTime time)
                return time.SigningTime.ToString("yyyy-MM-dd HH:mm:ss");
        return string.Empty;
    }

    private static string RecipientId(SubjectIdentifier id)
    {
        // an issuer and serial number comes as System.Security.Cryptography.Xml.X509IssuerSerial, which is read by name here
        // rather than referencing that assembly for one struct
        if (id.Value is string ski) return ski;

        var type   = id.Value?.GetType();
        var issuer = type?.GetProperty("IssuerName")?.GetValue(id.Value);
        var serial = type?.GetProperty("SerialNumber")?.GetValue(id.Value);
        return issuer is null ? id.Value?.ToString() ?? string.Empty : $"{issuer}, serial {serial}";
    }

    public IEnumerable<ITabularDataSource> Read(FileStream stream) => OpenTables(stream.Name, this);

    public IEnumerable<DataVerb> GetSupportedVerbs() => [];

    public override string ToString() => DisplayName;
}
