using System.Text.Json;
using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Models;
using Codekali.Net.Config.UI.Models.Constants;
using Microsoft.Extensions.Logging;

namespace Codekali.Net.Config.UI.Services;

/// <summary>
/// Writes audit entries to a <c>{fileName}.audit.json</c> file
/// alongside each appsettings file. Thread-safe via a per-file SemaphoreSlim.
/// </summary>
internal sealed class AuditService(
    IConfigFileRepository repository,
    ConfigUIOptions options,
    ILogger<AuditService> logger) : IAuditService
{
    private static readonly JsonSerializerOptions _opts = new() { WriteIndented = true };
    // One semaphore per audit file path to prevent concurrent write corruption.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim>
        _locks = new();

    /// <summary>
    /// The date stamp of the currently active audit log, keyed by log path.
    /// When the day changes, the existing log is archived to
    /// <c>{name}.audit.{yyyy-MM-dd}.jsonl</c> — one JSON object per line — and
    /// the active log starts empty.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _logDates = new();

    public async Task RecordAsync(string fileName, AuditOperation operation,
        string keyPath, string? oldValue, string? newValue, CancellationToken ct = default)
    {
        if (!options.EnableAuditLogging) return;

        var entry = new AuditEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Operation = operation,
            KeyPath = keyPath,
            OldValue = oldValue,
            NewValue = newValue,
            Environment = ExtractEnvironment(fileName),
        };

        if (options.ForwardAuditToLogger)
            logger.LogInformation("[Audit] {Op} {Key} in {File} — old={Old} new={New}",
                operation, keyPath, fileName, oldValue, newValue);

        var auditPath = repository.ResolvePath(fileName + ".audit.json");
        var sem = _locks.GetOrAdd(auditPath, _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            List<AuditEntry> entries = [];
            if (repository.FileExists(auditPath))
            {
                var raw = await repository.ReadAllTextAsync(auditPath, ct).ConfigureAwait(false);
                try { entries = JsonSerializer.Deserialize<List<AuditEntry>>(raw, _opts) ?? []; }
                catch { /* corrupt file — start fresh */ }
            }

            // Rotate before the new entry is added, so the archive contains only
            // the entries from the previous day. When a rotation happens the
            // active log starts empty — the archived entries are not carried over.
            if (RotateIfDayChanged(auditPath, entries))
                entries.Clear();

            entries.Insert(0, entry); // newest first

            // Trim the log so it cannot grow without bound. The newest entries are
            // kept — the oldest are dropped first.
            var max = options.MaxAuditLogEntries;
            if (max > 0 && entries.Count > max)
            {
                var removed = entries.Count - max;
                entries.RemoveRange(max, removed);
                logger.LogDebug(
                    "Trimmed {Count} old audit entries for {File} (max {Max}).",
                    removed, fileName, max);
            }

            try
            {
                await repository.WriteAllTextAsync(auditPath,
                    JsonSerializer.Serialize(entries, _opts), ct).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                // The audit log has its own per-file lock. The configuration
                // write this entry describes has already been committed by the
                // time we get here, so a lock conflict on the audit file must
                // not fail the operation or report it as a write conflict --
                // that would be a misleading 409 for a change that succeeded.
                // Losing one audit entry is preferable to failing a completed
                // write, so log it and carry on.
                logger.LogWarning(ex,
                    "Could not write audit entry for {FileName} — the audit log is locked by another writer. The change itself was saved.",
                    fileName);
            }
        }
        finally { sem.Release(); }
    }

    /// <summary>
    /// Archives the active audit log to a dated sidecar file when the calendar day
    /// has changed since the last write. The archive is written as JSON Lines so it
    /// can be streamed without loading the whole file into memory.
    /// </summary>
    /// <returns>
    /// <c>true</c> when a rotation was performed and the active log must be reset;
    /// <c>false</c> otherwise.
    /// </returns>
    private bool RotateIfDayChanged(string auditPath, List<AuditEntry> previousEntries)
    {
        try
        {
            var today = DateTime.UtcNow.ToString("yyyy-MM-dd");

            if (_logDates.TryGetValue(auditPath, out var currentDate) && currentDate == today)
                return false;   // same day — nothing to rotate

            var previousDate = currentDate;
            _logDates[auditPath] = today;

            // First write of the session for this file — there is no previous
            // archive to create, and the existing log (if any) predates us.
            if (previousDate is null) return false;

            // Nothing accumulated under the previous day — nothing to archive.
            if (previousEntries.Count == 0) return false;

            var archivePath = auditPath.Replace(
                ".audit.json", $".audit.{previousDate}.jsonl", StringComparison.OrdinalIgnoreCase);

            if (File.Exists(archivePath)) return false;   // already archived for that day

            var lines = string.Join(
                Environment.NewLine,
                previousEntries.Select(e => JsonSerializer.Serialize(e, _opts)));

            File.WriteAllText(archivePath, lines);
            logger.LogInformation("Rotated audit log for {Path} to {ArchivePath}",
                auditPath, archivePath);
            return true;
        }
        catch (Exception ex)
        {
            // Rotation is best-effort — a failure here must never lose an audit entry.
            logger.LogWarning(ex, "Failed to rotate audit log {AuditPath}", auditPath);
            return false;
        }
    }

    public async Task<OperationResult<IReadOnlyList<AuditEntry>>> GetEntriesAsync(
        string fileName, CancellationToken ct = default)
    {
        var all = await ReadAllEntriesAsync(fileName, ct).ConfigureAwait(false);
        if (!all.IsSuccess) return all;
        return OperationResult<IReadOnlyList<AuditEntry>>.Success(all.Value!);
    }

    public async Task<OperationResult<IReadOnlyList<AuditEntry>>> GetEntriesAsync(
        string fileName, DateTimeOffset? from, DateTimeOffset? to,
        CancellationToken ct = default)
    {
        var all = await ReadAllEntriesAsync(fileName, ct).ConfigureAwait(false);
        if (!all.IsSuccess) return all;

        IEnumerable<AuditEntry> query = all.Value!;
        if (from.HasValue)
            query = query.Where(e => e.Timestamp >= from.Value);
        if (to.HasValue)
            query = query.Where(e => e.Timestamp <= to.Value);

        return OperationResult<IReadOnlyList<AuditEntry>>.Success(query.ToList());
    }

    /// <summary>
    /// Reads and deserialises the whole audit log for <paramref name="fileName"/>.
    /// </summary>
    private async Task<OperationResult<IReadOnlyList<AuditEntry>>> ReadAllEntriesAsync(
        string fileName, CancellationToken ct)
    {
        string auditPath;
        try
        {
            auditPath = repository.ResolvePath(fileName + ".audit.json");
        }
        catch (ArgumentException ex)
        {
            logger.LogWarning("Rejected audit read of '{FileName}': {Reason}", fileName, ex.Message);
            return OperationResult<IReadOnlyList<AuditEntry>>.Failure(ex.Message);
        }

        if (!repository.FileExists(auditPath))
            return OperationResult<IReadOnlyList<AuditEntry>>.Success([]);

        try
        {
            var raw = await repository.ReadAllTextAsync(auditPath, ct).ConfigureAwait(false);
            var entries = JsonSerializer.Deserialize<List<AuditEntry>>(raw, _opts) ?? [];
            return OperationResult<IReadOnlyList<AuditEntry>>.Success(entries);
        }
        catch (Exception ex)
        {
            return OperationResult<IReadOnlyList<AuditEntry>>.Failure(ex.Message);
        }
    }

    private static string ExtractEnvironment(string fileName)
    {
        if (!fileName.StartsWith(ConfigUIConstants.AppsettingsFileName.Prefix, StringComparison.OrdinalIgnoreCase)) return "Unknown";
        var middle = fileName[ConfigUIConstants.AppsettingsFileName.Prefix.Length..];
        if (middle.Equals("json", StringComparison.OrdinalIgnoreCase)) return "Base";
        return middle.EndsWith(ConfigUIConstants.AppsettingsFileName.Extension, StringComparison.OrdinalIgnoreCase)
            ? middle[..^ConfigUIConstants.AppsettingsFileName.Extension.Length] : middle;
    }
}