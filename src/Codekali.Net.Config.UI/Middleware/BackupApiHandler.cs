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
    internal sealed class BackupApiHandler(IBackupService _backup, ILogger logger) : ApiHandlerBase(logger)
    {
        public async Task GetBackupDiffAsync(HttpContext ctx, string fileName)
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

        public async Task DeleteBackupAsync(HttpContext ctx, string fileName)
        {
            var backupPath = Uri.UnescapeDataString(ctx.Request.Query["path"].ToString());
            if (string.IsNullOrWhiteSpace(backupPath))
            { await BadRequestAsync(ctx, "Missing 'path' query param.").ConfigureAwait(false); return; }
            var result = await _backup.DeleteBackupAsync(backupPath, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        public async Task GetBackupSuggestAsync(HttpContext ctx, string fileName)
        {
            var suggestion = await _backup.GetNextSuggestedNameAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);
            ctx.Response.StatusCode = 200;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                new { success = true, data = suggestion }).ConfigureAwait(false);
        }
        public async Task PostBackupRestoreAsync(HttpContext ctx, string fileName)
        {
            var body = await ReadBodyAsync<RestorePayload>(ctx).ConfigureAwait(false);
            if (body is null || string.IsNullOrWhiteSpace(body.BackupPath))
            { await BadRequestAsync(ctx, "Missing 'backupPath' in request body.").ConfigureAwait(false); return; }
            var result = await _backup.RestoreBackupAsync(body.BackupPath, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        public async Task GetBackupsAsync(HttpContext ctx, string fileName)
        {
            var result = await _backup.ListBackupsAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        public async Task PostBackupAsync(HttpContext ctx, string fileName)
        {
            var body = await ReadBodyAsync<BackupPayload>(ctx).ConfigureAwait(false);

            OperationResult<string> result;
            if (!string.IsNullOrWhiteSpace(body?.Name))
                result = await _backup.CreateNamedBackupAsync(fileName, body.Name, ctx.RequestAborted).ConfigureAwait(false);
            else
                result = await _backup.CreateBackupAsync(fileName, ctx.RequestAborted).ConfigureAwait(false);

            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        private sealed class BackupPayload { public string? Name { get; set; } }

        private sealed class RestorePayload { public string BackupPath { get; set; } = string.Empty; }
    }
}
