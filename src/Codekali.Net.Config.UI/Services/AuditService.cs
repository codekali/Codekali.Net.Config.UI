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
            try
            {
                var entries = PrependAsync(auditPath, entry, ct);
                if (repository is ConfigFileRepository files)
                    await files.WriteJsonArrayAsync(auditPath, entries, _opts, ct).ConfigureAwait(false);
                else
                {
                    // Preserve the string-only contract of third-party repositories.
                    using var buffer = new MemoryStream();
                    await JsonSerializer.SerializeAsync(buffer, entries, _opts, ct).ConfigureAwait(false);
                    await repository.WriteAllTextAsync(auditPath,
                        System.Text.Encoding.UTF8.GetString(buffer.ToArray()), ct).ConfigureAwait(false);
                }
            }
            catch (JsonException ex)
            {
                logger.LogWarning(ex, "Invalid audit log for {FileName}. The original file was preserved.", fileName);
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

    // Stream directly from the previous snapshot into the atomic replacement.
    // Only a day change requires materialising the old log for archive recovery.
    private async IAsyncEnumerable<AuditEntry> PrependAsync(string path, AuditEntry entry,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return entry;
        if (!repository.FileExists(path)) yield break;

        await using Stream input = repository is ConfigFileRepository
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                16384, FileOptions.Asynchronous | FileOptions.SequentialScan)
            : new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                await repository.ReadAllTextAsync(path, ct).ConfigureAwait(false)));

        var count = 1;
        var max = options.MaxAuditLogEntries;
        List<AuditEntry>? previous = null;
        await foreach (var item in JsonSerializer.DeserializeAsyncEnumerable<AuditEntry>(input, _opts, ct).ConfigureAwait(false))
        {
            if (item is null) continue;
            if (count == 1 && item.Timestamp.UtcDateTime.Date != entry.Timestamp.UtcDateTime.Date)
                previous ??= [];
            if (previous is not null) previous.Add(item);
            else if (max == 0 || count < max) yield return item;
            count++;
        }
        if (previous is null || RotateIfDayChanged(path, previous)) yield break;
        foreach (var item in max == 0 ? previous : previous.Take(max - 1))
            yield return item;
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
                var existing = File.ReadLines(archivePath)
                    .Where(l => !string.IsNullOrWhiteSpace(l))
                    .ToHashSet(StringComparer.Ordinal);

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
        return InternalHelpers.ExtractEnvironment(fileName);
    }
}