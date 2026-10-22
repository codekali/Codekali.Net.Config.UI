namespace Codekali.Net.Config.UI.Models;

/// <summary>A single entry in the per-file change audit log.</summary>
public sealed class AuditEntry
{
    public DateTimeOffset Timestamp { get; init; }
    public AuditOperation Operation { get; init; }
    public string KeyPath { get; init; } = string.Empty;
    public string? OldValue { get; init; }
    public string? NewValue { get; init; }
    public string Environment { get; init; } = string.Empty;
}

/// <summary>The type of write operation that was audited.</summary>
/// <remarks>
/// The member order is part of the on-disk format: audit logs written before
/// v1.4 stored <c>Operation</c> as its numeric value, so reordering or
/// inserting a member would reinterpret historical records. The log now
/// stores the member name, but the numeric form is still read for
/// compatibility with existing logs. <b>Do not reorder these members.</b>
/// </remarks>
public enum AuditOperation { Add, Update, Delete, Restore, SaveRaw, AppendArrayItem, RemoveArrayItem }