using Silo.Platform;
using Silo.Providers.Format;

namespace Silo.Tests.Providers;

[TestFixture]
public class SystemMappedFileFormatTests
{
    private static readonly SystemFileType Word =
        new("docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "Word document", "open",
            "\"C:\\Office\\WINWORD.EXE\" /n \"%1\"", @"C:\Office\WINWORD.EXE", "Word");

    [Test]
    public void It_is_what_Windows_says_about_the_extension()
    {
        var format = new SystemMappedFileFormat(Word);

        Assert.That(format.DisplayName,     Is.EqualTo("Word document"));
        Assert.That(format.FileExtension,   Is.EqualTo("docx"));
        Assert.That(format.ContentType,     Is.EqualTo(Word.MimeType));
        Assert.That(format.ActionName,      Is.EqualTo("open"));
        Assert.That(format.TargetExe,       Is.EqualTo(@"C:\Office\WINWORD.EXE"));
        Assert.That(format.Claims("a.DOCX"), Is.True);
    }

    [Test]
    public void Without_a_registered_mime_type_the_content_type_is_left_to_other_formats()
    {
        var format = new SystemMappedFileFormat(Word with { MimeType = null });

        Assert.That(format.ContentType, Is.Empty);
    }

    [Test]
    public void The_registry_scan_finds_what_opens_text_files()
    {
        SystemFileTypes.RefreshAsync().Wait(TimeSpan.FromMinutes(1));

        var txt = SystemFileTypes.ByExtension(".TXT");
        Assert.That(txt, Is.Not.Null, "every Windows machine opens .txt with something");
        Assert.That(txt!.DisplayName, Is.EqualTo(txt.AppName + " document"));
        Assert.That(SystemFileTypes.ByTarget(txt.AppName), Does.Contain(txt));
    }

    [Test]
    public void The_application_s_own_formats_keep_their_extensions()
    {
        SystemFileTypes.RefreshAsync().Wait(TimeSpan.FromMinutes(1));
        Formats.Refresh();

        Assert.That(Formats.ForExtension("json").OfType<SystemMappedFileFormat>(), Is.Empty);
        Assert.That(Formats.ForExtension("txt").OfType<SystemMappedFileFormat>(), Is.Empty);
        Assert.That(Formats.All.OfType<SystemMappedFileFormat>().Select(f => f.FileExtension), Is.Unique);
    }
}
