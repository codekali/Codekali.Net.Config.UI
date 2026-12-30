using System.Text;
using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Middleware;
using Codekali.Net.Config.UI.Models;
using Codekali.Net.Config.UI.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Codekali.Net.Config.UI.Tests;

/// <summary>
/// HTTP-level tests for the R-09 path-traversal rejection.
///
/// The repository layer already asserts that a traversal attempt throws
/// <see cref="ArgumentException"/>, but the mapping of that exception onto an
/// HTTP 400 happens further out, in the API handler. Nothing covered that
/// seam, so a change to the result-to-status mapping could silently turn a
/// security rejection into a 500 without the test suite noticing.
///
/// The traversal is attempted through the <c>?file=</c> query parameter
/// rather than a path segment on purpose: a literal <c>../</c> in a URL path
/// segment is normalised away by the client and the URL parser before the
/// request reaches the handler, so such a test would pass without ever
/// exercising the guard.
/// </summary>
public class PathTraversalHttpTests : IDisposable
{
    private readonly string _configDirectory;

    public PathTraversalHttpTests()
    {
        _configDirectory = Path.Combine(Path.GetTempPath(), "codekali-traversal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_configDirectory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_configDirectory))
                Directory.Delete(_configDirectory, recursive: true);
        }
        catch
        {
            // best effort cleanup
        }
        GC.SuppressFinalize(this);
    }

    private ConfigUIApiHandler BuildHandler()
    {
        var options = new ConfigUIOptions { ConfigDirectory = _configDirectory };
        var repo = new ConfigFileRepository(options, NullLogger<ConfigFileRepository>.Instance);
        var appSettings = new AppSettingsService(
            repo,
            new Mock<IAuditService>().Object,
            options,
            NullLogger<AppSettingsService>.Instance);

        return new ConfigUIApiHandler(
            appSettings,
            new Mock<IEnvironmentSwapService>().Object,
            new Mock<IAuditService>().Object,
            new Mock<IBackupService>().Object,
            new Mock<ISchemaValidationService>().Object,
            new Mock<IAssertionRunnerService>().Object,
            NullLogger<ConfigUIApiHandler>.Instance);
    }

    private static HttpContext BuildContext(string method, string path, string? query = null)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Request.Path = path;
        if (query is not null)
        {
            ctx.Request.QueryString = new QueryString(query);
        }
        ctx.Response.Body = new MemoryStream();
        return ctx;
    }

    [Theory]
    [InlineData("../secrets.json")]
    [InlineData("../../etc/passwd")]
    [InlineData("..\\..\\secrets.json")]
    [InlineData("subdir\\../..\\outside.json")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("/etc/passwd")]
    [InlineData("subdir/../../outside.json")]
    public async Task Validate_WithATraversalFileName_ReturnsBadRequest(string traversal)
    {
        var handler = BuildHandler();

        var ctx = BuildContext("GET", "/validate", "?file=" + Uri.EscapeDataString(traversal));

        await handler.HandleApiAsync(ctx, "validate", "GET");

        ctx.Response.StatusCode.Should().Be(400,
            "a path-traversal attempt must be rejected as a bad request, not surface as a server error");
    }

    [Fact]
    public async Task Validate_WithATraversalFileName_DoesNotLeakTheRejectionReason()
    {
        var handler = BuildHandler();

        var ctx = BuildContext("GET", "/validate", "?file=../secrets.json");

        await handler.HandleApiAsync(ctx, "validate", "GET");

        ctx.Response.StatusCode.Should().Be(400);

        // The response must not echo the resolved path back to the caller.
        var body = Encoding.UTF8.GetString(((MemoryStream)ctx.Response.Body).ToArray());
        body.Should().NotContain(_configDirectory);
    }

    [Fact]
    public async Task Validate_WithALegitimateFileName_IsNotRejected()
    {
        var handler = BuildHandler();
        await File.WriteAllTextAsync(
            Path.Combine(_configDirectory, "appsettings.json"), "{ \"A\": 1 }");

        var ctx = BuildContext("GET", "/validate", "?file=appsettings.json");

        await handler.HandleApiAsync(ctx, "validate", "GET");

        // A legitimate file is not a traversal, so it must not be rejected.
        ctx.Response.StatusCode.Should().Be(200);
    }
}
