# Samples

Small files in the formats Silo reads, for trying formats out and for the format tests
(`Silo.Tests/Providers/FormatPackageTests.cs`). They are made by `Silo.Tests/Samples/SampleFiles.cs`: run its
`Generate` test explicitly to make them again.

| Folder | Files | What they show |
|---|---|---|
| `tables/` | `people.csv`, `.tsv`, `.json`, `.jsonl`, `.parquet`, `.xlsx`, `.ods`, `.avro`, `.arrow` | One small table (quoted commas included) in each table format |
| | `orders.duckdb`, `orders.sqlite`, `orders.db` | Two tables, a view and an enum type; the same as SQLite, and as SQLite named `.db` |
| | `places.geojson`, `places.kml`, `track.gpx`, `places.gpkg`, `places.fgb` | Points, a line and a polygon; KML folders and GPX waypoints/tracks (layers) |
| | `budget.fods` | A flat OpenDocument spreadsheet with two sheets |
| `mail/` | `simple.eml`, `rich.eml`, `simple.emlx` | A plain message; text + HTML with an inline picture, attachments and a forwarded message; Apple Mail's form |
| | `mailbox.mbox`, `Inbox` | Three messages (one with a `From ` line to be quoted); the same mailbox with no extension, as Thunderbird keeps them |
| | `page.mhtml` | A saved web page with its stylesheet and picture |
| | `signed.eml`, `signed.p7m`, `detached.p7s`, `encrypted.p7m`, `signer.cer`, `signer.pfx` | S/MIME and CMS signatures and encryption by a self-signed certificate (the PFX password is `silo`) |
| | `winmail.dat` | An Outlook TNEF attachment with one file in it |
| `disks/` | `small.vmdk` | Three files in two folders on an NTFS volume (the tests make the same disk as VHD, VHDX and VDI, which are bigger) |
| | `floppy.img` | The files on a 1.44 MB FAT floppy |
| | `files.squashfs` | The files in a SquashFS image |
| | `settings.hiv` | A registry hive with string, number, multi-string, expandable, binary and QWORD values |

`Silx/` is hand-written, not generated:

| Folder | Files | What they show |
|---|---|---|
| `Silx/orb-catcher/` | `index.html` | A small 2D canvas game to publish as a Silx experience (Silo > Publish to Silx..., Show: Fullscreen, Content folder: this folder); uses `window.silx` |

Some table samples need a DuckDB extension to make (Excel, Avro, Arrow, spatial); a sample that could not be made is
left out, and its test is skipped.
