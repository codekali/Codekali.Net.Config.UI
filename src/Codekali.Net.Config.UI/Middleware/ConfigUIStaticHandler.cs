using Codekali.Net.Config.UI.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Antiforgery;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Encodings.Web;

namespace Codekali.Net.Config.UI.Middleware
{
    internal sealed class ConfigUIStaticHandler(ConfigUIOptions _options)
    {
        public async Task ServeIndexHtmlAsync(HttpContext ctx)
        {
            var html = ReadEmbeddedResource("index.html");
            if (html is null)
            {
                ctx.Response.StatusCode = 404;
                await ctx.Response.WriteAsync("Config UI assets not found. Ensure the library was built correctly.")
                    .ConfigureAwait(false);
                return;
            }

            var nonce = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
            ctx.Response.Headers.ContentSecurityPolicy =
                $"default-src 'self'; script-src 'self' 'nonce-{nonce}'; script-src-attr 'unsafe-inline'; " +
                "style-src 'self' 'unsafe-inline'; worker-src 'self' blob:; font-src 'self' data:; " +
                "img-src 'self' data: blob:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";
            html = html.Replace("<script>", $"<script nonce=\"{nonce}\">");

            // Inject the path prefix so the JS knows where to call the API
            html = html.Replace("__CONFIG_UI_PATH_PREFIX__", _options.PathPrefix);
            html = html.Replace("__CONFIG_UI_READONLY__", _options.ReadOnly.ToString().ToLower());
            html = html.Replace("__CONFIG_UI_AUDIT_ENABLED__", _options.EnableAuditLogging.ToString().ToLower());
            var tokens = _options.EnableAntiforgery
                ? ctx.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(ctx)
                : null;
            if (tokens is not null && string.IsNullOrEmpty(tokens.HeaderName))
                throw new InvalidOperationException("Config UI requires an antiforgery header name.");
            html = html.Replace("__CONFIG_UI_CSRF_HEADER__", JavaScriptEncoder.Default.Encode(tokens?.HeaderName ?? ""));
            html = html.Replace("__CONFIG_UI_CSRF_TOKEN__", JavaScriptEncoder.Default.Encode(tokens?.RequestToken ?? ""));
            ctx.Response.Headers.CacheControl = "no-store";
            html = html.Replace("__CONFIG_UI_SHOW_RELOAD_WARNING__", _options.ShowReloadWarning.ToString().ToLower());

            html = html.Replace("__CONFIG_UI_ACCESS_TOKEN__", JavaScriptEncoder.Default.Encode(_options.AccessToken ?? ""));
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.WriteAsync(html, ctx.RequestAborted).ConfigureAwait(false);
        }

        public static async Task ServeEmbeddedResourceAsync(HttpContext ctx, string subPath)
        {
            // Binary assets (fonts, images) must be streamed byte-for-byte. Decoding
            // them as UTF-8 text corrupts the payload — a mangled TTF fails to
            // parse in the browser and the glyphs never render.
            if (ConfigUIMiddlewareHelpers.IsBinaryAsset(subPath))
            {
                var bytes = ReadEmbeddedResourceBytes(subPath);
                if (bytes is null) { ctx.Response.StatusCode = 404; return; }
                ctx.Response.ContentType = ConfigUIMiddlewareHelpers.GetContentType(subPath);
                await ctx.Response.Body.WriteAsync(bytes, ctx.RequestAborted).ConfigureAwait(false);
                return;
            }

            var content = ReadEmbeddedResource(subPath);
            if (content is null) { ctx.Response.StatusCode = 404; return; }
            ctx.Response.ContentType = ConfigUIMiddlewareHelpers.GetContentType(subPath);
            await ctx.Response.WriteAsync(content, ctx.RequestAborted).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads an embedded resource as raw bytes, without any text decoding.
        /// </summary>
        public static byte[]? ReadEmbeddedResourceBytes(string subPath)
        {
            var resourceName = ResolveResourceName(subPath);
            if (resourceName is null) return null;

            using var stream = typeof(ConfigUIStaticHandler).Assembly.GetManifestResourceStream(resourceName)!;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        public static string? ReadEmbeddedResource(string subPath)
        {
            var resourceName = ResolveResourceName(subPath);
            if (resourceName is null) return null;

            using var stream = typeof(ConfigUIStaticHandler).Assembly.GetManifestResourceStream(resourceName)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        /// <summary>
        /// Maps a request sub-path to the name of the embedded resource that
        /// serves it, or <c>null</c> when no such resource is embedded.
        /// </summary>
        private static string? ResolveResourceName(string subPath)
        {
            var assembly = typeof(ConfigUIStaticHandler).Assembly;

            // In Release builds the minified variants replace the originals.
            // Resolve them by inserting ".min" before the extension.
            var minPath = ToMinPath(subPath);
            var suffix = (minPath ?? subPath).Replace('/', '.').Replace('\\', '.');

            var resourceName = assembly
                .GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

            // Fall back to unminified if the .min variant was not embedded
            // (e.g. Debug build or minification was skipped).
            if (resourceName is null && minPath is not null)
            {
                suffix = subPath.Replace('/', '.').Replace('\\', '.');
                resourceName = assembly
                    .GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            }

            return resourceName;
        }

        private static string? ToMinPath(string subPath)
        {
            var ext = Path.GetExtension(subPath);
            if (ext is not ".css" and not ".js" and not ".html") return null;
            return subPath[..^ext.Length] + ".min" + ext;
        }
    }
}
