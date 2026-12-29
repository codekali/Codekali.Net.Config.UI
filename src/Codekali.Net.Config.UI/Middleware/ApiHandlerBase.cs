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
    internal abstract class ApiHandlerBase(ILogger logger)
    {
        private static readonly JsonSerializerOptions _readOpts = new()
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };

        // ── Response helpers ──────────────────────────────────────────────────

        protected static async Task RespondAsync<T>(HttpContext ctx, OperationResult<T> result)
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

        protected static async Task RespondAsync(HttpContext ctx, OperationResult result)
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
        protected static async Task RespondConflictAsync(HttpContext ctx, string? message)
        {
            ctx.Response.StatusCode = StatusCodes.Status409Conflict;
            ctx.Response.Headers["Retry-After"] =
                ((int)ConfigUIConstants.WriteLockTimeout.TotalSeconds).ToString();
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = false, error = message ?? "The file is locked by another write." })
                .ConfigureAwait(false);
        }

        protected static async Task BadRequestAsync(HttpContext ctx, string message)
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
        protected async Task<T?> ReadBodyAsync<T>(HttpContext ctx)
        {
            try
            {
                return await JsonSerializer.DeserializeAsync<T>(
                    ctx.Request.Body, _readOpts, ctx.RequestAborted).ConfigureAwait(false);
            }
            catch (JsonException ex)
            {
                logger.LogWarning(ex,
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
                logger.LogWarning(ex,
                    "Unexpected error reading the request body as {PayloadType} for {Method} {Path}.",
                    typeof(T).Name, ctx.Request.Method, ctx.Request.Path.Value);
                return default;
            }
        }
    }
}
