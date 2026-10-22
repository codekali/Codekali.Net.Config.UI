using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Middleware;
using Codekali.Net.Config.UI.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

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
