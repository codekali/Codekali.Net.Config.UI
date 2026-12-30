using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Models;
using Codekali.Net.Config.UI.Models.Constants;
using Microsoft.Extensions.Logging;
using System.Text.Json.Nodes;

namespace Codekali.Net.Config.UI.Services;

/// <summary>
/// Internal shared helpers used across multiple services.
/// Consolidates logic that was previously duplicated in AppSettingsService,
/// AuditService, EnvironmentSwapService, JsonPatchHelper, and JsonCommentPreservingWriter.
/// </summary>
internal static class InternalHelpers
{
    /// <summary>
    /// Extracts the environment name from an appsettings file name.
    /// Examples: "appsettings.json" → "Base", "appsettings.Development.json" → "Development"
    /// </summary>
    public static string ExtractEnvironment(string fileName)
    {
        if (!fileName.StartsWith(ConfigUIConstants.AppsettingsFileName.Prefix, StringComparison.OrdinalIgnoreCase))
            return "Unknown";

        var middle = fileName[ConfigUIConstants.AppsettingsFileName.Prefix.Length..];
        if (middle.Equals(ConfigUIConstants.AppsettingsFileName.Extension.TrimStart('.'), StringComparison.OrdinalIgnoreCase))
            return "Base";

        return middle.EndsWith(ConfigUIConstants.AppsettingsFileName.Extension, StringComparison.OrdinalIgnoreCase)
            ? middle[..^ConfigUIConstants.AppsettingsFileName.Extension.Length]
            : middle;
    }

    /// <summary>
    /// Splits a colon-separated JSON path into its segments.
    /// Empty segments are removed. Example: "Logging:LogLevel:Default" → ["Logging", "LogLevel", "Default"]
    /// </summary>
    public static string[] SplitPath(string path)
        => path.Split(':', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Loads a JSON file into a <see cref="JsonObject"/> for read-only operations
    /// (existence checks, conflict checks, schema validation). Comments and trailing
    /// commas are silently accepted. Returns null with an error message if the file
    /// cannot be read or parsed.
    /// </summary>
    /// <param name="repository">The file repository for path resolution and I/O.</param>
    /// <param name="fileName">The appsettings file name (e.g., "appsettings.Development.json").</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="logger">Optional logger for diagnostic warnings (e.g., rejected paths).</param>
    /// <returns>A tuple of (JsonObject root, error message). If root is non-null, error is null. If root is null, error contains the failure reason.</returns>
    public static async Task<(JsonObject? root, string? error)> LoadRootForReadAsync(
        IConfigFileRepository repository,
        string fileName,
        CancellationToken ct,
        ILogger? logger = null)
    {
        string fullPath;
        try
        {
            fullPath = repository.ResolvePath(fileName);
        }
        catch (ArgumentException ex)
        {
            logger?.LogWarning("Rejected read of '{FileName}': {Reason}", fileName, ex.Message);
            return (null, ex.Message);
        }

        if (!repository.FileExists(fullPath))
            return (null, $"File not found: {fileName}");

        try
        {
            var raw = await repository.ReadAllTextAsync(fullPath, ct).ConfigureAwait(false);
            var root = JsonPatchHelper.ParseObject(raw);
            if (root is null)
                return (null, $"'{fileName}' does not contain a valid JSON object.");
            return (root, null);
        }
        catch (Exception ex)
        {
            return (null, $"Failed to read '{fileName}': {ex.Message}");
        }
    }
}