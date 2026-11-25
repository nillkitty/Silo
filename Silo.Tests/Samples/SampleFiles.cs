using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DiscUtils.Registry;
using MimeKit;
using MimeCmsSigner = MimeKit.Cryptography.CmsSigner;
using MultipartSigned = MimeKit.Cryptography.MultipartSigned;
using TemporarySecureMimeContext = MimeKit.Cryptography.TemporarySecureMimeContext;
using MimeKit.Tnef;
using Silo.Providers.Format;
using Silo.Providers.Format.Disks;
using Silo.Providers.Format.Mail;
using Silo.Providers.Format.Tables;
using ContentDisposition = MimeKit.ContentDisposition;

namespace Silo.Tests.Samples;

/// <summary>
///     The sample files under <c>Samples/</c> at the top of the repository, which the format tests read. <see cref="Generate" />
///     makes them again (run it explicitly; the files are committed).
/// </summary>
[TestFixture]
public class SampleFiles
{
    /// <summary>The <c>Samples</c> folder, found by walking up from the test assembly.</summary>
    public static string Root
    {
        get
        {
            // from the test assembly (a normal build), else from this source file (a build to an artifacts folder elsewhere)
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, ThisFile() })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                string candidate = System.IO.Path.Combine(dir.FullName, "Samples");
                if (Directory.Exists(candidate) && File.Exists(System.IO.Path.Combine(candidate, "README.md"))) return candidate;
            }

            throw new DirectoryNotFoundException("The Samples folder (with its README.md) was not found above the test directory.");
        }
    }

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path) ?? path;

    /// <summary>A sample file's full path.</summary>
    public static string Sample(params string[] parts) => System.IO.Path.Combine([Root, .. parts]);

    // ---- generating ------------------------------------------------------------------------------------------

    private const string Password = "silo";

    private static readonly DateTimeOffset When = new(2026, 3, 14, 9, 26, 53, TimeSpan.FromHours(-5));

    [Test]
    [Explicit("Writes the sample files into the repository")]
    public void Generate()
    {
        string root = Root;
        Tables(Directory.CreateDirectory(System.IO.Path.Combine(root, "tables")).FullName);
        Mail(Directory.CreateDirectory(System.IO.Path.Combine(root, "mail")).FullName);
        Disks(Directory.CreateDirectory(System.IO.Path.Combine(root, "disks")).FullName);
    }

    // ---- tables ----------------------------------------------------------------------------------------------

    private const string People = """
                                  id,name,born,city,score
                                  1,Ada Lovelace,1815-12-10,London,98.5
                                  2,Alan Turing,1912-06-23,Wilmslow,97.25
                                  3,Grace Hopper,1906-12-09,New York,99
                                  4,Edsger Dijkstra,1930-05-11,Rotterdam,96
                                  5,"Barbara Liskov, PhD",1939-11-07,"Los Angeles, CA",95.75
                                  """;

    private static void Tables(string dir)
    {
        string csv = System.IO.Path.Combine(dir, "people.csv");
        File.WriteAllText(csv, People.ReplaceLineEndings("\n") + "\n");
        var people = TextTableFormat.Csv.OpenTables(csv);
        TextTableFormat.Tsv.WriteTables(System.IO.Path.Combine(dir, "people.tsv"), people);
        new OpenDocumentSpreadsheetFormat().WriteTables(System.IO.Path.Combine(dir, "people.ods"), people);
        new ParquetFormat().WriteTables(System.IO.Path.Combine(dir, "people.parquet"), people);
        new JsonLinesFormat().WriteTables(System.IO.Path.Combine(dir, "people.jsonl"), people);
        TextTableFormat.Json.WriteTables(System.IO.Path.Combine(dir, "people.json"), people);
        Try(() => new ExcelWorkbookFormat().WriteTables(System.IO.Path.Combine(dir, "people.xlsx"), people));

        // a DuckDB database: two tables, a view and an enum type
        string duck = System.IO.Path.Combine(dir, "orders.duckdb");
        if (File.Exists(duck)) File.Delete(duck);
        using (var conn = DuckDb.Open(duck))
        {
            DuckDb.Execute(conn, """
                                 CREATE TYPE status AS ENUM ('open', 'shipped', 'returned');
                                 CREATE TABLE customers (id INTEGER PRIMARY KEY, name VARCHAR, country VARCHAR);
                                 INSERT INTO customers VALUES (1, 'Acme Corp', 'US'), (2, 'Globex', 'DE'), (3, 'Initech', 'US');
                                 CREATE TABLE orders (id INTEGER, customer INTEGER, placed DATE, total DECIMAL(10,2), state status);
                                 INSERT INTO orders VALUES (100, 1, '2026-01-05', 1250.00, 'shipped'), (101, 2, '2026-01-09', 89.90, 'open'),
                                                           (102, 1, '2026-02-01', 15.00, 'returned'), (103, 3, '2026-02-14', 420.42, 'shipped');
                                 CREATE VIEW revenue AS SELECT c.name, sum(o.total) AS total FROM orders o JOIN customers c ON c.id = o.customer
                                                        WHERE o.state <> 'returned' GROUP BY c.name ORDER BY total DESC;
                                 CHECKPOINT;
                                 """);
        }

        // the same database as SQLite, and again named .db (which only its first bytes tell apart)
        var orders = new DuckDbDatabaseFormat().OpenTables(duck);
        new SqliteDatabaseFormat().WriteTables(System.IO.Path.Combine(dir, "orders.sqlite"), orders);
        File.Copy(System.IO.Path.Combine(dir, "orders.sqlite"), System.IO.Path.Combine(dir, "orders.db"), true);

        // GIS: hand-written KML, GPX and GeoJSON, a GeoPackage and FlatGeobuf made from the GeoJSON (needs the spatial extension)
        File.WriteAllText(System.IO.Path.Combine(dir, "places.kml"), Kml);
        File.WriteAllText(System.IO.Path.Combine(dir, "track.gpx"), Gpx);
        string geojson = System.IO.Path.Combine(dir, "places.geojson");
        File.WriteAllText(geojson, GeoJson);
        Try(() => Copy(geojson, System.IO.Path.Combine(dir, "places.gpkg"), "FORMAT gdal, DRIVER 'GPKG'"));
        Try(() => Copy(geojson, System.IO.Path.Combine(dir, "places.fgb"), "FORMAT gdal, DRIVER 'FlatGeobuf'"));

        // a flat OpenDocument spreadsheet with two sheets
        File.WriteAllText(System.IO.Path.Combine(dir, "budget.fods"), Fods);

        // Avro and Arrow, when DuckDB's extensions can write them
        Try(() => DuckDbWriter.Copy(System.IO.Path.Combine(dir, "people.avro"), people, "FORMAT avro", c => DuckDb.Load(c, "avro")));
        Try(() => DuckDbWriter.Copy(System.IO.Path.Combine(dir, "people.arrow"), people, "FORMAT arrows", c => DuckDb.Load(c, "nanoarrow", true)));
    }

    private static void Copy(string source, string target, string options)
    {
        if (File.Exists(target)) File.Delete(target);
        using var conn = DuckDb.Open();
        SpatialTables.Prepare(conn);
        DuckDb.Execute(conn, $"COPY (SELECT name, height, geom FROM ST_Read({DuckDb.Literal(source)})) TO {DuckDb.Literal(target)} ({options})");
    }

    private static void Try(Action make)
    {
        try
        {
            make();
        }
        catch (Exception ex)
        {
            TestContext.Out.WriteLine("Skipped a sample: " + ex.Message);
        }
    }

    private const string GeoJson = """
                                   {
                                     "type": "FeatureCollection",
                                     "features": [
                                       { "type": "Feature", "properties": { "name": "Space Needle", "height": 184 }, "geometry": { "type": "Point", "coordinates": [-122.3493, 47.6205] } },
                                       { "type": "Feature", "properties": { "name": "Eiffel Tower", "height": 330 }, "geometry": { "type": "Point", "coordinates": [2.2945, 48.8584] } },
                                       { "type": "Feature", "properties": { "name": "Central Park", "height": 0 },
                                         "geometry": { "type": "Polygon", "coordinates": [[[-73.9819, 40.7681], [-73.9580, 40.8006], [-73.9493, 40.7968], [-73.9731, 40.7644], [-73.9819, 40.7681]]] } }
                                     ]
                                   }
                                   """;

    private const string Kml = """
                               <?xml version="1.0" encoding="UTF-8"?>
                               <kml xmlns="http://www.opengis.net/kml/2.2">
                                 <Document>
                                   <name>Places</name>
                                   <Folder>
                                     <name>Landmarks</name>
                                     <Placemark><name>Space Needle</name><description>Seattle</description><Point><coordinates>-122.3493,47.6205,0</coordinates></Point></Placemark>
                                     <Placemark><name>Eiffel Tower</name><description>Paris</description><Point><coordinates>2.2945,48.8584,0</coordinates></Point></Placemark>
                                   </Folder>
                                   <Folder>
                                     <name>Routes</name>
                                     <Placemark><name>Ferry</name><LineString><coordinates>-122.3405,47.6026,0 -122.5107,47.6233,0</coordinates></LineString></Placemark>
                                   </Folder>
                                 </Document>
                               </kml>
                               """;

    private const string Gpx = """
                               <?xml version="1.0" encoding="UTF-8"?>
                               <gpx version="1.1" creator="Silo" xmlns="http://www.topografix.com/GPX/1/1">
                                 <wpt lat="47.6205" lon="-122.3493"><name>Start</name></wpt>
                                 <wpt lat="47.6097" lon="-122.3422"><name>Market</name></wpt>
                                 <trk><name>Morning walk</name><trkseg>
                                   <trkpt lat="47.6205" lon="-122.3493"><ele>40</ele><time>2026-03-14T14:00:00Z</time></trkpt>
                                   <trkpt lat="47.6150" lon="-122.3450"><ele>35</ele><time>2026-03-14T14:10:00Z</time></trkpt>
                                   <trkpt lat="47.6097" lon="-122.3422"><ele>20</ele><time>2026-03-14T14:20:00Z</time></trkpt>
                                 </trkseg></trk>
                               </gpx>
                               """;

    private const string Fods = """
                                <?xml version="1.0" encoding="UTF-8"?>
                                <office:document xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
                                                 xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" office:version="1.2" office:mimetype="application/vnd.oasis.opendocument.spreadsheet">
                                  <office:body>
                                    <office:spreadsheet>
                                      <table:table table:name="Income">
                                        <table:table-row><table:table-cell office:value-type="string"><text:p>Month</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>Amount</text:p></table:table-cell></table:table-row>
                                        <table:table-row><table:table-cell office:value-type="string"><text:p>January</text:p></table:table-cell><table:table-cell office:value-type="float" office:value="5200"><text:p>5200</text:p></table:table-cell></table:table-row>
                                        <table:table-row><table:table-cell office:value-type="string"><text:p>February</text:p></table:table-cell><table:table-cell office:value-type="float" office:value="4800"><text:p>4800</text:p></table:table-cell></table:table-row>
                                      </table:table>
                                      <table:table table:name="Expenses">
                                        <table:table-row><table:table-cell office:value-type="string"><text:p>Item</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>Amount</text:p></table:table-cell></table:table-row>
                                        <table:table-row><table:table-cell office:value-type="string"><text:p>Rent</text:p></table:table-cell><table:table-cell office:value-type="float" office:value="1900"><text:p>1900</text:p></table:table-cell></table:table-row>
                                        <table:table-row><table:table-cell office:value-type="string"><text:p>Power</text:p></table:table-cell><table:table-cell office:value-type="float" office:value="140.5"><text:p>140.5</text:p></table:table-cell></table:table-row>
                                      </table:table>
                                    </office:spreadsheet>
                                  </office:body>
                                </office:document>
                                """;

    // ---- mail ------------------------------------------------------------------------------------------------

    private static void Mail(string dir)
    {
        // simple: one plain-text message
        var simple = Message("A plain message", "ada@example.com", "alan@example.com");
        simple.Body = new TextPart("plain") { Text = "Hello Alan,\n\nThe engine is ready for a test run on Thursday.\n\nAda\n" };
        simple.WriteTo(System.IO.Path.Combine(dir, "simple.eml"));

        // rich: text and HTML, an inline picture, two attachments and a forwarded message
        var rich    = Message("Quarterly report (with attachments)", "grace@example.com", "team@example.com");
        rich.Cc.Add(new MailboxAddress("Edsger", "edsger@example.com"));
        var builder = new BodyBuilder { TextBody = "Hi team,\n\nThe report is attached. The chart is in the HTML version.\n\nGrace\n" };
        var chart   = builder.LinkedResources.Add("chart.png", Png());
        chart.ContentId = "chart@silo";
        builder.HtmlBody = "<html><body><p>Hi team,</p><p>The report is attached.</p><img src=\"cid:chart@silo\" alt=\"chart\"/><p>Grace</p></body></html>";
        builder.Attachments.Add("report.csv", Encoding.UTF8.GetBytes(People.ReplaceLineEndings("\n")), new ContentType("text", "csv"));
        builder.Attachments.Add("notes.txt", Encoding.UTF8.GetBytes("Remember the budget review.\n"), new ContentType("text", "plain"));
        builder.Attachments.Add(new MessagePart { Message = simple, ContentDisposition = new ContentDisposition(ContentDisposition.Attachment) });
        rich.Body = builder.ToMessageBody();
        rich.WriteTo(System.IO.Path.Combine(dir, "rich.eml"));

        // a mailbox of three, one with a "From " line in its body (which mbox quotes)
        var third = Message("Re: A plain message", "alan@example.com", "ada@example.com", When.AddDays(1));
        third.Body = new TextPart("plain") { Text = "Thursday works.\nFrom here on, I will bring the cards.\n" };
        using (var mbox = File.Create(System.IO.Path.Combine(dir, "mailbox.mbox"))) MboxFormat.WriteMbox(mbox, [simple, rich, third]);
        File.Copy(System.IO.Path.Combine(dir, "mailbox.mbox"), System.IO.Path.Combine(dir, "Inbox"), true);

        // Apple Mail .emlx: the length, the message, a property list
        using (var raw = new MemoryStream())
        {
            simple.WriteTo(raw);
            var bytes = raw.ToArray();
            using var emlx = File.Create(System.IO.Path.Combine(dir, "simple.emlx"));
            emlx.Write(Encoding.ASCII.GetBytes(bytes.Length + "\n"));
            emlx.Write(bytes);
            emlx.Write(Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>flags</key><integer>8590195713</integer></dict></plist>\n"));
        }

        // MHTML: a page with its stylesheet and picture
        var page    = new MimeMessage { Subject = "Saved page", Date = When };
        var related = new MultipartRelated { Root = new TextPart("html") { Text = "<html><head><link rel=\"stylesheet\" href=\"https://example.com/site.css\"/></head><body><h1>Saved page</h1><img src=\"https://example.com/logo.png\"/></body></html>", ContentLocation = new Uri("https://example.com/index.html") } };
        related.Add(new TextPart("css") { Text = "h1 { color: teal; }", ContentLocation = new Uri("https://example.com/site.css") });
        related.Add(new MimePart("image", "png") { Content = new MimeContent(new MemoryStream(Png())), ContentLocation = new Uri("https://example.com/logo.png"), ContentTransferEncoding = ContentEncoding.Base64 });
        page.Body = related;
        page.WriteTo(System.IO.Path.Combine(dir, "page.mhtml"));

        // S/MIME and CMS: a self-signed certificate signs a message, a detached and an attached signature, and is encrypted to
        using var cert = Certificate();
        File.WriteAllBytes(System.IO.Path.Combine(dir, "signer.pfx"), cert.Export(X509ContentType.Pfx, Password));
        File.WriteAllBytes(System.IO.Path.Combine(dir, "signer.cer"), cert.Export(X509ContentType.Cert));

        using (var ctx = new TemporarySecureMimeContext())
        {
            var signedMessage = Message("Signed message", "ada@example.com", "alan@example.com");
            signedMessage.Body = MultipartSigned.Create(ctx, new MimeCmsSigner(cert), new TextPart("plain") { Text = "This message is signed.\n" });
            signedMessage.WriteTo(System.IO.Path.Combine(dir, "signed.eml"));
        }

        byte[] content = Encoding.UTF8.GetBytes(simple.ToString());
        File.WriteAllBytes(System.IO.Path.Combine(dir, "detached.p7s"), Sign(content, cert, true));
        File.WriteAllBytes(System.IO.Path.Combine(dir, "signed.p7m"), Sign(content, cert, false));

        var enveloped = new EnvelopedCms(new ContentInfo(content));
        enveloped.Encrypt(new CmsRecipient(cert));
        File.WriteAllBytes(System.IO.Path.Combine(dir, "encrypted.p7m"), enveloped.Encode());

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        // TNEF (winmail.dat): a subject, a body and one attachment
        using (var file = File.Create(System.IO.Path.Combine(dir, "winmail.dat")))
        using (var writer = new TnefWriter(file, 1252, 0x1234, false))
        {
            writer.WriteAttribute(TnefAttributeTag.MessageClass, "IPM.Microsoft Mail.Note");
            writer.WriteAttribute(TnefAttributeTag.Subject, "Meeting notes");
            writer.WriteAttribute(TnefAttributeTag.Body, "The notes from Monday are attached.");
            writer.WriteAttribute(TnefAttributeTag.AttachRenderData, new byte[14]);
            writer.WriteAttribute(TnefAttributeTag.AttachTitle, "monday.txt");
            writer.WriteAttribute(TnefAttributeTag.AttachData, Encoding.ASCII.GetBytes("1. Budget\n2. Hiring\n"));
            writer.Flush();
        }
    }

    private static MimeMessage Message(string subject, string from, string to, DateTimeOffset? date = null)
    {
        var m = new MimeMessage { Subject = subject, Date = date ?? When, MessageId = $"{subject.GetHashCode():x8}@silo.example" };
        m.From.Add(MailboxAddress.Parse(from));
        m.To.Add(MailboxAddress.Parse(to));
        return m;
    }

    private static X509Certificate2 Certificate()
    {
        using var rsa     = RSA.Create(2048);
        var       request = new CertificateRequest("CN=Silo Sample Signer, E=ada@example.com", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        var sans = new SubjectAlternativeNameBuilder();
        sans.AddEmailAddress("ada@example.com");
        request.CertificateExtensions.Add(sans.Build());
        using var made = request.CreateSelfSigned(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2036, 1, 1, 0, 0, 0, TimeSpan.Zero));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx, Password), Password, X509KeyStorageFlags.Exportable);
    }

    private static byte[] Sign(byte[] content, X509Certificate2 cert, bool detached)
    {
        var cms = new SignedCms(new ContentInfo(content), detached);
        cms.ComputeSignature(new System.Security.Cryptography.Pkcs.CmsSigner(cert) { IncludeOption = X509IncludeOption.EndCertOnly });
        return cms.Encode();
    }

    /// <summary>A 2×2 PNG.</summary>
    private static byte[] Png() => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAFklEQVR4nGP8z8Dwn4GBgYmBgYEBABcOAgOpq0cxAAAAAElFTkSuQmCC");

    // ---- disks -----------------------------------------------------------------------------------------------

    private static void Disks(string dir)
    {
        // VHD, VHDX and VDI disks with NTFS on them take 7 to 15 MB each, so the tests make those in a temporary folder instead
        string content = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "silo-sample-disk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(System.IO.Path.Combine(content, "docs"));
        File.WriteAllText(System.IO.Path.Combine(content, "readme.txt"), "A sample disk made by Silo.\n");
        File.WriteAllText(System.IO.Path.Combine(content, "docs", "people.csv"), People.ReplaceLineEndings("\n"));
        File.WriteAllBytes(System.IO.Path.Combine(content, "docs", "chart.png"), Png());
        try
        {
            new VmdkFormat().CreateFrom(System.IO.Path.Combine(dir, "small.vmdk"), content);
            new RawDiskImageFormat().CreateFrom(System.IO.Path.Combine(dir, "floppy.img"), content);
            new SquashFsFormat().CreateFrom(System.IO.Path.Combine(dir, "files.squashfs"), content);
        }
        finally
        {
            Directory.Delete(content, true);
        }

        // a registry hive, as reg save would write one
        string hivePath = System.IO.Path.Combine(dir, "settings.hiv");
        if (File.Exists(hivePath)) File.Delete(hivePath);
        using (var hive = RegistryHive.Create(hivePath))
        {
            var app = hive.Root.CreateSubKey(@"Software\Silo Sample");
            app.SetValue("", "Default value");
            app.SetValue("Version", "1.2.3");
            app.SetValue("Launches", 42);
            app.SetValue("Paths", new[] { @"C:\Data", @"D:\Backups" });
            app.SetValue("Path", @"%USERPROFILE%\Silo", RegistryValueType.ExpandString);
            app.SetValue("Blob", new byte[] { 0xde, 0xad, 0xbe, 0xef });
            app.SetValue("Big", 1L << 40, RegistryValueType.Qword);
            hive.Root.CreateSubKey(@"Software\Silo Sample\Windows").SetValue("Left", 100);
        }
    }
}
