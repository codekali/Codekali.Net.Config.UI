using Codekali.Net.Config.UI.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Codekali.Net.Config.UI.Middleware;

/// <summary>
/// ASP.NET Core middleware that serves the Config UI browser panel and a lightweight
/// JSON API consumed by that panel. All business logic is delegated to injected services —
/// this class is intentionally thin (routing + serialisation only).
/// </summary>
internal sealed class ConfigUIMiddleware(
    ConfigUIApiHandler configUIApiHandler,
    ConfigUIStaticHandler configUIStaticHandler,
    RequestDelegate next,
    ConfigUIOptions options)
{
    /// <summary>Invokes the middleware for each HTTP request.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;

        // Pass through requests that are not under our path prefix.
        if (!path.StartsWith(options.PathPrefix, StringComparison.OrdinalIgnoreCase)
            || (path.Length > options.PathPrefix.Length && !options.PathPrefix.EndsWith('/')
                && path[options.PathPrefix.Length] != '/'))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var subPath = path[options.PathPrefix.Length..].TrimStart('/');

        // ── Static assets: served BEFORE any auth or environment checks ────
        //
        // CSS, JS, and icon files contain no sensitive data and must be
        // delivered to the browser so that the login / token-entry page can
        // render correctly. Blocking them behind the token guard produces a
        // broken blank page because the browser receives 401 for every asset.
        //
        // A static asset is identified by its subPath starting with "static/"
        // OR by its file extension (.css / .js / .ico / .png / .svg).
        // The HTML shell (/config-ui or /config-ui/) is intentionally excluded
        // here so that it remains behind the environment + token guards.
        if (!subPath.StartsWith("api/", StringComparison.OrdinalIgnoreCase)
            && !subPath.Equals("index.html", StringComparison.OrdinalIgnoreCase)
            && ConfigUIMiddlewareHelpers.IsStaticAsset(subPath))
        {
            await ConfigUIStaticHandler.ServeEmbeddedResourceAsync(context, subPath)
                .ConfigureAwait(false);
            return;
        }

        // ── Environment guard ──────────────────────────────────────────────
        var env = context.RequestServices.GetService<IHostEnvironment>();
        if (!ConfigUIMiddlewareHelpers.IsAllowedEnvironment(env?.EnvironmentName, options))
        {
            context.Response.StatusCode = 404;
            return;
        }

        // ── IP allow-list guard ────────────────────────────────────────────
        // Applied after the environment gate so that a disallowed environment
        // still returns a bare 404 without leaking any detail.
        if (!ConfigUIMiddlewareHelpers.IsAllowedHost(context.Request, options))
        {
            context.Response.StatusCode = 404;
            return;
        }

        // ── Authorization policy guard ─────────────────────────────────────────
        if (!string.IsNullOrWhiteSpace(options.AuthorizationPolicy))
        {
            var authService = context.RequestServices.GetService<IAuthorizationService>();
            if (authService is null)
            {
                context.Response.StatusCode = 500;
                await context.Response.WriteAsync(
                    "AuthorizationPolicy is configured but IAuthorizationService is not registered. " +
                    "Call builder.Services.AddAuthorization() in Program.cs.",
                    context.RequestAborted).ConfigureAwait(false);
                return;
            }

            var authResult = await authService
                .AuthorizeAsync(context.User, options.AuthorizationPolicy)
                .ConfigureAwait(false);

            if (!authResult.Succeeded)
            {
                context.Response.StatusCode = 401;
                await context.Response.WriteAsync(
                    $"Unauthorized — authorization policy '{options.AuthorizationPolicy}' was not satisfied.",
                    context.RequestAborted).ConfigureAwait(false);
                return;
            }
        }

        // ── Serve index shell before token check ──
        // The page supplies the API token after any configured policy succeeds.
        // All API calls it makes will still be authenticated via X-Config-Token header.
        if (string.IsNullOrEmpty(subPath) || subPath.Equals("index.html", StringComparison.OrdinalIgnoreCase))
        {
            await configUIStaticHandler.ServeIndexHtmlAsync(context).ConfigureAwait(false);
            return;
        }

        // ── Token guard ────────────────────────────────────────────────────
        //
        // Only active when options.AccessToken is non-empty.
        // A plain AddConfigUI() with no token configured skips this entirely.
        if (!ConfigUIMiddlewareHelpers.IsAuthorised(context.Request, options))
        {
            context.Response.StatusCode = 401;
            await context.Response.WriteAsync(
                "Unauthorized — supply the correct access token via the " +
                "X-Config-Token request header.",
                context.RequestAborted).ConfigureAwait(false);
            return;
        }

        // ── Read-only guard for mutations ──────────────────────────────────
        if (options.ReadOnly && ConfigUIMiddlewareHelpers.IsMutationRequest(context.Request.Method))
        {
            context.Response.StatusCode = 403;
            await ConfigUIMiddlewareHelpers.WriteJsonAsync(context,
                new { error = "Config UI is in read-only mode." }).ConfigureAwait(false);
            return;
        }

        // ── Route ──────────────────────────────────────────────────────────
        await RouteAsync(context, subPath).ConfigureAwait(false);
    }

    // ── Routing ─────────────────────────────────────────────────────────────

    private async Task RouteAsync(HttpContext ctx, string subPath)
    {
        var method = ctx.Request.Method.ToUpperInvariant();

        // ── API routes (/config-ui/api/*) ──
        if (subPath.StartsWith("api/", StringComparison.OrdinalIgnoreCase))
        {
            if (options.EnableAntiforgery && ConfigUIMiddlewareHelpers.IsMutationRequest(method))
            {
                var antiforgery = ctx.RequestServices.GetRequiredService<IAntiforgery>();
                var header = ctx.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<AntiforgeryOptions>>().Value.HeaderName;
                if (string.IsNullOrEmpty(header) || !ctx.Request.Headers.ContainsKey(header)
                    || !await antiforgery.IsRequestValidAsync(ctx).ConfigureAwait(false))
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await ConfigUIMiddlewareHelpers.WriteJsonAsync(ctx,
                        new { error = "Invalid antiforgery token. Reload the page and retry." }).ConfigureAwait(false);
                    return;
                }
            }

            await configUIApiHandler.HandleApiAsync(ctx, subPath[4..], method)
                .ConfigureAwait(false);
            return;
        }

        // ── Fallback: serve the SPA shell (index.html) ──
        await configUIStaticHandler.ServeIndexHtmlAsync(ctx).ConfigureAwait(false);
    }
}