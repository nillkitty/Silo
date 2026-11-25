using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using Silo.DbModel.Sqlite;

namespace Silo.Platform;

/// <summary>A kind of file a program on this machine is registered to open: one line of <see cref="SystemFileTypes" />.</summary>
/// <param name="Extension">The extension, without its dot, in lower case (<c>docx</c>).</param>
/// <param name="MimeType">The <c>Content Type</c> registered for the extension; null when there is none.</param>
/// <param name="DisplayName">What the kind of file is called: "&lt;AppName&gt; document".</param>
/// <param name="ActionName">The verb Windows runs when the file is opened (<c>open</c>, <c>edit</c>, <c>play</c>); null when it names none.</param>
/// <param name="ShellCommand">The command line of that verb, with <c>%1</c> for the file; null for a packaged app, which has none.</param>
/// <param name="TargetExe">The full path of the program; null for a packaged app.</param>
/// <param name="AppName">What the program is called (its friendly name, else its file description).</param>
public sealed record SystemFileType(
    string  Extension,
    string? MimeType,
    string  DisplayName,
    string? ActionName,
    string? ShellCommand,
    string? TargetExe,
    string  AppName);

/// <summary>
///     The kinds of file the programs on this machine are registered to open (the person's own choices included), read
///     from the registry and kept in <see cref="CacheFile" /> so they are known at once on the next start.
/// </summary>
/// <remarks>
///     <para>
///         The first ask reads the cache and starts one scan of the registry in the background; when the scan finds
///         something different, <see cref="Changed" /> is raised and the cache is written again. Nothing here fails: a
///         cache that cannot be read or written, or a registry that cannot be scanned, leaves the list as it was.
///     </para>
///     <para>
///         The cache is a SQLite file of its own under the local application data folder rather than a table of a Silo:
///         it describes the machine, not a Silo, and is wanted before any Silo is open. It has one table,
///         <c>SystemFileType</c>, keyed by extension and indexed by MIME type, program path and program name.
///     </para>
/// </remarks>
public static class SystemFileTypes
{
    private static readonly object Gate = new();

    private static Snapshot? _snapshot;
    private static Task?     _scan;

    /// <summary>The SQLite file the list is kept in between runs.</summary>
    public static string CacheFile { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Silo", "file-types.db");

    /// <summary>Every kind of file a program is registered for, by extension.</summary>
    public static IReadOnlyList<SystemFileType> All => Current.Items;

    /// <summary>Raised (on a background thread) when a scan of the registry changed the list.</summary>
    public static event EventHandler? Changed;

    /// <summary>The kind of file registered for <paramref name="extension" /> (with or without its dot); null when none is.</summary>
    public static SystemFileType? ByExtension(string? extension)
    {
        string ext = Normalize(extension);
        return ext.Length > 0 && Current.ByExtension.TryGetValue(ext, out var type) ? type : null;
    }

    /// <summary>The kinds of file registered with the MIME type <paramref name="mimeType" />.</summary>
    public static IEnumerable<SystemFileType> ByMimeType(string? mimeType)
    {
        return string.IsNullOrWhiteSpace(mimeType) ? [] : Current.ByMimeType[mimeType.Trim()];
    }

    /// <summary>
    ///     The kinds of file a program opens: <paramref name="target" /> is its full path, its file name
    ///     (<c>notepad.exe</c>) or its name (<c>Notepad</c>).
    /// </summary>
    public static IEnumerable<SystemFileType> ByTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return [];

        string t    = target.Trim();
        var    snap = Current;
        return snap.ByTargetExe[t].Concat(snap.ByTargetFile[t]).Concat(snap.ByAppName[t]).Distinct();
    }

    /// <summary>Scans the registry again now (whether or not a scan already ran) and returns when the list is up to date.</summary>
    public static Task RefreshAsync()
    {
        _ = Current;
        lock (Gate)
        {
            return _scan = Task.Run(ScanAndPublish);
        }
    }

    private static Snapshot Current
    {
        get
        {
            lock (Gate)
            {
                if (_snapshot is not null) return _snapshot;

                _snapshot =   new Snapshot(ReadCache());
                _scan     ??= Task.Run(ScanAndPublish);
                return _snapshot;
            }
        }
    }

    private static string Normalize(string? extension)
    {
        return (extension ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
    }

    private static void ScanAndPublish()
    {
        List<SystemFileType> found;
        try
        {
            found = Scan();
        }
        catch (Exception)
        {
            return; // the registry could not be read: what the cache said stands
        }

        bool changed;
        lock (Gate)
        {
            changed = _snapshot is null || !_snapshot.Items.SequenceEqual(found);
            if (changed) _snapshot = new Snapshot(found);
        }

        if (!changed) return;

        WriteCache(found);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    // ---- the registry ------------------------------------------------------------------------------------------

    private static List<SystemFileType> Scan()
    {
        if (!OperatingSystem.IsWindows()) return [];

        var found = new List<SystemFileType>();
        foreach (string name in Registry.ClassesRoot.GetSubKeyNames())
        {
            if (name.Length < 2 || name[0] != '.') continue;

            try
            {
                if (Describe(name) is { } type) found.Add(type);
            }
            catch (Exception)
            {
                // a key that cannot be read is a kind of file that is not listed
            }
        }

        return found.OrderBy(t => t.Extension, StringComparer.Ordinal).ToList();
    }

    /// <summary>What is registered for <paramref name="dotted" /> (<c>.docx</c>); null when no program opens it.</summary>
    private static SystemFileType? Describe(string dotted)
    {
        string? exe     = FileAssociations.DefaultAppPath(dotted);
        string? appName = FileAssociations.DefaultAppName(dotted);
        if (string.IsNullOrWhiteSpace(appName)) appName = exe is null ? null : FileAssociations.ProgramName(exe);

        // a file that runs itself (.com, .scr: "%1" %*) is opened by no program
        if (string.IsNullOrWhiteSpace(appName) || appName.Contains('%') || exe?.Contains('%') == true) return null;

        string? verb = DefaultVerb(dotted);
        return new SystemFileType(Normalize(dotted),
                                  ContentType(dotted),
                                  $"{appName} document",
                                  verb,
                                  FileAssociations.Command(dotted, verb),
                                  exe,
                                  appName);
    }

    private static string? ContentType(string dotted)
    {
        using var key = Registry.ClassesRoot.OpenSubKey(dotted);
        return key?.GetValue("Content Type") is string { Length: > 0 } type ? type.Trim() : null;
    }

    /// <summary>
    ///     The verb opening a file runs: the default of the <c>shell</c> key of the type the extension is (the person's
    ///     choice first), else <c>open</c> when there is one, else the first verb; null when the type has none.
    /// </summary>
    private static string? DefaultVerb(string dotted)
    {
        string? progId = UserChoice(dotted);
        if (progId is null)
        {
            using var ext = Registry.ClassesRoot.OpenSubKey(dotted);
            progId = ext?.GetValue(null) as string;
        }

        if (string.IsNullOrWhiteSpace(progId)) return null;

        using var shell = Registry.ClassesRoot.OpenSubKey(progId + @"\shell");
        if (shell is null) return null;

        string[] verbs = shell.GetSubKeyNames();
        if (shell.GetValue(null) is string { Length: > 0 } named)
        {
            // the default may name several verbs, in order: the first that exists is the one that runs
            foreach (string v in named.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (verbs.Contains(v, StringComparer.OrdinalIgnoreCase))
                    return v;
        }

        return verbs.FirstOrDefault(v => v.Equals("open", StringComparison.OrdinalIgnoreCase)) ?? verbs.FirstOrDefault();
    }

    private static string? UserChoice(string dotted)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{dotted}\UserChoice");
        return key?.GetValue("ProgId") as string is { Length: > 0 } id ? id : null;
    }

    // ---- the cache ---------------------------------------------------------------------------------------------

    private const string Schema = """
                                  CREATE TABLE IF NOT EXISTS SystemFileType (
                                      Extension    TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                                      MimeType     TEXT COLLATE NOCASE,
                                      DisplayName  TEXT NOT NULL,
                                      ActionName   TEXT,
                                      ShellCommand TEXT,
                                      TargetExe    TEXT COLLATE NOCASE,
                                      AppName      TEXT NOT NULL COLLATE NOCASE,
                                      Scanned      TEXT NOT NULL);
                                  CREATE INDEX IF NOT EXISTS IX_SystemFileType_MimeType  ON SystemFileType (MimeType);
                                  CREATE INDEX IF NOT EXISTS IX_SystemFileType_TargetExe ON SystemFileType (TargetExe);
                                  CREATE INDEX IF NOT EXISTS IX_SystemFileType_AppName   ON SystemFileType (AppName);
                                  """;

    private static List<SystemFileType> ReadCache()
    {
        var list = new List<SystemFileType>();
        if (!File.Exists(CacheFile)) return list;

        try
        {
            using var conn = SqliteConnectionFactory.OpenStandalone(CacheFile);
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = "SELECT Extension, MimeType, DisplayName, ActionName, ShellCommand, TargetExe, AppName FROM SystemFileType ORDER BY Extension;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new SystemFileType(r.GetString(0),
                                            r.IsDBNull(1) ? null : r.GetString(1),
                                            r.GetString(2),
                                            r.IsDBNull(3) ? null : r.GetString(3),
                                            r.IsDBNull(4) ? null : r.GetString(4),
                                            r.IsDBNull(5) ? null : r.GetString(5),
                                            r.GetString(6)));
        }
        catch (SqliteException)
        {
            list.Clear(); // an old or broken cache: the scan writes a new one
        }

        return list;
    }

    private static void WriteCache(IReadOnlyList<SystemFileType> types)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
            using var conn = SqliteConnectionFactory.OpenStandalone(CacheFile);
            using var tx   = conn.BeginTransaction();

            using (var create = conn.CreateCommand())
            {
                create.CommandText = Schema + "DELETE FROM SystemFileType;";
                create.ExecuteNonQuery();
            }

            using var insert = conn.CreateCommand();
            insert.CommandText = "INSERT INTO SystemFileType (Extension, MimeType, DisplayName, ActionName, ShellCommand, TargetExe, AppName, Scanned) " +
                                 "VALUES ($ext, $mime, $name, $action, $command, $exe, $app, $scanned);";
            var ext     = insert.Parameters.Add("$ext",     SqliteType.Text);
            var mime    = insert.Parameters.Add("$mime",    SqliteType.Text);
            var name    = insert.Parameters.Add("$name",    SqliteType.Text);
            var action  = insert.Parameters.Add("$action",  SqliteType.Text);
            var command = insert.Parameters.Add("$command", SqliteType.Text);
            var exe     = insert.Parameters.Add("$exe",     SqliteType.Text);
            var app     = insert.Parameters.Add("$app",     SqliteType.Text);
            insert.Parameters.AddWithValue("$scanned", DateTime.UtcNow.ToString("O"));

            foreach (var t in types)
            {
                ext.Value     = t.Extension;
                mime.Value    = (object?)t.MimeType     ?? DBNull.Value;
                name.Value    = t.DisplayName;
                action.Value  = (object?)t.ActionName   ?? DBNull.Value;
                command.Value = (object?)t.ShellCommand ?? DBNull.Value;
                exe.Value     = (object?)t.TargetExe    ?? DBNull.Value;
                app.Value     = t.AppName;
                insert.ExecuteNonQuery();
            }

            tx.Commit();
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            // another instance has it open, or the folder cannot be written: the list in memory is still right
        }
    }

    /// <summary>One reading of the list, with its lookups.</summary>
    private sealed class Snapshot
    {
        public Snapshot(IReadOnlyList<SystemFileType> items)
        {
            Items        = items;
            ByExtension  = items.GroupBy(t => t.Extension, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            ByMimeType   = items.Where(t => t.MimeType is not null).ToLookup(t => t.MimeType!, StringComparer.OrdinalIgnoreCase);
            ByTargetExe  = items.Where(t => t.TargetExe is not null).ToLookup(t => t.TargetExe!, StringComparer.OrdinalIgnoreCase);
            ByTargetFile = items.Where(t => t.TargetExe is not null).ToLookup(t => Path.GetFileName(t.TargetExe!), StringComparer.OrdinalIgnoreCase);
            ByAppName    = items.ToLookup(t => t.AppName, StringComparer.OrdinalIgnoreCase);
        }

        public IReadOnlyList<SystemFileType>                     Items        { get; }
        public IReadOnlyDictionary<string, SystemFileType>       ByExtension  { get; }
        public ILookup<string, SystemFileType>                   ByMimeType   { get; }
        public ILookup<string, SystemFileType>                   ByTargetExe  { get; }
        public ILookup<string, SystemFileType>                   ByTargetFile { get; }
        public ILookup<string, SystemFileType>                   ByAppName    { get; }
    }
}
