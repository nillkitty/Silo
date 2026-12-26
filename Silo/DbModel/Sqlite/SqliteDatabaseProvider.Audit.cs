using System.Globalization;
using Microsoft.Data.Sqlite;
using Silo.Providers.Data;

namespace Silo.DbModel.Sqlite;

/// <summary>The audit log (<see cref="IAuditStore" />) of the SQLite provider: the <c>Audit</c> and <c>SaveLog</c> tables.</summary>
/// <remarks>Appending does not raise <c>Changed</c>: writing the log does not make the Silo "modified".</remarks>
public sealed partial class SqliteDatabaseProvider : IAuditStore
{
    public IReadOnlyList<AuditRecord> GetAuditLog(int limit = 5000)
    {
        _gate.Wait();
        try
        {
            var result = new List<AuditRecord>();
            Healing(() =>
                    {
                        result.Clear();
                        ReadEvents(result, limit);
                        ReadSaves(result, limit);
                    });
            return result.OrderByDescending(r => r.TimeUtc).Take(limit).ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void AppendAudit(string message)
    {
        _gate.Wait();
        try
        {
            Healing(() =>
                    {
                        string    now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                        using var cmd = _conn.CreateCommand();
                        cmd.CommandText = $"INSERT INTO {T("main", "Audit")} ([Message], [TimeUtc], [Created], [Modified], [UserId]) VALUES (@m, @now, @now, @now, @uid)";
                        cmd.Parameters.AddWithValue("@m",   message);
                        cmd.Parameters.AddWithValue("@now", now);
                        cmd.Parameters.AddWithValue("@uid", CurrentUserId() is { } id ? id : DBNull.Value);
                        cmd.ExecuteNonQuery();
                    });
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ReadEvents(List<AuditRecord> into, int limit)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = $"SELECT a.[TimeUtc], a.[Message], u.[Name], u.[Domain] FROM {T("main", "Audit")} a " +
                          $"LEFT JOIN {T("main", "User")} u ON u.[Id] = a.[UserId] ORDER BY a.[TimeUtc] DESC LIMIT @limit";
        cmd.Parameters.AddWithValue("@limit", limit);

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string user = Text(r, 2);
            if (Text(r, 3) is { Length: > 0 } domain && !user.Contains('\\')) user = domain + "\\" + user;
            into.Add(new AuditRecord(AuditRecordKind.Event, Time(r, 0), user, Text(r, 1)));
        }
    }

    private void ReadSaves(List<AuditRecord> into, int limit)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = $"SELECT [SavedUtc], [Sequence], [Format], [User], [Machine], [Source], [Note], [PreviousHash] FROM {T("main", "SaveLog")} " +
                          "ORDER BY [SavedUtc] DESC LIMIT @limit";
        cmd.Parameters.AddWithValue("@limit", limit);

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string note    = Text(r, 6);
            string message = $"Saved (#{Text(r, 1)}, {Text(r, 2)})" + (note.Length > 0 ? ": " + note : string.Empty);
            var    detail  = new List<string>();
            if (Text(r, 5) is { Length: > 0 } source) detail.Add("To " + source);
            if (Text(r, 7) is { Length: > 0 } prev) detail.Add("Previous SHA-256 " + prev);
            into.Add(new AuditRecord(AuditRecordKind.Save, Time(r, 0), Text(r, 3), message, Text(r, 4), detail.Count > 0 ? string.Join("; ", detail) : null));
        }
    }

    private static string Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? string.Empty : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? string.Empty;

    private static DateTime Time(SqliteDataReader r, int i)
    {
        if (r.IsDBNull(i)) return DateTime.MinValue;

        return DateTime.TryParse(Text(r, i), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                   ? t
                   : DateTime.MinValue;
    }
}
