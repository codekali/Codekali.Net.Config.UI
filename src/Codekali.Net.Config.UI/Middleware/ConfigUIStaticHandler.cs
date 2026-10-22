using Codekali.Net.Config.UI.Models;
using Microsoft.AspNetCore.Http;
using System.Text;

namespace Codekali.Net.Config.UI.Middleware
{
    internal sealed class ConfigUIStaticHandler(ConfigUIOptions _options)
    {
        public async Task ServeIndexHtmlAsync(HttpContext ctx)
        {
            var html = ReadEmbeddedResource("Index.html");
            if (html is null)
            {
                ctx.Response.StatusCode = 404;
                await ctx.Response.WriteAsync("Config UI assets not found. Ensure the library was built correctly.")
                    .ConfigureAwait(false);
                return;
            }

            // Inject the path prefix so the JS knows where to call the API
            html = html.Replace("__CONFIG_UI_PATH_PREFIX__", _options.PathPrefix);
            html = html.Replace("__CONFIG_UI_READONLY__", _options.ReadOnly.ToString().ToLower());
            html = html.Replace("__CONFIG_UI_AUDIT_ENABLED__", _options.EnableAuditLogging.ToString().ToLower());
            html = html.Replace("__CONFIG_UI_ACCESS_TOKEN__", _options.AccessToken ?? string.Empty);
            html = html.Replace("__CONFIG_UI_SHOW_RELOAD_WARNING__", _options.ShowReloadWarning.ToString().ToLower());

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

            // In Release builds the minified variants are embedded alongside the
            // originals. Prefer them by inserting ".min" before the extension.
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
            if (ext is not ".css" and not ".js") return null;
            return subPath[..^ext.Length] + ".min" + ext;
        }
    }
}
