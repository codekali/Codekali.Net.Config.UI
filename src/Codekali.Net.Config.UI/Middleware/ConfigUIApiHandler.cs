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
        private readonly EntriesApiHandler _entries;
        private readonly BackupApiHandler _backup;
        private readonly SwapApiHandler _swap;
        private readonly SchemaApiHandler _schema;
        private readonly AuditApiHandler _audit;

        private readonly IReadOnlyDictionary<(string Method, string Action),
            Func<HttpContext, string, Task>> _fileRoutes;

        public ConfigUIApiHandler(
            IAppSettingsService appSettingsService,
            IEnvironmentSwapService environmentSwapService,
            IAuditService auditService,
            IBackupService backupService,
            ISchemaValidationService schemaValidationService,
            IAssertionRunnerService assertionRunnerService,
            ILogger<ConfigUIApiHandler> logger,
            ConfigUIOptions? options = null)
        {
            _entries = new EntriesApiHandler(appSettingsService, schemaValidationService, logger);
            _backup = new BackupApiHandler(backupService, logger);
            _swap = new SwapApiHandler(environmentSwapService, logger);
            _schema = new SchemaApiHandler(appSettingsService, schemaValidationService, assertionRunnerService, logger);
            _audit = new AuditApiHandler(auditService, appSettingsService, options ?? new ConfigUIOptions(), logger);

            _fileRoutes = new Dictionary<(string, string), Func<HttpContext, string, Task>>()
            {
                [("GET", "entries")] = _entries.GetEntriesAsync,
                [("GET", "raw")] = _entries.GetRawAsync,
                [("GET", "backups")] = _backup.GetBackupsAsync,
                [("GET", "value")] = _entries.GetValueAsync,
                [("POST", "entries")] = _entries.PostEntryAsync,
                [("POST", "backup")] = _backup.PostBackupAsync,
                [("POST", "array-append")] = _entries.PostArrayAppendAsync,   // ← new
                [("PUT", "entries")] = _entries.PutEntryAsync,
                [("PUT", "raw")] = _entries.PutRawAsync,
                [("DELETE", "entries")] = _entries.DeleteEntryAsync,
                [("DELETE", "array-item")] = _entries.DeleteArrayItemAsync,   // ← new
                [("GET", "audit")] = _audit.GetAuditAsync,
                [("POST", "audit/restore")] = _audit.RestoreAsync,
                [("GET", "backups/diff")] = _backup.GetBackupDiffAsync,
                [("DELETE", "backup")] = _backup.DeleteBackupAsync,
                [("POST", "backup/suggest")] = _backup.GetBackupSuggestAsync,
                [("POST", "backup/restore")] = _backup.PostBackupRestoreAsync,
            };
        }

        public async Task HandleApiAsync(HttpContext ctx, string apiPath, string method)
        {
            if (apiPath.Equals("hot-reload-status", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await _entries.HandleHotReloadStatusAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("files", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await _entries.HandleGetFilesAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("swap", StringComparison.OrdinalIgnoreCase) && method == "POST")
            { await _swap.HandleSwapAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("diff", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await _swap.HandleDiffAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("conflicts", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await _swap.HandleConflictsAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("validate", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await _schema.HandleValidateAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("assertions/run", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await _schema.HandleAssertionsRunAsync(ctx).ConfigureAwait(false); return; }

            if (apiPath.Equals("schema", StringComparison.OrdinalIgnoreCase) && method == "GET")
            { await _schema.HandleGetSchemaAsync(ctx).ConfigureAwait(false); return; }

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
    }
}
