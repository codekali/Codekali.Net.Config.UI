using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Middleware;
using Codekali.Net.Config.UI.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using System.Text;
using Codekali.Net.Config.UI.Extensions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace Codekali.Net.Config.UI.Tests;

/// <summary>
/// Tests how the API handler resolves a request path to a route.
///
/// The UI addresses a specific key by putting it in the path, e.g.
/// <c>DELETE /api/files/appsettings.json/entries/Logging%3ALogLevel</c>.
/// The route table keys on the action name, so the handler has to split the
/// action off the front and treat the remainder as the key path.
/// </summary>
public class ApiRoutingTests
{
    private static ConfigUIApiHandler BuildHandler(
        out Mock<IAppSettingsService> appSettings,
        out Mock<IEnvironmentSwapService> envSwap,
        out Mock<IAuditService> audit,
        out Mock<IBackupService> backup,
        ILogger<ConfigUIApiHandler>? logger = null)
    {
        appSettings = new Mock<IAppSettingsService>();
        envSwap = new Mock<IEnvironmentSwapService>();
        audit = new Mock<IAuditService>();
        backup = new Mock<IBackupService>();
        var schema = new Mock<ISchemaValidationService>();
        var assertions = new Mock<IAssertionRunnerService>();

        return new ConfigUIApiHandler(
            appSettings.Object, envSwap.Object, audit.Object, backup.Object,
            schema.Object, assertions.Object,
            logger ?? NullLogger<ConfigUIApiHandler>.Instance);
    }

    private static HttpContext BuildContext(string method, string pathAndQuery)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Request.Path = "/" + pathAndQuery.Split('?')[0].TrimStart('/');
        if (pathAndQuery.Contains('?'))
        {
            var query = pathAndQuery[(pathAndQuery.IndexOf('?') + 1)..];
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                ctx.Request.Query = new QueryCollection(
                    new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
                    {
                        [Uri.UnescapeDataString(kv[0])] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : ""
                    });
            }
        }
        ctx.Response.Body = new MemoryStream();
        return ctx;
    }

    [Theory]
    [InlineData("/config-ui")]
    [InlineData("/config-ui/index.html")]
    [InlineData("/config-ui/api/files")]
    public async Task PolicyGuardsPageAndApi(string path)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(o => o.AddPolicy("AdminOnly", p => p.RequireRole("Admin")));
        using var provider = services.BuildServiceProvider();
        var options = new ConfigUIOptions { AllowedEnvironments = ["*"], AuthorizationPolicy = "AdminOnly" };
        var middleware = new ConfigUIMiddleware(BuildHandler(out _, out _, out _, out _),
            new ConfigUIStaticHandler(options), _ => Task.CompletedTask, options);
        var context = BuildContext("GET", path);
        context.RequestServices = provider;
        await middleware.InvokeAsync(context);
        Assert.Equal(401, context.Response.StatusCode);
    }

    [Fact]
    public async Task RawSave_ValidatesSubmittedContentBeforeWriting()
    {
        var settings = new Mock<IAppSettingsService>();
        settings.Setup(x => x.SaveRawJsonAsync("appsettings.json", "{}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(OperationResult.Success());
        var schema = new Mock<ISchemaValidationService>();
        schema.SetupGet(x => x.IsSchemaConfigured).Returns(true);
        schema.Setup(x => x.ValidateAsync("{}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<SchemaViolation>());
        schema.Setup(x => x.ValidateAsync("[]", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new SchemaViolation { Message = "Object required" } });
        var handler = new EntriesApiHandler(settings.Object, schema.Object, NullLogger.Instance);
        foreach (var (content, status) in new[] { ("[]", 400), ("{}", 200) })
        {
            var ctx = BuildContext("PUT", "files/appsettings.json/raw");
            ctx.Request.Body = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { content }));
            await handler.PutRawAsync(ctx, "appsettings.json");
            Assert.Equal(status, ctx.Response.StatusCode);
        }
        settings.Verify(x => x.SaveRawJsonAsync("appsettings.json", "[]", It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void EnvironmentHelpers_RetainCustomNamesAndIgnoreDuplicates()
    {
        var options = new ConfigUIOptions().AllowEnvironments(AllowedEnvironment.Staging)
            .AllowCustomEnvironment("UAT").AllowCustomEnvironment("uat");
        Assert.Equal(new[] { EnvironmentNames.Staging, "UAT" }, options.AllowedEnvironments);
        Assert.True(ConfigUIMiddlewareHelpers.IsAllowedEnvironment("Uat", options));
        Assert.False(ConfigUIMiddlewareHelpers.IsAllowedEnvironment("Production", options));
    }

    [Fact]
    public async Task Antiforgery_RequiresCookieAndHeader_AlongsideAccessToken()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddAntiforgery(o => o.HeaderName = "X-XSRF-TOKEN");
        services.AddConfigUI(o =>
        {
            o.AllowedEnvironments = ["*"];
            o.EnableAntiforgery = true;
            o.AccessToken = "dev-token";
        });
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<ConfigUIOptions>();
        var handler = BuildHandler(out var settings, out _, out _, out _);
        settings.Setup(s => s.DeleteEntryAsync("appsettings.json", "Key", It.IsAny<CancellationToken>()))
            .ReturnsAsync(OperationResult.Success());
        var middleware = new ConfigUIMiddleware(handler, new ConfigUIStaticHandler(options),
            _ => Task.CompletedTask, options);
        var page = BuildContext("GET", "/config-ui");
        page.RequestServices = provider;
        await middleware.InvokeAsync(page);
        var cookie = page.Response.Headers.SetCookie.Single()!.Split(';')[0];
        var html = Encoding.UTF8.GetString(((MemoryStream)page.Response.Body).ToArray());
        var token = System.Text.RegularExpressions.Regex.Match(html, "CONFIG_UI_CSRF_TOKEN = '([^']+)'").Groups[1].Value;
        Assert.NotEmpty(token);
        Assert.Contains("frame-ancestors 'none'", page.Response.Headers.ContentSecurityPolicy.ToString());
        Assert.Contains("<script nonce=", html);
        Assert.Equal("no-store", page.Response.Headers.CacheControl.ToString());
        Assert.Contains("X-XSRF-TOKEN", html);
        async Task<int> Delete(string? csrf, bool sendCookie = true, bool sendAccess = true)
        {
            var ctx = BuildContext("DELETE", "/config-ui/api/files/appsettings.json/entries/Key");
            ctx.RequestServices = provider;
            if (sendAccess) ctx.Request.Headers["X-Config-Token"] = "dev-token";
            if (sendCookie) ctx.Request.Headers.Cookie = cookie;
            if (csrf != null) ctx.Request.Headers["X-XSRF-TOKEN"] = csrf;
            await middleware.InvokeAsync(ctx);
            return ctx.Response.StatusCode;
        }
        Assert.Equal(401, await Delete(token, sendAccess: false));
        Assert.Equal(403, await Delete(null));
        Assert.Equal(403, await Delete("invalid"));
        Assert.Equal(403, await Delete(token, sendCookie: false));
        Assert.InRange(await Delete(token), 200, 299);
        settings.Verify(s => s.DeleteEntryAsync("appsettings.json", "Key", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Delete_Entry_ByKeyInPath_RoutesToDeleteHandler()
    {
        var handler = BuildHandler(out var appSettings, out _, out _, out _);
        appSettings
            .Setup(s => s.DeleteEntryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(OperationResult.Success());

        var ctx = BuildContext("DELETE", "files/appsettings.json/entries/ToBeDeleted");

        await handler.HandleApiAsync(ctx, "files/appsettings.json/entries/ToBeDeleted", "DELETE");

        // The route must resolve — a 404 means the action was not recognised.
        ctx.Response.StatusCode.Should().NotBe(404);
        appSettings.Verify(
            s => s.DeleteEntryAsync("appsettings.json", "ToBeDeleted", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Delete_Entry_ByNestedKeyInPath_RoutesToDeleteHandler()
    {
        var handler = BuildHandler(out var appSettings, out _, out _, out _);
        appSettings
            .Setup(s => s.DeleteEntryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(OperationResult.Success());

        var ctx = BuildContext("DELETE", "files/appsettings.json/entries/Logging%3ALogLevel");

        await handler.HandleApiAsync(ctx, "files/appsettings.json/entries/Logging%3ALogLevel", "DELETE");

        ctx.Response.StatusCode.Should().NotBe(404);
        appSettings.Verify(
            s => s.DeleteEntryAsync("appsettings.json", "Logging:LogLevel", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Get_Entries_WithoutKey_RoutesToGetHandler()
    {
        var handler = BuildHandler(out var appSettings, out _, out _, out _);
        appSettings
            .Setup(s => s.GetEntriesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(OperationResult<IReadOnlyList<ConfigEntry>>.Success([]));

        var ctx = BuildContext("GET", "files/appsettings.json/entries");

        await handler.HandleApiAsync(ctx, "files/appsettings.json/entries", "GET");

        ctx.Response.StatusCode.Should().NotBe(404);
        appSettings.Verify(
            s => s.GetEntriesAsync("appsettings.json", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ── malformed request body ────────────────────────────────────────────

    [Fact]
    public async Task Post_Entry_WithAMalformedBody_ReturnsBadRequestAndLogsTheParseFailure()
    {
        var logger = new RecordingLogger();
        var handler = BuildHandler(out var appSettings, out _, out _, out _, logger);

        var ctx = BuildContext("POST", "files/appsettings.json/entries");
        ctx.Request.Body = new MemoryStream(
            System.Text.Encoding.UTF8.GetBytes("{ this is not json "));

        await handler.HandleApiAsync(ctx, "files/appsettings.json/entries", "POST");

        // The caller is told the body was invalid...
        ctx.Response.StatusCode.Should().Be(400);

        // ...and nothing was written.
        appSettings.Verify(
            s => s.AddEntryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        // The parse failure is logged, so a client-side bug is visible instead
        // of looking like an empty body.
        logger.Entries.Should().NotBeEmpty();
        logger.Entries.Should().Contain(e => e.Contains("Could not parse the request body"));
    }

    [Fact]
    public async Task Post_Entry_WithAnEmptyBody_ReturnsBadRequest()
    {
        var handler = BuildHandler(out var appSettings, out _, out _, out _);

        var ctx = BuildContext("POST", "files/appsettings.json/entries");
        ctx.Request.Body = new MemoryStream();

        await handler.HandleApiAsync(ctx, "files/appsettings.json/entries", "POST");

        ctx.Response.StatusCode.Should().Be(400);
        appSettings.Verify(
            s => s.AddEntryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>Captures log output so a test can assert on what was logged.</summary>
    private sealed class RecordingLogger : ILogger<ConfigUIApiHandler>
    {
        public List<string> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add(formatter(state, exception));
    }
}
