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
    internal sealed class SchemaApiHandler(IAppSettingsService _appSettings, ISchemaValidationService _schemaValidation, IAssertionRunnerService _assertionRunner, ILogger logger) : ApiHandlerBase(logger)
    {
        public async Task HandleValidateAsync(HttpContext ctx)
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

        public async Task HandleGetSchemaAsync(HttpContext ctx)
        {
            var json = await _schemaValidation.GetSchemaJsonAsync(ctx.RequestAborted).ConfigureAwait(false);
            ctx.Response.StatusCode = 200;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = true, data = json }).ConfigureAwait(false);
        }

        public async Task HandleAssertionsRunAsync(HttpContext ctx)
        {
            var results = await _assertionRunner.RunAllAsync(ctx.RequestAborted).ConfigureAwait(false);
            ctx.Response.StatusCode = 200;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = true, data = results, hasTests = _assertionRunner.HasTests })
                .ConfigureAwait(false);
        }
    }
}
