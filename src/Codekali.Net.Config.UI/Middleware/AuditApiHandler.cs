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
    internal sealed class AuditApiHandler(IAuditService _audit, ILogger logger) : ApiHandlerBase(logger)
    {
        public async Task GetAuditAsync(HttpContext ctx, string fileName)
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
    }
}
