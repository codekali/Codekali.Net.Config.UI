using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Models;
using Codekali.Net.Config.UI.Models.Constants;
using Codekali.Net.Config.UI.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codekali.Net.Config.UI.Middleware
{
    /// <summary>
    /// Handles all /config-ui/api/* requests. Routing is a hybrid of two
    /// mechanisms: file-scoped sub-routes under <c>api/files/{file}/...</c> are
    /// dispatched through a static route table built once at construction,
    /// where each entry is a (method, action) pair mapped to a focused handler
    /// method; the top-level sub-paths (<c>files</c>, <c>swap</c>, <c>diff</c>,
    /// <c>conflicts</c>, <c>validate</c>, <c>assertions/run</c>, <c>schema</c>,
    /// <c>hot-reload-status</c>) are dispatched by direct branches in
    /// <see cref="HandleApiAsync"/>.
    /// </summary>
    internal sealed class ConfigUIApiHandler
    {
        private readonly IAppSettingsService _appSettings;
        private readonly IEnvironmentSwapService _envSwap;
        private readonly IAuditService _audit;
        private readonly IBackupService _backup; 
        private readonly ISchemaValidationService _schemaValidation;
        private readonly IAssertionRunnerService _assertionRunner;

        private static readonly JsonSerializerOptions _readOpts = new()
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };

        private readonly IReadOnlyDictionary<(string Method, string Action),
            Func<HttpContext, string, Task>> _fileRoutes;

        private readonly ILogger<ConfigUIApiHandler> _logger;

        public ConfigUIApiHandler(
            IAppSettingsService appSettingsService,
            IEnvironmentSwapService environmentSwapService,
            IAuditService auditService,
            IBackupService backupService,
            ISchemaValidationService schemaValidationService,
            IAssertionRunnerService assertionRunnerService,
            ILogger<ConfigUIApiHandler> logger)
        {
            _appSettings = appSettingsService;
            _envSwap = environmentSwapService;
            _audit = auditService;
            _backup = backupService;
            _schemaValidation = schemaValidationService;
            _assertionRunner = assertionRunnerService;
            _logger = logger;

            _fileRoutes = new Dictionary<(string, string), Func<HttpContext, string, Task>>()
            {
                [("GET", "entries")] = GetEntriesAsync,
                [("GET", "raw")] = GetRawAsync,
                [("GET", "backups")] = GetBackupsAsync,
                [("GET", "value")] = GetValueAsync,
                [("POST", "entries")] = PostEntryAsync,
                [("POST", "backup")] = PostBackupAsync,
                [("POST", "array-append")] = PostArrayAppendAsync,   // ← new
                [("PUT", "entries")] = PutEntryAsync,
                [("PUT", "raw")] = PutRawAsync,
                [("DELETE", "entries")] = DeleteEntryAsync,
                [("DELETE", "array-item")] = DeleteArrayItemAsync,   // ← new
                [("GET", "audit")] = GetAuditAsync,
                [("GET", "backups/diff")] = GetBackupDiffAsync,
                [("DELETE", "backup")] = DeleteBackupAsync,
                [("POST", "backup/suggest")] = GetBackupSuggestAsync,
                [("POST", "backup/restore")] = PostBackupRestoreAsync,
            };
        }

        public async Task HandleApiAsync(HttpContext ctx, string apiPath, string method)
        {
            if (apiPath.Equals("hot-reload-status", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await HandleHotReloadStatusAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("files", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await HandleGetFilesAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("swap", StringComparison.OrdinalIgnoreCase) && method == "POST")
            { await HandleSwapAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("diff", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await HandleDiffAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("conflicts", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await HandleConflictsAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("validate", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await HandleValidateAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("assertions/run", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await HandleAssertionsRunAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("schema", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await HandleGetSchemaAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.StartsWith("files/", StringComparison.OrdinalIgnoreCase))
            {
                var parts = apiPath.Split('/', 4);
                if (parts.Length >= 3)
                {
                    var fileName = Uri.UnescapeDataString(parts[1]);

                    // The action may be followed by a key path, e.g.
                    // "entries/Logging%3ALogLevel" (DELETE) or "entries" (GET/POST).
                    // Try the longest suffix first so "backups/diff" is not mistaken
                    // for the "backups" action, then fall back to shorter suffixes.
                    for (var take = parts.Length - 2; take >= 1; take--)
                    {
                        var action = string.Join('/', parts.Skip(2).Take(take));
                        if (_fileRoutes.TryGetValue((method, action), out var handler))
                        { await handler(ctx, fileName).ConfigureAwait(false); return; }
                    }
                }
            }

            ctx.Response.StatusCode = 404;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { error = $"Unknown API route: {apiPath}" }).ConfigureAwait(false);
        }

        // ── Audit handlers ────────────────────────────────────────────────

        private async Task GetAuditAsync(HttpContext ctx, string fileName)
        {
            // Optional date-range filter — ?from=2026-01-01&to=2026-12-31
            var from = ParseTimestamp(ctx.Request.Query["from"].ToString());
            var to = ParseTimestamp(ctx.Request.Query["to"].ToString());

            var result = from.HasValue || to.HasValue
                ? await _audit.GetEntriesAsync(fileName, from, to, ctx.RequestAborted).ConfigureAwait(false)
                : await _audit.GetEntriesAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);

            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        /// <summary>
        /// Parses an optional ISO-8601 timestamp query parameter.
        /// Returns null when the value is empty or cannot be parsed.
        /// </summary>
        private static DateTimeOffset? ParseTimestamp(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
                ? parsed
                : null;
        }

        private async Task GetBackupDiffAsync(HttpContext ctx, string fileName)
        {
            var backupPath = Uri.UnescapeDataString(ctx.Request.Query["backup"].ToString());
            if (string.IsNullOrWhiteSpace(backupPath))
            { await BadRequestAsync(ctx, "Missing 'backup' query param.").ConfigureAwait(false); return; }
            var result = await _backup.GetDiffContentAsync(fileName, backupPath, ctx.RequestAborted).ConfigureAwait(false);
            if (!result.IsSuccess) { await RespondAsync(ctx, result).ConfigureAwait(false); return; }
            ctx.Response.StatusCode = 200;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = true, data = new { current = result.Value.current, backup = result.Value.backup } })
                .ConfigureAwait(false);
        }

        private async Task DeleteBackupAsync(HttpContext ctx, string fileName)
        {
            var backupPath = Uri.UnescapeDataString(ctx.Request.Query["path"].ToString());
            if (string.IsNullOrWhiteSpace(backupPath))
            { await BadRequestAsync(ctx, "Missing 'path' query param.").ConfigureAwait(false); return; }
            var result = await _backup.DeleteBackupAsync(backupPath, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private async Task GetBackupSuggestAsync(HttpContext ctx, string fileName)
        {
            var suggestion = await _backup.GetNextSuggestedNameAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);
            ctx.Response.StatusCode = 200;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = true, data = suggestion }).ConfigureAwait(false);
        }
        private async Task PostBackupRestoreAsync(HttpContext ctx, string fileName)
        {
            var body = await ReadBodyAsync<RestorePayload>(ctx).ConfigureAwait(false);
            if (body is null || string.IsNullOrWhiteSpace(body.BackupPath))
            { await BadRequestAsync(ctx, "Missing 'backupPath' in request body.").ConfigureAwait(false); return; }
            var result = await _backup.RestoreBackupAsync(body.BackupPath, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        // ── Top-level handlers ────────────────────────────────────────────────

        private async Task HandleGetFilesAsync(HttpContext ctx)
        {
            var result = await _appSettings.GetAllFilesAsync(ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private async Task HandleSwapAsync(HttpContext ctx)
        {
            var request = await ReadBodyAsync<SwapRequest>(ctx).ConfigureAwait(false);
            if (request is null) { await BadRequestAsync(ctx, "Invalid swap request body.").ConfigureAwait(false); return; }
            var result = await _envSwap.ExecuteSwapAsync(request, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private async Task HandleDiffAsync(HttpContext ctx)
        {
            var source = ctx.Request.Query["source"].ToString();
            var target = ctx.Request.Query["target"].ToString();
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
            { await BadRequestAsync(ctx, "Both 'source' and 'target' query params are required.").ConfigureAwait(false); return; }
            var result = await _envSwap.CompareFilesAsync(source, target, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private async Task HandleConflictsAsync(HttpContext ctx)
        {
            var target = ctx.Request.Query["target"].ToString();
            var keys = ctx.Request.Query["keys"].ToString()
                .Split(',', StringSplitOptions.RemoveEmptyEntries);
            var result = await _envSwap.FindConflictsAsync(target, keys, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private async Task HandleHotReloadStatusAsync(HttpContext ctx)
        {
            var result = await _appSettings.GetAllFilesAsync(ctx.RequestAborted).ConfigureAwait(false);
            if (!result.IsSuccess)
            { await RespondAsync(ctx, result).ConfigureAwait(false); return; }

            // Return last-modified timestamps keyed by fileName so the JS
            // can compare against what it last saw and detect external changes.
            var timestamps = result.Value!.ToDictionary(
                f => f.FileName,
                f => f.LastModified.ToUnixTimeMilliseconds());

            ctx.Response.StatusCode = StatusCodes.Status200OK;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = true, data = timestamps }).ConfigureAwait(false);
        }
        
        // ── v1.3: Schema Validation ───────────────────────────────────────────────

        private async Task HandleValidateAsync(HttpContext ctx)
        {
            var fileName = ctx.Request.Query["file"].ToString();
            if (string.IsNullOrWhiteSpace(fileName))
            { await BadRequestAsync(ctx, "Missing 'file' query parameter.").ConfigureAwait(false); return; }

            var rawResult = await _appSettings.GetRawJsonAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);
            if (!rawResult.IsSuccess) { await RespondAsync(ctx, rawResult).ConfigureAwait(false); return; }

            var violations = await _schemaValidation.ValidateAsync(rawResult.Value!, ctx.RequestAborted).ConfigureAwait(false);
            ctx.Response.StatusCode = 200;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = true, data = violations }).ConfigureAwait(false);
        }

        private async Task HandleGetSchemaAsync(HttpContext ctx)
        {
            var json = _schemaValidation.GetSchemaJson();
            ctx.Response.StatusCode = 200;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = true, data = json }).ConfigureAwait(false);
        }

        // ── v1.3: Assertion Runner ────────────────────────────────────────────────

        private async Task HandleAssertionsRunAsync(HttpContext ctx)
        {
            var results = await _assertionRunner.RunAllAsync(ctx.RequestAborted).ConfigureAwait(false);
            ctx.Response.StatusCode = 200;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = true, data = results, hasTests = _assertionRunner.HasTests })
                .ConfigureAwait(false);
        }

        // ── File-scoped handlers ──────────────────────────────────────────────

        private async Task GetEntriesAsync(HttpContext ctx, string fileName)
        {
            var result = await _appSettings.GetEntriesAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private async Task GetRawAsync(HttpContext ctx, string fileName)
        {
            var result = await _appSettings.GetRawJsonAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private async Task GetBackupsAsync(HttpContext ctx, string fileName)
        {
            var result = await _backup.ListBackupsAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private async Task GetValueAsync(HttpContext ctx, string fileName)
        {
            var keyPath = Uri.UnescapeDataString(ctx.Request.Query["key"].ToString());
            if (string.IsNullOrWhiteSpace(keyPath))
            { await BadRequestAsync(ctx, "Missing 'key' query parameter.").ConfigureAwait(false); return; }

            var rawResult = await _appSettings.GetRawJsonAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);
            if (!rawResult.IsSuccess) { await RespondAsync(ctx, rawResult).ConfigureAwait(false); return; }

            var root = JsonPatchHelper.ParseObject(rawResult.Value!);
            if (root is null)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                    new { success = false, error = "Invalid JSON in file." }).ConfigureAwait(false);
                return;
            }

            var node = JsonPatchHelper.GetNode(root, keyPath);
            if (node is null)
            {
                ctx.Response.StatusCode = 404;
                await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                    new { success = false, error = $"Key '{keyPath}' not found." }).ConfigureAwait(false);
                return;
            }

            var plainValue = node is JsonValue jv && jv.TryGetValue<string>(out var s)
                ? s : node.ToJsonString();

            ctx.Response.StatusCode = StatusCodes.Status200OK;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = true, data = plainValue }).ConfigureAwait(false);
        }

        private async Task PostEntryAsync(HttpContext ctx, string fileName)
        {
            var body = await ReadBodyAsync<EntryPayload>(ctx).ConfigureAwait(false);
            if (body is null) { await BadRequestAsync(ctx, "Invalid request body.").ConfigureAwait(false); return; }
            var result = await _appSettings.AddEntryAsync(
                fileName, body.KeyPath, body.JsonValue, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private async Task PostBackupAsync(HttpContext ctx, string fileName)
        {
            // Try to read the optional body with { name }. The body is optional,
            // so an unreadable one simply means "use the default name" — but it
            // is still logged, because a client sending a malformed body is a
            // bug worth surfacing rather than silently ignoring.
            BackupPayload? body = null;
            try { body = await ReadBodyAsync<BackupPayload>(ctx).ConfigureAwait(false); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Could not read the optional backup body for {FileName}; using the default backup name.",
                    fileName);
            }

            OperationResult<string> result;
            if (!string.IsNullOrWhiteSpace(body?.Name))
                result = await _backup.CreateNamedBackupAsync(fileName, body.Name, ctx.RequestAborted).ConfigureAwait(false);
            else
                result = await _backup.CreateBackupAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);

            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        // ── Array handlers (new) ──────────────────────────────────────────────

        private async Task PostArrayAppendAsync(HttpContext ctx, string fileName)
        {
            var body = await ReadBodyAsync<EntryPayload>(ctx).ConfigureAwait(false);
            if (body is null) { await BadRequestAsync(ctx, "Invalid request body.").ConfigureAwait(false); return; }
            var result = await _appSettings.AppendArrayItemAsync(
                fileName, body.KeyPath, body.JsonValue, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private async Task DeleteArrayItemAsync(HttpContext ctx, string fileName)
        {
            var keyPath = Uri.UnescapeDataString(ctx.Request.Query["key"].ToString());
            var indexStr = ctx.Request.Query["index"].ToString();

            if (string.IsNullOrWhiteSpace(keyPath))
            { await BadRequestAsync(ctx, "Missing 'key' query parameter.").ConfigureAwait(false); return; }
            if (!int.TryParse(indexStr, out var index))
            { await BadRequestAsync(ctx, "Missing or invalid 'index' query parameter.").ConfigureAwait(false); return; }

            var result = await _appSettings.RemoveArrayItemAsync(
                fileName, keyPath, index, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        // ── Standard entry handlers ───────────────────────────────────────────

        private async Task PutEntryAsync(HttpContext ctx, string fileName)
        {
            var body = await ReadBodyAsync<EntryPayload>(ctx).ConfigureAwait(false);
            if (body is null) { await BadRequestAsync(ctx, "Invalid request body.").ConfigureAwait(false); return; }
            var result = await _appSettings.UpdateEntryAsync(
                fileName, body.KeyPath, body.JsonValue, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private async Task PutRawAsync(HttpContext ctx, string fileName)
        {
            var body = await ReadBodyAsync<RawPayload>(ctx).ConfigureAwait(false);
            if (body is null) { await BadRequestAsync(ctx, "Invalid request body.").ConfigureAwait(false); return; }
            var result = await _appSettings.SaveRawJsonAsync(
                fileName, body.Content, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private async Task DeleteEntryAsync(HttpContext ctx, string fileName)
        {
            var fullPath = ctx.Request.Path.Value ?? string.Empty;
            var entriesMarker = "/entries/";
            var markerIdx = fullPath.IndexOf(entriesMarker, StringComparison.OrdinalIgnoreCase);
            if (markerIdx < 0) { await BadRequestAsync(ctx, "Missing key path in DELETE request.").ConfigureAwait(false); return; }
            var keyPath = Uri.UnescapeDataString(fullPath[(markerIdx + entriesMarker.Length)..]);
            var result = await _appSettings.DeleteEntryAsync(fileName, keyPath, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        // ── Response helpers ──────────────────────────────────────────────────

        private static async Task RespondAsync<T>(HttpContext ctx, OperationResult<T> result)
        {
            if (result.IsConflict)
            {
                await RespondConflictAsync(ctx, result.Error).ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = result.IsSuccess ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx, result.IsSuccess
                ? (object)new { success = true, data = result.Value }
                : new { success = false, error = result.Error }).ConfigureAwait(false);
        }

        private static async Task RespondAsync(HttpContext ctx, OperationResult result)
        {
            if (result.IsConflict)
            {
                await RespondConflictAsync(ctx, result.Error).ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = result.IsSuccess ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx, result.IsSuccess
                ? (object)new { success = true }
                : new { success = false, error = result.Error }).ConfigureAwait(false);
        }

        /// <summary>
        /// Responds with HTTP 409 Conflict and a <c>Retry-After</c> header.
        /// Used when another writer holds the per-file lock and the current request
        /// could not acquire it within the configured timeout.
        /// </summary>
        private static async Task RespondConflictAsync(HttpContext ctx, string? message)
        {
            ctx.Response.StatusCode = StatusCodes.Status409Conflict;
            ctx.Response.Headers["Retry-After"] =
                ((int)ConfigUIConstants.WriteLockTimeout.TotalSeconds).ToString();
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = false, error = message ?? "The file is locked by another write." })
                .ConfigureAwait(false);
        }

        private static async Task BadRequestAsync(HttpContext ctx, string message)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = false, error = message }).ConfigureAwait(false);
        }

        /// <summary>
        /// Deserialises the request body, or returns <c>null</c> when the body is
        /// absent or cannot be parsed.
        /// </summary>
        /// <remarks>
        /// A parse failure is logged rather than swallowed silently. The
        /// malformed body is still reported to the caller as a bad request —
        /// the log is what makes a client-side bug visible instead of it
        /// looking like an empty body.
        /// </remarks>
        private async Task<T?> ReadBodyAsync<T>(HttpContext ctx)
        {
            try
            {
                return await JsonSerializer.DeserializeAsync<T>(
                    ctx.Request.Body, _readOpts, ctx.RequestAborted).ConfigureAwait(false);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex,
                    "Could not parse the request body as {PayloadType} for {Method} {Path}.",
                    typeof(T).Name, ctx.Request.Method, ctx.Request.Path.Value);
                return default;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Unexpected error reading the request body as {PayloadType} for {Method} {Path}.",
                    typeof(T).Name, ctx.Request.Method, ctx.Request.Path.Value);
                return default;
            }
        }

        private sealed class EntryPayload
        {
            public string KeyPath { get; set; } = string.Empty;
            public string JsonValue { get; set; } = string.Empty;
        }

        private sealed class RawPayload
        {
            public string Content { get; set; } = string.Empty;
        }

        private sealed class BackupPayload { public string? Name { get; set; } }

        private sealed class RestorePayload { public string BackupPath { get; set; } = string.Empty; }
    }
}