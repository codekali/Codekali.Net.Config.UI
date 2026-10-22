using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Middleware;
using Codekali.Net.Config.UI.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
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
        out Mock<IBackupService> backup)
    {
        appSettings = new Mock<IAppSettingsService>();
        envSwap = new Mock<IEnvironmentSwapService>();
        audit = new Mock<IAuditService>();
        backup = new Mock<IBackupService>();
        var schema = new Mock<ISchemaValidationService>();
        var assertions = new Mock<IAssertionRunnerService>();

        return new ConfigUIApiHandler(
            appSettings.Object, envSwap.Object, audit.Object, backup.Object,
            schema.Object, assertions.Object);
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
}
