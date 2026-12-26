namespace Silo.Providers.Data;

/// <summary>The kind of an <see cref="AuditRecord" />.</summary>
public enum AuditRecordKind
{
    /// <summary>A row of the Silo's <c>Audit</c> table: something done to the Silo.</summary>
    Event,

    /// <summary>A row of the Silo's <c>SaveLog</c> table: one save of the file.</summary>
    Save
}

/// <summary>One line of a Silo's audit log.</summary>
/// <param name="Kind">Where the line comes from.</param>
/// <param name="TimeUtc">When it happened.</param>
/// <param name="User">Who did it (empty when the Silo does not know).</param>
/// <param name="Message">What happened.</param>
/// <param name="Machine">Where from, when known (saves record it).</param>
/// <param name="Detail">More about it: a save's format, sequence and source, say. Null when there is nothing more.</param>
public sealed record AuditRecord(AuditRecordKind Kind, DateTime TimeUtc, string User, string Message, string? Machine = null, string? Detail = null);

/// <summary>
///     A Silo's audit log: the <c>Audit</c> table (one row per event) and the <c>SaveLog</c> table (one row per save), read together, newest
///     first. Writing an event does not mark the Silo as having unsaved changes; it is kept by the next save.
/// </summary>
public interface IAuditStore
{
    /// <summary>The newest <paramref name="limit" /> lines of the log, newest first.</summary>
    IReadOnlyList<AuditRecord> GetAuditLog(int limit = 5000);

    /// <summary>Adds an event to the <c>Audit</c> table, as the current user.</summary>
    void AppendAudit(string message);
}
