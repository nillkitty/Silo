namespace Silo.DbModel.Worlds;

/// <summary>
///     An object of a World as it was last imported: the World's copy of it (its connector space entry), kept in the World's own
///     database. The import stage writes it; the sync stage flows it into the Metaverse and links it with a
///     <see cref="Meta.Connector" />.
/// </summary>
public class CsObj : IWorldPart
{
    /// <summary>Primary key (unique within the World)</summary>
    public long Id { get; set; }

    /// <summary>The World the object belongs to</summary>
    public World World { get; set; } = null!;

    /// <summary>The name of the <see cref="Worlds.WorldType" /> the object is of</summary>
    public string WorldType { get; set; } = string.Empty;

    /// <summary>The object's key in the source (its anchor)</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>The object's full path, URI or distinguished name in the source, when it has one</summary>
    public string AbsolutePath { get; set; } = string.Empty;

    /// <summary>The values read from the source, by World field name</summary>
    public Dictionary<string, object?> Values { get; set; } = new();

    /// <summary>A hash of the values as the source gave them, to tell a changed object from an unchanged one</summary>
    public string Hash { get; set; } = string.Empty;

    /// <summary>When the values were last read and found different (or first read)</summary>
    public DateTime Imported { get; set; } = DateTime.UtcNow;

    /// <summary>When the object last flowed into the Metaverse (null: never)</summary>
    public DateTime? Synced { get; set; }

    public CsObjState State { get; set; }

    /// <summary>Why the object cannot be synced, if it cannot</summary>
    public CsFault Fault { get; set; }

    /// <summary>What went wrong, in words, when <see cref="Fault" /> is set</summary>
    public string LastError { get; set; } = string.Empty;

    public DateTime? FaultedAt { get; set; }

    /// <summary>A short name for the object: its Name value, else the last part of its path, else its key.</summary>
    public string DisplayName
    {
        get
        {
            if (Values.TryGetValue("Name", out var name) && name?.ToString() is { Length: > 0 } n) return n;
            string path = AbsolutePath.Length > 0 ? AbsolutePath : Key;
            int    cut  = path.TrimEnd('\\', '/').LastIndexOfAny(['\\', '/']);
            return cut >= 0 ? path.TrimEnd('\\', '/')[(cut + 1)..] : path;
        }
    }
}

[Flags]
public enum CsObjState
{
    None = 0,

    /// <summary>Imported changes have not flowed into the Metaverse yet</summary>
    PendingInboundSync = 1,

    /// <summary>The source no longer has the object; it is kept until it is deleted from the World</summary>
    Gone = 2
}

/// <summary>Why a connector space object is faulted.</summary>
public enum CsFault
{
    None,

    /// <summary>The Metaverse object it would join is already linked to another object of the same World</summary>
    JoinCollision,

    /// <summary>Saving its changes to the source failed during export</summary>
    ExportFailed,

    /// <summary>Its changes could not be imported (read or written into the Silo)</summary>
    ImportFailed,

    /// <summary>Its key (anchor), path or another needed reference is missing or invalid</summary>
    InvalidIdentity
}
