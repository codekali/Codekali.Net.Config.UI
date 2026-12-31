using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Models;
using Codekali.Net.Config.UI.Models.Constants;
using Codekali.Net.Config.UI.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Codekali.Net.Config.UI.Middleware
{
    internal sealed class AuditApiHandler(IAuditService _audit, IAppSettingsService settings,
        ConfigUIOptions options, ILogger logger) : ApiHandlerBase(logger)
    {
        public async Task GetAuditAsync(HttpContext ctx, string fileName)
        {
            // Optional date-range filter — ?from=2026-01-01&to=2026-12-31
            var from = ParseTimestamp(ctx.Request.Query["from"].ToString());
            var to = ParseTimestamp(ctx.Request.Query["to"].ToString());

            var result = from.HasValue || to.HasValue
                ? await _audit.GetEntriesAsync(fileName, from, to, ctx.RequestAborted).ConfigureAwait(false)
                : await _audit.GetEntriesAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);

            if (!result.IsSuccess) { await RespondAsync(ctx, result); return; }
            var data = result.Value!.Select(entry =>
            {
                bool masked = entry.KeyPath == "*" || entry.KeyPath.Split(':').Any(JsonPatchHelper.IsSensitiveKey)
                    || JsonPatchHelper.ContainsSecret(entry.OldValue) || JsonPatchHelper.ContainsSecret(entry.NewValue);
                return new
                {
                    entry.Timestamp, entry.Operation, entry.KeyPath, entry.Environment,
                    OldValue = masked && entry.OldValue != null ? "••••••••" : entry.OldValue,
                    NewValue = masked && entry.NewValue != null ? "••••••••" : entry.NewValue,
                    IsMasked = masked,
                    CanRestore = options.EnableAuditLogging && !options.ReadOnly && CanRestore(entry)
                };
            });
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx, new { success = true, data });
        }

        private static bool CanRestore(AuditEntry entry) =>
            entry.Operation is AuditOperation.Update or AuditOperation.Delete &&
            entry.KeyPath != "*" && !string.IsNullOrWhiteSpace(entry.OldValue) &&
            !entry.KeyPath.Split(':').Any(segment => string.IsNullOrEmpty(segment) || int.TryParse(segment, out _));

        private sealed record RestoreRequest(string KeyPath, DateTimeOffset Timestamp);

        public async Task RestoreAsync(HttpContext ctx, string fileName)
        {
            var request = await ReadBodyAsync<RestoreRequest>(ctx);
            if (request == null || !options.EnableAuditLogging || options.ReadOnly)
            { await BadRequestAsync(ctx, "Restore is unavailable."); return; }

            // Resolve the original server-side. The client never supplies a replacement value.
            var ct = ctx.RequestAborted;
            var history = await _audit.GetEntriesAsync(fileName, ct);
            if (!history.IsSuccess) { await RespondAsync(ctx, history); return; }
            var matches = history.Value!.Where(e => e.KeyPath == request.KeyPath &&
                e.Timestamp == request.Timestamp).Take(2).ToArray();
            if (matches.Length != 1 || !CanRestore(matches[0]))
            { await BadRequestAsync(ctx, "This revision is unavailable. Refresh the audit log."); return; }

            var entry = matches[0];
            var raw = await settings.GetRawJsonAsync(fileName, ct);
            if (!raw.IsSuccess) { await RespondAsync(ctx, raw); return; }
            var root = JsonPatchHelper.ParseObject(raw.Value!);
            if (root == null) { await BadRequestAsync(ctx, "Invalid configuration file."); return; }
            var previous = entry.OldValue!;
            var parent = root;
            foreach (var part in entry.KeyPath.Split(':').SkipLast(1))
            {
                if (!parent.TryGetPropertyValue(part, out var child)) break;
                if (child is not JsonObject section)
                { await BadRequestAsync(ctx, "The parent is no longer a section."); return; }
                parent = section;
            }
            var exists = JsonPatchHelper.TryGetNode(root, entry.KeyPath, out var current);
            if (exists && (current?.ToJsonString() ?? "null") == previous)
            { await BadRequestAsync(ctx, "This value is already current."); return; }

            // Both normal write paths record the change and preserve comments.
            var result = !exists
                ? await settings.AddEntryAsync(fileName, entry.KeyPath, previous, ct)
                : await settings.UpdateEntryAsync(fileName, entry.KeyPath, previous, ct);
            await RespondAsync(ctx, result);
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
    }
}
