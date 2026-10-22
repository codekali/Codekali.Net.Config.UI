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
    /// <summary>
    /// Options for the active <c>.audit.json</c> log.
    /// <para>
    /// The enum converter matters here: without it <see cref="AuditOperation"/>
    /// is written as a number, and the numeric value of an enum member would
    /// be baked into the file. Reordering or inserting a member would then
    /// silently reinterpret historical records. The API layer already
    /// serialised the enum as a string, so this also removes the mismatch
    /// between what is on disk and what the API returns.
    /// </para>
    /// </summary>
    private static readonly JsonSerializerOptions _opts = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    /// <summary>
    /// Compact options for the JSON Lines archive. The active log is indented
    /// for readability, but an archive entry must occupy exactly one line so
    /// the file can be streamed or piped into a log shipper line by line.
    /// </summary>
    private static readonly JsonSerializerOptions _archiveOpts = new()
    {
        WriteIndented = false,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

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

            // The date the active log belongs to is derived from its own
            // entries, not just from this process's memory. The in-memory map
            // starts empty on every process start, so relying on it alone meant
            // a log left over from a previous day was adopted into the new
            // day's log instead of being archived.
            var previousDate = ResolveLogDate(previousEntries);

            if (previousDate is not null && previousDate == today)
                return false;   // same day — nothing to rotate

            _logDates[auditPath] = today;

            // Nothing accumulated under the previous day — nothing to archive.
            if (previousDate is null || previousEntries.Count == 0) return false;

            var archivePath = auditPath.Replace(
                ".audit.json", $".audit.{previousDate}.jsonl", StringComparison.OrdinalIgnoreCase);

            // The archive for that day may already exist — for example when the
            // process restarted and the active log was never cleared. Append to
            // it rather than skipping, so the day's entries are all preserved.
            var lines = previousEntries
                .Select(e => JsonSerializer.Serialize(e, _archiveOpts))
                .ToList();

            if (File.Exists(archivePath))
            {
                var existing = File.ReadAllLines(archivePath)
                    .Where(l => !string.IsNullOrWhiteSpace(l))
                    .ToList();

                // Only append entries that are not already archived, so a
                // repeated rotation does not duplicate them.
                var toAppend = lines.Where(l => !existing.Contains(l)).ToList();
                if (toAppend.Count == 0) return true;

                File.AppendAllText(archivePath,
                    Environment.NewLine + string.Join(Environment.NewLine, toAppend));
            }
            else
            {
                File.WriteAllText(archivePath, string.Join(Environment.NewLine, lines));
            }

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

    /// <summary>
    /// Determines the calendar day the active log belongs to, based on the
    /// timestamps of the entries it contains. Returns <c>null</c> when the log
    /// is empty.
    /// </summary>
    private static string? ResolveLogDate(List<AuditEntry> entries)
    {
        if (entries.Count == 0) return null;

        // The log belongs to the day of its most recent entry. Entries are
        // stored newest-first, but the maximum is used so the result does not
        // depend on the ordering.
        return entries.Max(e => e.Timestamp.UtcDateTime).ToString("yyyy-MM-dd");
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