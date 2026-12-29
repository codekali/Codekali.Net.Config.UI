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
    internal sealed class SwapApiHandler(IEnvironmentSwapService _envSwap, ILogger logger) : ApiHandlerBase(logger)
    {
        public async Task HandleSwapAsync(HttpContext ctx)
        {
            var request = await ReadBodyAsync<SwapRequest>(ctx).ConfigureAwait(false);
            if (request is null) { await BadRequestAsync(ctx, "Invalid swap request body.").ConfigureAwait(false); return; }
            var result = await _envSwap.ExecuteSwapAsync(request, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        public async Task HandleDiffAsync(HttpContext ctx)
        {
            var source = ctx.Request.Query["source"].ToString();
            var target = ctx.Request.Query["target"].ToString();
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
            { await BadRequestAsync(ctx, "Both 'source' and 'target' query params are required.").ConfigureAwait(false); return; }
            var result = await _envSwap.CompareFilesAsync(source, target, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }

        public async Task HandleConflictsAsync(HttpContext ctx)
        {
            var target = ctx.Request.Query["target"].ToString();
            var keys = ctx.Request.Query["keys"].ToString()
                .Split(',', StringSplitOptions.RemoveEmptyEntries);
            var result = await _envSwap.FindConflictsAsync(target, keys, ctx.RequestAborted).ConfigureAwait(false);
            await RespondAsync(ctx, result).ConfigureAwait(false);
        }
    }
}
