using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Models;
using Codekali.Net.Config.UI.Models.Constants;
using Microsoft.Extensions.Logging;

namespace Codekali.Net.Config.UI.Services;

/// <summary>
/// Concrete file system implementation of <see cref="IConfigFileRepository"/>.
/// This is the only class in the library that directly calls <see cref="File"/> and <see cref="Directory"/> APIs.
/// </summary>
/// <remarks>
/// <para>
/// <b>Write safety</b> — every write goes through a per-file <see cref="SemaphoreSlim"/>
/// so that two concurrent writers cannot interleave and corrupt the file, and the
/// content is written to a temporary file first and then atomically moved into place.
/// </para>
/// <para>
/// <b>Path safety</b> — <see cref="ResolvePath"/> canonicalises the requested file name
/// with <see cref="Path.GetFullPath(string)"/> and rejects any result that escapes
/// the configured configuration directory, preventing path-traversal reads and writes.
/// </para>
/// </remarks>
internal sealed class ConfigFileRepository(ConfigUIOptions options, ILogger<ConfigFileRepository> logger) : IConfigFileRepository
{
    private readonly string _configDirectory = options.ConfigDirectory ?? Directory.GetCurrentDirectory();

    /// <summary>
    /// The canonical absolute path of the configuration directory. Every resolved path
    /// is checked against this value to guarantee it stays inside the config folder.
    /// </summary>
    private readonly string _canonicalConfigDirectory = Path.GetFullPath(
        options.ConfigDirectory ?? Directory.GetCurrentDirectory());

    /// <summary>
    /// One lock per file path — prevents concurrent writes to the same file from
    /// interleaving and corrupting it.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _writeLocks = new();

    /// <inheritdoc/>
    public IEnumerable<string> DiscoverFiles()
    {
        if (!Directory.Exists(_configDirectory))
        {
            logger.LogWarning("Config directory does not exist: {Dir}", _configDirectory);
            return Enumerable.Empty<string>();
        }

        return Directory
            // The pattern must match the base "appsettings.json" as well as the
            // environment-specific "appsettings.<env>.json" files. Anchoring on
            // "appsettings.*.json" silently dropped the base file, even though
            // ExtractEnvironment still resolves it to the "Base" environment.
            .EnumerateFiles(_configDirectory, $"{ConfigUIConstants.AppsettingsFileName.Prefix.TrimEnd('.')}*{ConfigUIConstants.AppsettingsFileName.Extension}", SearchOption.TopDirectoryOnly)
            .Where(f => !Path.GetFileName(f).Contains(".audit.", StringComparison.OrdinalIgnoreCase)
                     && !f.EndsWith(ConfigUIConstants.BackupFileName.Extension, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f);
    }

    /// <inheritdoc/>
    public async Task<string> ReadAllTextAsync(string fullPath, CancellationToken ct = default)
    {
        logger.LogDebug("Reading file: {Path}", fullPath);
        return await File.ReadAllTextAsync(fullPath, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task WriteAllTextAsync(string fullPath, string content, CancellationToken ct = default) =>
        WriteAtomicAsync(fullPath, path => File.WriteAllTextAsync(path, content, ct), ct);

    internal Task WriteJsonArrayAsync<T>(string fullPath, IAsyncEnumerable<T> entries,
        System.Text.Json.JsonSerializerOptions settings, CancellationToken ct) =>
        WriteAtomicAsync(fullPath, async path =>
        {
            await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write,
                FileShare.None, 16384, FileOptions.Asynchronous);
            await System.Text.Json.JsonSerializer.SerializeAsync(stream, entries, settings, ct).ConfigureAwait(false);
        }, ct);

    private async Task WriteAtomicAsync(string fullPath, Func<string, Task> write, CancellationToken ct)
    {
        logger.LogDebug("Writing file: {Path}", fullPath);

        var lockKey = Path.GetFullPath(fullPath);
        var sem = _writeLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));

        // Acquire the per-file lock. A short timeout keeps a stuck writer from
        // blocking the request pipeline indefinitely.
        if (!await sem.WaitAsync(ConfigUIConstants.WriteLockTimeout, ct).ConfigureAwait(false))
        {
            throw new TimeoutException(
                $"Timed out after {ConfigUIConstants.WriteLockTimeout.TotalSeconds:F0}s waiting for " +
                $"exclusive access to '{fullPath}'. Another write is in progress — please retry.");
        }

        try
        {
            await ReplaceFromTempAsync(fullPath, write).ConfigureAwait(false);
        }
        finally
        {
            sem.Release();
        }
    }

    /// <summary>
    /// Writes the content to a temporary file in the same directory and then moves it
    /// over the target path. The move is atomic on Windows and POSIX filesystems, so a
    /// crash mid-write can never leave a partially-written configuration file behind.
    /// </summary>
    private static async Task ReplaceFromTempAsync(string fullPath, Func<string, Task> write)
    {
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = fullPath + ConfigUIConstants.TempFileSuffix;

        try
        {
            await write(tempPath).ConfigureAwait(false);

            // Move the temporary file over the target. The overwrite overload of
            // File.Move is atomic on both Windows and POSIX. The fallback covers
            // filesystems that do not support the overload.
            try
            {
                File.Move(tempPath, fullPath, overwrite: true);
            }
            catch (PlatformNotSupportedException)
            {
                if (File.Exists(fullPath))
                    File.Delete(fullPath);
                File.Move(tempPath, fullPath);
            }
        }
        catch
        {
            // Never leave a stray .tmp file behind on failure.
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken ct = default)
    {
        logger.LogDebug("Copying {Source} -> {Destination}", sourcePath, destinationPath);
        var content = await File.ReadAllTextAsync(sourcePath, ct).ConfigureAwait(false);
        await WriteAllTextAsync(destinationPath, content, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public bool FileExists(string fullPath) => File.Exists(fullPath);

    /// <inheritdoc/>
    public DateTimeOffset GetLastWriteTime(string fullPath) =>
        File.Exists(fullPath)
            ? new DateTimeOffset(File.GetLastWriteTimeUtc(fullPath), TimeSpan.Zero)
            : DateTimeOffset.MinValue;

    /// <inheritdoc/>
    /// <remarks>
    /// The file name is canonicalised and verified to remain inside the configured
    /// configuration directory. A name containing traversal sequences such as
    /// <c>../../secrets.json</c> is rejected with an <see cref="ArgumentException"/>.
    /// </remarks>
    public string ResolvePath(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("File name must not be empty.", nameof(fileName));

        // Treat both separator styles consistently, including Windows paths sent
        // to a Linux server. A drive-qualified path is never a config file name.
        var relativePath = fileName.Replace('\\', '/');
        if (Path.IsPathRooted(relativePath) ||
            (relativePath.Length >= 2 && char.IsAsciiLetter(relativePath[0]) && relativePath[1] == ':'))
            throw new ArgumentException(
                $"Absolute paths are not allowed: '{fileName}'.", nameof(fileName));

        var combined = Path.GetFullPath(Path.Combine(_canonicalConfigDirectory, relativePath));

        // The resolved path must sit inside the config directory. Compare with an
        // ordinal check and a trailing separator so that a sibling folder whose name
        // merely starts with the config directory name ("/cfg" vs "/cfgsecret") is
        // not treated as being inside it.
        var configDirWithSeparator = _canonicalConfigDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? _canonicalConfigDirectory
            : _canonicalConfigDirectory + Path.DirectorySeparatorChar;

        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!combined.StartsWith(configDirWithSeparator, pathComparison))
            throw new ArgumentException(
                $"Path traversal detected: '{fileName}' resolves outside the configuration directory.",
                nameof(fileName));

        return combined;
    }

    /// <inheritdoc/>
    public IEnumerable<string> DiscoverBackups(string fullPath) =>
        Directory
            .EnumerateFiles(
                Path.GetDirectoryName(fullPath) ?? _configDirectory,
                Path.GetFileName(fullPath) + ".*" + ConfigUIConstants.BackupFileName.Extension,
                SearchOption.TopDirectoryOnly)
                .Select(x => Path.GetFileName(x))
                .OrderByDescending(f => f);
}
