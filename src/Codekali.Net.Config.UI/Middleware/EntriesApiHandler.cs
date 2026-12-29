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
    internal sealed class EntriesApiHandler(IAppSettingsService _appSettings, ISchemaValidationService schema, ILogger logger) : ApiHandlerBase(logger)
    {
        public async Task HandleGetFilesAsync(HttpContext ctx)
        {
            var result = await _appSettings.GetAllFilesAsync(ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        public async Task HandleHotReloadStatusAsync(HttpContext ctx)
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

        public async Task GetEntriesAsync(HttpContext ctx, string fileName)
        {
            var result = await _appSettings.GetEntriesAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        public async Task GetRawAsync(HttpContext ctx, string fileName)
        {
            var result = await _appSettings.GetRawJsonAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        public async Task GetValueAsync(HttpContext ctx, string fileName)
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

        public async Task PostEntryAsync(HttpContext ctx, string fileName)
        {
            var body = await ReadBodyAsync<EntryPayload>(ctx).ConfigureAwait(false);
            if (body is null) { await BadRequestAsync(ctx, "Invalid request body.").ConfigureAwait(false); return; }
            var result = await _appSettings.AddEntryAsync(
                fileName, body.KeyPath, body.JsonValue, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        public async Task PostArrayAppendAsync(HttpContext ctx, string fileName)
        {
            var body = await ReadBodyAsync<EntryPayload>(ctx).ConfigureAwait(false);
            if (body is null) { await BadRequestAsync(ctx, "Invalid request body.").ConfigureAwait(false); return; }
            var result = await _appSettings.AppendArrayItemAsync(
                fileName, body.KeyPath, body.JsonValue, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        public async Task DeleteArrayItemAsync(HttpContext ctx, string fileName)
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

        public async Task PutEntryAsync(HttpContext ctx, string fileName)
        {
            var body = await ReadBodyAsync<EntryPayload>(ctx).ConfigureAwait(false);
            if (body is null) { await BadRequestAsync(ctx, "Invalid request body.").ConfigureAwait(false); return; }
            var result = await _appSettings.UpdateEntryAsync(
                fileName, body.KeyPath, body.JsonValue, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        public async Task PutRawAsync(HttpContext ctx, string fileName)
        {
            var body = await ReadBodyAsync<RawPayload>(ctx).ConfigureAwait(false);
            if (body is null) { await BadRequestAsync(ctx, "Invalid request body.").ConfigureAwait(false); return; }
            if (schema.IsSchemaConfigured)
            {
                var violations = await schema.ValidateAsync(body.Content, ctx.RequestAborted).ConfigureAwait(false);
                var error = violations.FirstOrDefault(v => v.Severity == "error");
                if (error is not null)
                {
                    await BadRequestAsync(ctx, $"Schema validation failed at {error.KeyPath}: {error.Message}").ConfigureAwait(false);
                    return;
                }
            }
            var result = await _appSettings.SaveRawJsonAsync(
                fileName, body.Content, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        public async Task DeleteEntryAsync(HttpContext ctx, string fileName)
        {
            var fullPath = ctx.Request.Path.Value ?? string.Empty;
            var entriesMarker = "/entries/";
            var markerIdx = fullPath.IndexOf(entriesMarker, StringComparison.OrdinalIgnoreCase);
            if (markerIdx < 0) { await BadRequestAsync(ctx, "Missing key path in DELETE request.").ConfigureAwait(false); return; }
            var keyPath = Uri.UnescapeDataString(fullPath[(markerIdx + entriesMarker.Length)..]);
            var result = await _appSettings.DeleteEntryAsync(fileName, keyPath, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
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
    }
}
