using Codekali.Net.Config.UI.Models;

namespace Codekali.Net.Config.UI.Interfaces;

/// <summary>
/// Appends write operations to a per-file append-only audit log.
/// Only active when <see cref="ConfigUIOptions.EnableAuditLogging"/> is <c>true</c>.
/// </summary>
public interface IAuditService
{
    /// <summary>Records a write operation against <paramref name="fileName"/>.</summary>
    Task RecordAsync(string fileName, AuditOperation operation,
        string keyPath, string? oldValue, string? newValue,
        CancellationToken ct = default);

    /// <summary>Returns all audit entries for <paramref name="fileName"/>, newest-first.</summary>
    Task<OperationResult<IReadOnlyList<AuditEntry>>> GetEntriesAsync(
        string fileName, CancellationToken ct = default);

    /// <summary>
    /// Returns the audit entries for <paramref name="fileName"/> that fall within the
    /// given date range, newest-first. Both bounds are optional and inclusive:
    /// a null <paramref name="from"/> means "no lower bound" and a null
    /// <paramref name="to"/> means "no upper bound".
    /// </summary>
    /// <param name="fileName">The appsettings file name.</param>
    /// <param name="from">The earliest timestamp to include, or null for no lower bound.</param>
    /// <param name="to">The latest timestamp to include, or null for no upper bound.</param>
    /// <param name="ct">A cancellation token.</param>
    Task<OperationResult<IReadOnlyList<AuditEntry>>> GetEntriesAsync(
        string fileName, DateTimeOffset? from, DateTimeOffset? to,
        CancellationToken ct = default);
}