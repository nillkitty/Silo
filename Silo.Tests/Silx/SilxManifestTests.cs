using System.IO;
using System.IO.Compression;
using Silo.Silx;

namespace Silo.Tests.Silx;

public class SilxManifestTests
{
    [Test]
    public void A_manifest_survives_a_round_trip_with_its_experience_and_code()
    {
        var m = new SilxManifest
                {
                    Title        = "Demo",
                    Author       = "Me",
                    Silo         = "silo/Demo.silo",
                    OpenDocument = true,
                    Experience   = new SilxExperience { Kind = SilxExperienceKind.Fullscreen, Entry = "game/index.html", Width = 800, Height = 450, EscapeCloses = false },
                    Code         = new SilxCode { EntryType = "Demo.Entry" }
                };

        var back = SilxManifest.Parse(m.ToJson());

        Assert.That(back.Id, Is.EqualTo(m.Id));
        Assert.That(back.Title, Is.EqualTo("Demo"));
        Assert.That(back.Silo, Is.EqualTo("silo/Demo.silo"));
        Assert.That(back.OpenDocument, Is.True);
        Assert.That(back.Experience.Kind, Is.EqualTo(SilxExperienceKind.Fullscreen));
        Assert.That(back.Experience.Entry, Is.EqualTo("game/index.html"));
        Assert.That(back.Experience.EscapeCloses, Is.False);
        Assert.That(back.Code?.EntryType, Is.EqualTo("Demo.Entry"));
    }

    [Test]
    public void The_manifest_is_camel_case_and_the_kind_is_a_word()
    {
        var json = new SilxManifest { Experience = new SilxExperience { Kind = SilxExperienceKind.Lightbox } }.ToJson();

        Assert.That(json, Does.Contain("\"experience\""));
        Assert.That(json, Does.Contain("\"lightbox\""));
    }

    [Test]
    public void A_hand_written_manifest_with_defaults_left_out_reads()
    {
        var m = SilxManifest.Parse("""{ "title": "T", "experience": { "kind": "window" } }""");

        Assert.That(m.Format, Is.EqualTo(SilxManifest.CurrentFormat));
        Assert.That(m.Experience.Kind, Is.EqualTo(SilxExperienceKind.Window));
        Assert.That(m.Experience.Entry, Is.EqualTo("index.html"));
        Assert.That(m.Code, Is.Null);
    }

    [TestCase("game.silx", true)]
    [TestCase("GAME.SILX", true)]
    [TestCase("game.silo", false)]
    [TestCase(null, false)]
    public void Silx_paths_are_recognised_by_extension(string? path, bool expected)
    {
        Assert.That(SilxPackage.IsSilxPath(path), Is.EqualTo(expected));
    }

    [Test]
    public void A_package_opens_reports_its_parts_and_keeps_paths_inside_itself()
    {
        string dir  = Path.Combine(Path.GetTempPath(), "silx-test-" + Guid.NewGuid().ToString("N"));
        string path = dir + ".silx";
        Directory.CreateDirectory(Path.Combine(dir, "app"));
        Directory.CreateDirectory(Path.Combine(dir, "silo"));
        File.WriteAllText(Path.Combine(dir, "app", "index.html"), "<p>hi</p>");
        File.WriteAllText(Path.Combine(dir, "silo", "Doc.silo"), "not really a silo");
        File.WriteAllText(Path.Combine(dir, SilxManifest.FileName),
                          new SilxManifest { Title = "P", Silo = "silo/Doc.silo", Experience = new SilxExperience { Kind = SilxExperienceKind.Window } }.ToJson());
        ZipFile.CreateFromDirectory(dir, path);

        try
        {
            using var package = SilxPackage.Open(path);

            Assert.That(package.Manifest.Title, Is.EqualTo("P"));
            Assert.That(package.DocumentPath, Does.EndWith("Doc.silo"));
            Assert.That(File.Exists(Path.Combine(package.AppDirectory, "index.html")), Is.True);
            Assert.That(package.HasCode, Is.False);
            Assert.That(package.Hash, Has.Length.EqualTo(64));
            Assert.That(package.Resolve("../../outside.txt"), Is.Null);
            Assert.That(package.Resolve("app/index.html"), Is.Not.Null);
        }
        finally
        {
            Directory.Delete(dir, true);
            File.Delete(path);
        }
    }

    [Test]
    public void A_zip_without_a_manifest_is_not_a_silx()
    {
        string path = Path.Combine(Path.GetTempPath(), "silx-test-" + Guid.NewGuid().ToString("N") + ".silx");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) zip.CreateEntry("readme.txt");

        try
        {
            Assert.Throws<InvalidDataException>(() => SilxPackage.ReadManifest(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
