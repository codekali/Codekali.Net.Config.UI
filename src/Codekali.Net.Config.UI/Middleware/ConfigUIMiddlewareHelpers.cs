using Codekali.Net.Config.UI.Models;
using Microsoft.AspNetCore.Http;
using System.Text.Json;

namespace Codekali.Net.Config.UI.Middleware
{
    internal static class ConfigUIMiddlewareHelpers
    {
        private static readonly JsonSerializerOptions _jsonOpts = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };

        public static bool IsAllowedEnvironment(string? environmentName, ConfigUIOptions options)
        {
            if (options.AllowedEnvironments.Contains("*")) return true;
            return environmentName is not null &&
                   options.AllowedEnvironments.Contains(environmentName, StringComparer.OrdinalIgnoreCase);
        }

        public static bool IsAuthorised(HttpRequest request, ConfigUIOptions options)
        {
            if (string.IsNullOrWhiteSpace(options.AccessToken)) return true;

            var headerToken = request.Headers["X-Config-Token"].ToString();
            return headerToken == options.AccessToken;
        }

        public static bool IsMutationRequest(string method) =>
            method is "POST" or "PUT" or "DELETE" or "PATCH";

        /// <summary>
        /// Returns true when the request's remote IP address is permitted by the
        /// <see cref="ConfigUIOptions.AllowedHosts"/> allow-list.
        /// When no allow-list is configured, every address is permitted.
        /// </summary>
        /// <param name="request">The incoming request.</param>
        /// <param name="options">The Config UI options.</param>
        public static bool IsAllowedHost(HttpRequest request, ConfigUIOptions options)
        {
            var allowList = options.AllowedHosts;
            if (allowList is null || allowList.Count == 0) return true;

            var remoteIp = request.HttpContext.Connection.RemoteIpAddress;
            if (remoteIp is null) return false;

            // A proxied request may carry the original client address.
            var forwarded = request.Headers["X-Forwarded-For"].ToString();
            if (!string.IsNullOrWhiteSpace(forwarded))
            {
                var first = forwarded.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                    .FirstOrDefault()?.Trim();
                if (!string.IsNullOrWhiteSpace(first) &&
                    System.Net.IPAddress.TryParse(first, out var forwardedIp))
                {
                    remoteIp = forwardedIp;
                }
            }

            foreach (var entry in allowList)
            {
                if (string.IsNullOrWhiteSpace(entry)) continue;
                var candidate = entry.Trim();

                // CIDR notation, e.g. "192.168.1.0/24".
                if (candidate.Contains('/'))
                {
                    var parts = candidate.Split('/');
                    if (parts.Length == 2 &&
                        System.Net.IPAddress.TryParse(parts[0], out var network) &&
                        int.TryParse(parts[1], out var prefixLength) &&
                        IsInCidr(remoteIp, network, prefixLength))
                    {
                        return true;
                    }
                    continue;
                }

                if (System.Net.IPAddress.TryParse(candidate, out var allowed) &&
                    allowed.Equals(remoteIp))
                {
                    return true;
                }

                // Host name, e.g. "localhost".
                if (string.Equals(candidate, remoteIp.ToString(), StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Returns true when <paramref name="ip"/> falls inside the network described by
        /// <paramref name="network"/> and <paramref name="prefixLength"/>.
        /// </summary>
        private static bool IsInCidr(System.Net.IPAddress ip, System.Net.IPAddress network, int prefixLength)
        {
            if (ip.AddressFamily != network.AddressFamily) return false;
            if (prefixLength < 0 || prefixLength > network.GetAddressBytes().Length * 8) return false;

            var ipBytes = ip.GetAddressBytes();
            var netBytes = network.GetAddressBytes();
            var fullBytes = prefixLength / 8;
            var remainingBits = prefixLength % 8;

            for (var i = 0; i < fullBytes; i++)
                if (ipBytes[i] != netBytes[i]) return false;

            if (remainingBits == 0) return true;

            var mask = (byte)(0xFF << (8 - remainingBits));
            return (ipBytes[fullBytes] & mask) == (netBytes[fullBytes] & mask);
        }

        public static async Task WriteJsonAsync(HttpContext ctx, object value)
        {
            ctx.Response.ContentType = "application/json; charset=utf-8";
            await ctx.Response.WriteAsync(JsonSerializer.Serialize(value, _jsonOpts), ctx.RequestAborted)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// Returns true when <paramref name="subPath"/> identifies a static asset
        /// that must be served without authentication.
        /// </summary>
        public static bool IsStaticAsset(string subPath)
        {
            if (subPath.StartsWith("static/", StringComparison.OrdinalIgnoreCase))
                return true;

            var ext = Path.GetExtension(subPath).ToLowerInvariant();
            return ext is ".css" or ".js" or ".html" or ".map" or ".ico" or ".png" or ".svg"
                or ".ttf" or ".woff" or ".woff2";
        }

        /// <summary>
        /// Returns true when the asset must be streamed as raw bytes rather than
        /// decoded as text. Fonts and images are binary; decoding them as UTF-8
        /// corrupts the payload and the browser fails to parse it.
        /// </summary>
        public static bool IsBinaryAsset(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return ext is ".ttf" or ".otf" or ".woff" or ".woff2" or ".eot"
                or ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".ico";
        }

        public static string GetContentType(string path)
        {
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".html" => "text/html; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                ".js" => "application/javascript; charset=utf-8",
                ".map" => "application/json; charset=utf-8",
                ".ico" => "image/x-icon",
                ".png" => "image/png",
                ".svg" => "image/svg+xml",
                ".ttf" => "font/ttf",
                ".woff" => "font/woff",
                ".woff2" => "font/woff2",
                _ => "text/plain; charset=utf-8"
            };
        }
    }
}