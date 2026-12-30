using FluentAssertions;
using Microsoft.Playwright;
using Xunit;

namespace Codekali.Net.Config.UI.UITests;

/// <summary>
/// Verifies that the Monaco Editor is served from the package's own embedded
/// resources rather than from a CDN.
///
/// The editor is bundled under <c>UI/wwwroot/vs/</c> and served from the app's
/// path prefix. These tests assert three things:
///   1. the loader and core bundle are reachable under the app's path prefix;
///   2. the page makes no request to an external host for the editor;
///   3. the editor actually initialises and mounts (the JSON worker resolves).
/// </summary>
[Collection("ConfigUI")]
public sealed class MonacoBundleTests(ConfigUITestFixture fixture)
{
    /// <summary>External hosts the editor must never be fetched from.</summary>
    private static readonly string[] ForbiddenHosts =
    {
        "cdn.jsdelivr.net",
        "unpkg.com",
        "cdnjs.cloudflare.com",
        "cdn.tailwindcss.com",
        "code.jquery.com"
    };

    [Fact]
    public async Task Monaco_Assets_Are_Served_From_The_App_PathPrefix()
    {
        var page = await fixture.NewPageAsync();

        foreach (var asset in new[]
                 {
                     "vs/loader.js",
                     "vs/editor/editor.main.js",
                     "vs/editor/editor.main.css",
                     "vs/base/worker/workerMain.js",
                     "vs/language/json/jsonWorker.js"
                 })
        {
            var response = await page.APIRequest.GetAsync($"{fixture.ConfigUIPath}/{asset}");
            response.Status.Should().Be(200, $"because '{asset}' is bundled in the package");
        }
    }

    [Fact]
    public async Task Monaco_Editor_Initialises_From_The_Bundled_Copy()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);

        // The sidebar lists environment-specific files; pick whichever one the
        // sample app actually exposes.
        await ui.FileItems.First.ClickAsync();
        await ui.TreeView.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        await ui.RawToggle.ClickAsync();
        await ui.RawView.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        // The editor boots asynchronously: the core bundle loads, then the JSON
        // language worker spins up. Give it room to finish mounting.
        await page.WaitForFunctionAsync(
            "() => typeof _monacoInstance !== 'undefined' && !!_monacoInstance && _monacoInstance.getValue().length > 0",
            null,
            new PageWaitForFunctionOptions { Timeout = 20000 });

        var status = await ui.MonacoStatus.InnerTextAsync();
        status.Should().Contain("Monaco");

        // The editor must hold the file's actual content, not an empty buffer.
        var content = await ui.GetMonacoContentAsync();
        content.Should().Contain("Logging");
    }

    [Fact]
    public async Task Page_Makes_No_External_Request_For_The_Editor()
    {
        var page = await fixture.NewPageAsync();

        var externalHosts = new List<string>();
        page.RequestFinished += (_, request) =>
        {
            var url = request.Url;
            if (url.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://localhost", StringComparison.OrdinalIgnoreCase))
                return;

            if (ForbiddenHosts.Any(h => url.Contains(h, StringComparison.OrdinalIgnoreCase)))
                externalHosts.Add(url);
        };

        await page.ReloadAsync();
        await page.WaitForSelectorAsync("#file-list .file-item", new PageWaitForSelectorOptions
        {
            Timeout = 15000
        });

        externalHosts.Should().BeEmpty(
            "the Monaco Editor is bundled in the package and must not be fetched from a CDN");
    }
}
