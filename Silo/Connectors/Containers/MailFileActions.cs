using MimeKit;
using MimeKit.Cryptography;
using Serilog;
using Silo.Connectors.File;
using Silo.Providers.Action;
using Silo.Providers.Archive;
using Silo.Providers.Format.Containers;
using Silo.Providers.Format.Mail;

namespace Silo.Connectors.Containers;

/// <summary>
///     The commands of a mail file: check its S/MIME signatures (an <c>.eml</c>, <c>.p7m</c> or <c>.p7s</c>), take its
///     attachments out into a folder, split a mailbox into <c>.eml</c> files.
/// </summary>
public class MailFileActions : IActionProvider<FileModel>
{
    private const string MailGroup = "Mail";

    public IEnumerable<ProvidedCommand> GetCommands(FileModel f)
    {
        if (f.Kind != FileKind.File) yield break;

        var format = ContainerFormats.For(f.Path);
        if (format is EmlFormat or Pkcs7Format)
            yield return ProvidedCommand.From("mail.verify", "_Verify Signatures", () => Report(f.Path), "Certificate",
                                              toolTip: "Checks the S/MIME signatures and whether the signers' certificates are trusted", group: MailGroup,
                                              placement: CommandPlacement.Menu);

        if (format is MimeMessageFormat)
            yield return ProvidedCommand.From("mail.saveparts", "Save _Attachments To...", () => ExtractTo(f.Path, format, "attachments"), "TbSave",
                                              toolTip: "Writes the message's text, HTML and attachments into a folder", group: MailGroup, placement: CommandPlacement.Menu);

        if (format is MboxFormat)
            yield return ProvidedCommand.From("mail.split", "_Split Into Messages...", () => ExtractTo(f.Path, format, "messages"), "TbSave",
                                              toolTip: "Writes every message of the mailbox to a folder as an .eml file", group: MailGroup, placement: CommandPlacement.Menu);
    }

    /// <summary>The verdict on each signature of the file, one line each.</summary>
    public static IReadOnlyList<string> Verify(string path)
    {
        if (ContainerFormats.For(path) is Pkcs7Format) return Pkcs7Format.Verify(Pkcs7Format.Load(path));

        CryptographyModule.Initialize();
        var message = MimeMessage.Load(path);
        if (message.Body is not MultipartSigned signed) return ["The message is not signed (it has no multipart/signed body)."];

        using var context = new WindowsSecureMimeContext();
        var       lines   = new List<string>();
        foreach (var signature in signed.Verify(context))
        {
            string who = signature.SignerCertificate?.Email ?? signature.SignerCertificate?.Name ?? "(unknown signer)";
            try
            {
                lines.Add(signature.Verify() ? $"{who}: the signature is valid." : $"{who}: the signature is NOT valid.");
            }
            catch (DigitalSignatureVerifyException ex)
            {
                lines.Add($"{who}: the signature could not be checked: {ex.Message}");
            }
        }

        return lines.Count == 0 ? ["The message carries no signatures."] : lines;
    }

    private static void Report(string path)
    {
        try
        {
            var lines = Verify(path);
            MessageBox.Show(string.Join(Environment.NewLine, lines), "Signatures of " + Path.GetFileName(path), MessageBoxButton.OK,
                            lines.Any(l => l.Contains("NOT valid", StringComparison.Ordinal)) ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Checking the signatures of {Path} failed", path);
            App.Status($"The signatures of {Path.GetFileName(path)} could not be checked: {ex.Message}");
        }
    }

    private static void ExtractTo(string path, IContainerFormat format, string what)
    {
        var pick = new Microsoft.Win32.OpenFolderDialog { Title = $"Where to save the {what} of {Path.GetFileName(path)}" };
        if (pick.ShowDialog() is not true) return;

        string folder = pick.FolderName;
        _ = Task.Run(() =>
        {
            try
            {
                format.ExtractTo(path, folder);
                App.Status($"Saved the {what} of {Path.GetFileName(path)} to {folder}");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Saving the {What} of {Path} failed", what, path);
                App.Status($"The {what} of {Path.GetFileName(path)} could not be saved: {ex.Message}");
            }
        });
    }
}
