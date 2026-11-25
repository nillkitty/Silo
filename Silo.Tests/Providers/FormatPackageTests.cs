using System.IO;
using System.Text;
using MimeKit;
using Newtonsoft.Json.Linq;
using Silo.Connectors.Containers;
using Silo.Contracts.Core;
using Silo.Providers.Script;
using Silo.Providers.Archive;
using Silo.Providers.Data.Shape;
using Silo.Providers.Data.Source;
using Silo.Providers.Format;
using Silo.Providers.Format.Containers;
using Silo.Providers.Format.Disks;
using Silo.Providers.Format.Mail;
using Silo.Providers.Format.Tables;
using Silo.Tests.Samples;

namespace Silo.Tests.Providers;

/// <summary>The formats DuckDB, MimeKit and DiscUtils bring, read from the files in <c>Samples/</c>.</summary>
[TestFixture]
public class FormatPackageTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp()
    {
        _temp = Path.Combine(Path.GetTempPath(), "silo-formats-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            Directory.Delete(_temp, true);
        }
        catch (IOException)
        {
            // a file still open: left for the temporary folder's own clean-up
        }
    }

    private static string Table(string name) => SampleFiles.Sample("tables", name);
    private static string Mail(string name)  => SampleFiles.Sample("mail", name);
    private static string Disk(string name)  => SampleFiles.Sample("disks", name);

    /// <summary>The sample, or the test skipped when it could not be made (it needs a DuckDB extension).</summary>
    private static string Needed(string path)
    {
        Assume.That(File.Exists(path), $"{Path.GetFileName(path)} was not made (see Samples/README.md)");
        return path;
    }

    /// <summary>Runs a read that needs a DuckDB extension; skipped (not failed) when the extension cannot be had.</summary>
    private static T WithExtension<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("extension", StringComparison.OrdinalIgnoreCase))
        {
            Assert.Inconclusive(ex.Message);
            throw;
        }
    }

    private static List<IReadOnlyList<string>> Rows(ITabularDataSource table) => table.GetRows().ToList();

    // ---- tables ----------------------------------------------------------------------------------------------

    [TestCase("people.parquet")]
    [TestCase("people.csv")]
    [TestCase("people.tsv")]
    [TestCase("people.json")]
    [TestCase("people.jsonl")]
    [TestCase("people.xlsx")]
    [TestCase("people.ods")]
    [TestCase("people.avro")]
    [TestCase("people.arrow")]
    public void The_people_table_reads_the_same_in_every_format(string file)
    {
        string path   = Needed(Table(file));
        var    tables = WithExtension(() => TableFiles.Open(path));

        Assert.That(tables, Has.Count.EqualTo(1));
        Assert.That(tables[0].ColumnNames, Is.EqualTo(new[] { "id", "name", "born", "city", "score" }));
        var rows = WithExtension(() => Rows(tables[0]));
        Assert.That(rows, Has.Count.EqualTo(5));
        Assert.That(rows[4][1], Is.EqualTo("Barbara Liskov, PhD"));
        Assert.That(rows[4][3], Is.EqualTo("Los Angeles, CA"));
    }

    [Test]
    public void A_DuckDB_database_has_its_tables_and_views()
    {
        var tables = TableFiles.Open(Table("orders.duckdb"));

        Assert.That(tables.Select(t => t.CanonicalName), Is.EquivalentTo(new[] { "customers", "orders", "revenue" }));
        var revenue = Rows(tables.Single(t => t.CanonicalName == "revenue"));
        Assert.That(revenue[0][0], Is.EqualTo("Acme Corp"));
        Assert.That(Rows(tables.Single(t => t.CanonicalName == "orders")).Select(r => r[4]), Does.Contain("returned"), "the enum comes out as its label");
    }

    [TestCase("orders.sqlite")]
    [TestCase("orders.db")]
    public void A_SQLite_database_is_read_by_its_content(string file)
    {
        string path = Table(file);

        Assert.That(TableFiles.ReaderFor(path), Is.InstanceOf<SqliteDatabaseFormat>());
        var tables = WithExtension(() => TableFiles.Open(path));
        Assert.That(tables.Select(t => t.CanonicalName), Is.SupersetOf(new[] { "customers", "orders" }));
        Assert.That(WithExtension(() => Rows(tables.Single(t => t.CanonicalName == "customers"))), Has.Count.EqualTo(3));
    }

    [Test]
    public void A_db_file_that_is_not_SQLite_holds_no_tables()
    {
        string path = Path.Combine(_temp, "Thumbs.db");
        File.WriteAllBytes(path, [0xd0, 0xcf, 0x11, 0xe0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]);

        Assert.That(TableFiles.HasTables(path), Is.False);
    }

    [TestCase("places.kml", new[] { "Landmarks", "Routes" })]
    [TestCase("places.geojson", new[] { "places" })]
    [TestCase("places.gpkg", new[] { "places" })]
    [TestCase("places.fgb", new[] { "places" })]
    [TestCase("budget.fods", new[] { "Income", "Expenses" })]
    public void GDAL_files_are_a_table_for_each_layer(string file, string[] layers)
    {
        string path   = Needed(Table(file));
        var    tables = WithExtension(() => TableFiles.Open(path));

        Assert.That(tables.Select(t => t.CanonicalName), Is.SupersetOf(layers));
        Assert.That(WithExtension(() => Rows(tables.First(t => t.CanonicalName == layers[0]))), Is.Not.Empty);
    }

    [Test]
    public void Geometry_comes_out_as_WKT()
    {
        var landmarks = WithExtension(() => TableFiles.Open(Table("places.kml"))).Single(t => t.CanonicalName == "Landmarks");
        int geom      = landmarks.ColumnNames.ToList().FindIndex(c => c.StartsWith("geom", StringComparison.OrdinalIgnoreCase));

        Assert.That(geom, Is.GreaterThanOrEqualTo(0));
        Assert.That(Rows(landmarks)[0][geom], Does.StartWith("POINT"));
    }

    [Test]
    public void A_GPX_file_has_its_waypoints_and_tracks()
    {
        var tables = WithExtension(() => TableFiles.Open(Table("track.gpx")));

        Assert.That(tables.Select(t => t.CanonicalName), Is.SupersetOf(new[] { "waypoints", "tracks", "track_points" }));
        Assert.That(Rows(tables.Single(t => t.CanonicalName == "track_points")), Has.Count.EqualTo(3));
    }

    [Test]
    public void KML_GPX_GML_and_flat_ODS_are_XML_dialects_too()
    {
        foreach (string ext in new[] { "kml", "gpx", "gml", "fods" })
            Assert.That(Formats.SyntaxOf(Formats.ForExtension(ext).First()), Is.InstanceOf<XmlFormat>(), ext);
    }

    [Test]
    public void Tables_that_are_not_DuckDBs_own_are_written_as_text_columns()
    {
        var table = new TableResult("scores", new Uri("silo:test/scores"), () => (["who", "points"], [["ada", "10"], ["alan", "7"]]));
        string parquet = Path.Combine(_temp, "scores.parquet");

        new ParquetFormat().WriteTables(parquet, [table]);

        var back = TableFiles.Open(parquet).Single();
        Assert.That(back.ColumnNames, Is.EqualTo(new[] { "who", "points" }));
        Assert.That(Rows(back).Select(r => r[0]), Is.EqualTo(new[] { "ada", "alan" }));
    }

    [TestCase("copy.duckdb")]
    [TestCase("copy.sqlite")]
    public void A_database_gets_every_table(string file)
    {
        string path = Path.Combine(_temp, file);
        var    from = TableFiles.Open(Table("orders.duckdb"));

        WithExtension(() =>
        {
            ((ITableFileWriter)TableFiles.WriterFor(path)!).WriteTables(path, from);
            return 0;
        });

        var back = WithExtension(() => TableFiles.Open(path));
        Assert.That(back.Select(t => t.CanonicalName), Is.SupersetOf(new[] { "customers", "orders", "revenue" }));
    }

    [Test]
    public void The_table_converter_turns_Parquet_into_CSV()
    {
        var    converter = new TableConverter();
        string input     = Table("people.parquet");
        var    targets   = converter.TargetsFor(input);

        Assert.That(targets.Select(t => t.FileExtension), Does.Contain("csv").And.Not.Contain("parquet,pq"));

        string output = Path.Combine(_temp, "people.csv");
        converter.Convert(input, targets.First(t => t.FileExtension == "csv"), output);
        Assert.That(File.ReadAllText(output), Does.Contain("\"Barbara Liskov, PhD\""));
    }

    [Test]
    public void DuckDB_SQL_keeps_its_database_between_scripts()
    {
        var context = (IScriptContext)new DuckDbSql().CreateContext();
        context.AddVariable("minimum", 2);

        var made = context.RunAsync("CREATE TABLE t AS SELECT range AS n FROM range(5)").Result;
        var read = context.RunAsync("SELECT count(*) AS c FROM t WHERE n >= getvariable('minimum')").Result;

        Assert.That(made.IsSuccessful && read.IsSuccessful, Is.True);
        var result = (ITabularDataSource)((ScriptResult)read).Value!;
        Assert.That(Rows(result)[0][0], Is.EqualTo("3"));
    }

    [Test]
    public void DuckDB_types_are_found_by_name_and_by_NET_type()
    {
        var provider = new DuckDbTypeProvider();

        Assert.That(provider.Lookup(new TypeLookup(new Uri("duckdb:types"), "duckdb", "INTEGER"))?.Name, Is.EqualTo("INTEGER"));
        Assert.That(provider.Lookup(typeof(DateTimeOffset))?.Name, Is.EqualTo("TIMESTAMP WITH TIME ZONE"));
        Assert.That(provider.Lookup(new TypeLookup(new Uri("duckdb:types"), "clr", "INTEGER")), Is.Null);
    }

    // ---- mail ------------------------------------------------------------------------------------------------

    private static List<string> Paths(IContainerFormat format, string path) => format.List(path).Where(e => !e.IsDirectory).Select(e => e.Path).ToList();

    private static string Text(IContainerFormat format, string container, string entry)
    {
        using var stream = format.OpenEntry(container, entry);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Test]
    public void A_message_is_a_folder_of_its_text_headers_attachments_and_inline_parts()
    {
        var format = new EmlFormat();
        var paths  = Paths(format, Mail("rich.eml"));

        Assert.That(paths, Is.SupersetOf(new[] { "Message.txt", "Message.html", "Headers.txt", "report.csv", "notes.txt", "A plain message.eml", "Inline/chart.png" }));
        Assert.That(Text(format, Mail("rich.eml"), "notes.txt"), Does.Contain("budget review"));
    }

    [Test]
    public void Files_put_into_a_message_become_attachments_and_its_text()
    {
        string path = Path.Combine(_temp, "copy.eml");
        File.Copy(Mail("rich.eml"), path);
        string extra = Path.Combine(_temp, "extra.json");
        File.WriteAllText(extra, "{}");
        string text = Path.Combine(_temp, "text.txt");
        File.WriteAllText(text, "New text.");
        var format = new EmlFormat();

        format.Update(path, [new ContainerChange.AddFile("extra.json", extra), new ContainerChange.Remove("notes.txt"), new ContainerChange.AddFile("Message.txt", text)]);

        var paths = Paths(format, path);
        Assert.That(paths, Does.Contain("extra.json").And.Not.Contain("notes.txt").And.Contain("Inline/chart.png"));
        Assert.That(Text(format, path, "Message.txt"), Is.EqualTo("New text."));
    }

    [Test]
    public void A_mailbox_is_a_folder_of_messages_and_a_table()
    {
        var format = new MboxFormat();
        var names  = Paths(format, Mail("mailbox.mbox"));

        Assert.That(names, Has.Count.EqualTo(3));
        Assert.That(names[0], Is.EqualTo("0001 - A plain message.eml"));
        Assert.That(Text(format, Mail("mailbox.mbox"), names[2]), Does.Contain("From here on"), "a quoted From line comes back unquoted");
        Assert.That(Rows(format.OpenTables(Mail("mailbox.mbox"))[0]), Has.Count.EqualTo(3));
    }

    [Test]
    public void Messages_are_added_to_and_removed_from_a_mailbox()
    {
        string path = Path.Combine(_temp, "box.mbox");
        File.Copy(Mail("mailbox.mbox"), path);
        var format = new MboxFormat();
        var names  = Paths(format, path);

        format.Update(path, [new ContainerChange.Remove(names[1]), new ContainerChange.AddFile("new.eml", Mail("signed.eml"))]);

        var after = MboxFormat.Messages(path).Select(m => m.Message.Subject).ToList();
        Assert.That(after, Is.EqualTo(new[] { "A plain message", "Re: A plain message", "Signed message" }));
    }

    [Test]
    public void Containers_their_names_do_not_give_away_are_known_by_their_content()
    {
        Assert.That(ContainerFormats.For(Mail("Inbox")), Is.InstanceOf<MboxFormat>());
        Assert.That(ContainerFormats.For(Mail("winmail.dat")), Is.InstanceOf<TnefFormat>());

        string hive = Path.Combine(_temp, "NTUSER.DAT");
        File.Copy(Disk("settings.hiv"), hive);
        Assert.That(ContainerFormats.For(hive), Is.InstanceOf<RegistryHiveFormat>());
    }

    [Test]
    public void A_TNEF_attachment_is_the_message_it_wraps()
    {
        var format = new TnefFormat();

        Assert.That(format.Load(Mail("winmail.dat")).Subject, Is.EqualTo("Meeting notes"));
        Assert.That(Paths(format, Mail("winmail.dat")), Does.Contain("monday.txt"));
        Assert.That(Text(format, Mail("winmail.dat"), "monday.txt"), Does.Contain("Budget"));
    }

    [Test]
    public void Apple_Mail_and_MHTML_files_are_messages_too()
    {
        Assert.That(new EmlxFormat().Load(Mail("simple.emlx")).Subject, Is.EqualTo("A plain message"));
        Assert.That(Paths(new MhtmlFormat(), Mail("page.mhtml")), Is.SupersetOf(new[] { "Message.html", "Inline/site.css", "Inline/logo.png" }));
    }

    [Test]
    public void A_signed_PKCS7_file_holds_its_content_and_certificate_and_its_signature_holds()
    {
        var content = Pkcs7Format.Load(Mail("signed.p7m"));
        var paths   = Paths(new Pkcs7Format(), Mail("signed.p7m"));

        Assert.That(content.Kind, Is.EqualTo("Signed"));
        Assert.That(paths, Is.SupersetOf(new[] { "Content.eml", "Certificates/Silo Sample Signer.cer", Pkcs7Format.Summary }));
        Assert.That(Pkcs7Format.Verify(content).Single(), Does.Contain("the signature is valid"));
        Assert.That(MailConverter.Message(Mail("signed.p7m")).Subject, Is.EqualTo("A plain message"));
    }

    [Test]
    public void A_detached_signature_and_an_encrypted_file_say_what_cannot_be_done()
    {
        Assert.That(Pkcs7Format.Verify(Pkcs7Format.Load(Mail("detached.p7s"))).Single(), Does.Contain("detached"));

        var encrypted = Pkcs7Format.Load(Mail("encrypted.p7m"));
        Assert.That(encrypted.Kind, Is.EqualTo("Encrypted"));
        Assert.That(encrypted.Content is null ? encrypted.DecryptError : "decrypted", Is.Not.Null);
        Assert.That(Rows(new Pkcs7Format().OpenTables(Mail("encrypted.p7m")).Single(t => t.CanonicalName == "Recipients")), Has.Count.EqualTo(1));
    }

    [Test]
    public void An_S_MIME_signed_message_is_checked()
    {
        var lines = MailFileActions.Verify(Mail("signed.eml"));

        Assert.That(lines, Has.Count.EqualTo(1));
        Assert.That(lines[0], Does.Contain("ada@example.com"));
    }

    [Test]
    public void The_mail_converter_makes_eml_html_and_mailboxes()
    {
        var converter = new MailConverter();

        string eml = Path.Combine(_temp, "winmail.eml");
        converter.Convert(Mail("winmail.dat"), Formats.Of<EmlFormat>(), eml);
        Assert.That(MimeMessage.Load(eml).Subject, Is.EqualTo("Meeting notes"));

        string html = Path.Combine(_temp, "rich.html");
        converter.Convert(Mail("rich.eml"), Formats.Of<HtmlFormat>(), html);
        Assert.That(File.ReadAllText(html), Does.Contain("data:image/png;base64,").And.Not.Contain("cid:chart@silo"));

        string mbox = Path.Combine(_temp, "one.mbox");
        converter.Convert(Mail("simple.eml"), Formats.Of<MboxFormat>(), mbox);
        Assert.That(MboxFormat.Messages(mbox), Has.Count.EqualTo(1));
    }

    [Test]
    public void A_message_adapts_to_JSON()
    {
        var json = (JObject)new MimeMessageAdapter().ConvertAsync(MimeMessage.Load(Mail("rich.eml"))).Result!;

        Assert.That((string?)json["subject"], Is.EqualTo("Quarterly report (with attachments)"));
        Assert.That(json["parts"]!.Select(p => (string?)p["name"]), Does.Contain("report.csv"));
    }

    // ---- disks -----------------------------------------------------------------------------------------------

    [TestCase("small.vmdk")]
    [TestCase("floppy.img")]
    [TestCase("files.squashfs")]
    public void A_disk_or_file_system_image_is_a_folder_of_its_files(string file)
    {
        string path   = Disk(file);
        var    format = ContainerFormats.For(path)!;

        Assert.That(Paths(format, path), Is.SupersetOf(new[] { "readme.txt", "docs/people.csv", "docs/chart.png" }));
        Assert.That(Text(format, path, "readme.txt"), Does.Contain("sample disk"));
    }

    [TestCase(typeof(VhdxFormat), "disk.vhdx")]
    [TestCase(typeof(VhdFormat), "disk.vhd")]
    [TestCase(typeof(VdiFormat), "disk.vdi")]
    [TestCase(typeof(VmdkFormat), "disk.vmdk")]
    [TestCase(typeof(RawDiskImageFormat), "disk.img")]
    [TestCase(typeof(SquashFsFormat), "disk.squashfs")]
    public void A_disk_is_made_from_a_folder_and_changed(Type type, string file)
    {
        var    format = (IContainerFormat)Activator.CreateInstance(type)!;
        string folder = Directory.CreateDirectory(Path.Combine(_temp, "content", "sub")).Parent!.FullName;
        File.WriteAllText(Path.Combine(folder, "a.txt"), "alpha");
        File.WriteAllText(Path.Combine(folder, "sub", "b.txt"), "beta");
        string extra = Path.Combine(_temp, "c.txt");
        File.WriteAllText(extra, "gamma");
        string disk = Path.Combine(_temp, file);

        format.CreateFrom(disk, folder);
        format.Update(disk, [new ContainerChange.AddFile("new/c.txt", extra), new ContainerChange.Remove("a.txt")]);

        var paths = Paths(format, disk);
        Assert.That(paths, Does.Contain("sub/b.txt").And.Contain("new/c.txt").And.Not.Contain("a.txt"));
        Assert.That(Text(format, disk, "new/c.txt"), Is.EqualTo("gamma"));
    }

    [Test]
    public void A_disk_is_converted_to_another_kind_with_its_files()
    {
        string output = Path.Combine(_temp, "small.vhdx");
        var    result = new DiskImageConverter().Convert(Disk("small.vmdk"), Formats.Of<VhdxFormat>(), output);

        Assert.That(result.Notes, Is.Not.Empty);
        Assert.That(Text(new VhdxFormat(), output, "docs/people.csv"), Does.Contain("Grace Hopper"));
    }

    [Test]
    public void A_registry_hive_is_a_folder_of_keys_and_values_and_a_table()
    {
        var format = new RegistryHiveFormat();
        var paths  = Paths(format, Disk("settings.hiv"));

        Assert.That(paths, Is.SupersetOf(new[] { "Software/Silo Sample/Version.txt", "Software/Silo Sample/(Default).txt", "Software/Silo Sample/Blob.bin", "Software/Silo Sample/Windows/Left.txt" }));
        Assert.That(Text(format, Disk("settings.hiv"), "Software/Silo Sample/Launches.txt"), Is.EqualTo("42"));
        Assert.That(Rows(format.OpenTables(Disk("settings.hiv"))[0]), Has.Count.EqualTo(8));
    }

    [Test]
    public void A_registry_hive_is_exported_as_a_reg_file()
    {
        string output = Path.Combine(_temp, "settings.reg");
        new RegistryHiveConverter().Convert(Disk("settings.hiv"), Formats.Of<RegFileFormat>(), output);

        string reg = File.ReadAllText(output, Encoding.Unicode);
        Assert.That(reg, Does.StartWith("Windows Registry Editor Version 5.00"));
        Assert.That(reg, Does.Contain(@"[HKEY_LOCAL_MACHINE\settings\Software\Silo Sample]"));
        Assert.That(reg, Does.Contain("\"Version\"=\"1.2.3\"").And.Contain("\"Launches\"=dword:0000002a").And.Contain("\"Blob\"=hex:de,ad,be,ef"));
    }

    [Test]
    public void Disks_hold_a_table_of_their_volumes()
    {
        var volumes = new VmdkFormat().OpenTables(Disk("small.vmdk")).Single();

        Assert.That(Rows(volumes).Single()[1], Does.Contain("NTFS"));
    }
}
