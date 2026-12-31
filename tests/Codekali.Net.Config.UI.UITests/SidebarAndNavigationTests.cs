using FluentAssertions;
using Microsoft.Playwright;
using Xunit;

namespace Codekali.Net.Config.UI.UITests;

[Collection("ConfigUI")]
public sealed class SidebarAndNavigationTests(ConfigUITestFixture fixture)
{
    [Fact]
    public async Task KeyboardTree_UpdatesBreadcrumbAndRestoresParentFocus()
    {
        var page = await fixture.NewPageAsync();
        await new ConfigUIPage(page).SelectFileAsync("appsettings.json");
        var parent = page.Locator("[role=treeitem][data-path='Logging']");
        await parent.FocusAsync();
        await page.Keyboard.PressAsync("ArrowRight");
        await page.Keyboard.PressAsync("ArrowRight");
        await page.Locator("[data-path='Logging:LogLevel']:focus").WaitForAsync();
        await page.Locator("#key-path button").First.ClickAsync();
        (await parent.EvaluateAsync<bool>("el => el === document.activeElement")).Should().BeTrue();
        await page.Keyboard.PressAsync("ArrowLeft");
        (await parent.GetAttributeAsync("aria-expanded")).Should().Be("false");
    }

    [Fact]
    public async Task ThemeAndMode_SurviveReload()
    {
        var page = await fixture.NewPageAsync();
        await new ConfigUIPage(page).SelectFileAsync("appsettings.json");
        await page.Locator("[aria-label='Toggle theme']").ClickAsync();
        await page.Locator("#toggle-raw").ClickAsync();
        await page.ReloadAsync();
        await page.Locator("#file-list .file-item").First.ClickAsync();
        await page.Locator("#raw-view").WaitForAsync();
        (await page.Locator("html").GetAttributeAsync("data-theme")).Should().Be("light");
    }

    [Fact]
    public async Task ValidationHintsAndCopyError_AppearInTree()
    {
        var page = await fixture.NewPageAsync();
        await page.RouteAsync("**/validate?*", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = """{"success":true,"data":[{"keyPath":"AllowedHosts","message":"Check host","keyword":"type","severity":"error"}]}"""
        }));
        await new ConfigUIPage(page).SelectFileAsync("appsettings.json");
        await page.Locator(".tree-row[title='Check host']").WaitForAsync();
        await page.EvaluateAsync("() => toast('Save failed', 'error')");
        await page.Locator(".toast.error[role=alert] button").ClickAsync();
        await page.Locator(".toast.error[role=alert] button").Filter(new() { HasTextRegex = new("Copied|Press Ctrl") }).WaitForAsync();
    }

    [Fact]
    public async Task Sidebar_ShowsAllThreeSeededFiles()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);

        IReadOnlyList<ILocator> items = await ui.FileItems.AllAsync();
        // Exactly 3 seeded files — no stale .bak files (fixture resets before each test)
        items.Should().HaveCount(3);

        string[] texts = await Task.WhenAll(items.Select(i => i.InnerTextAsync()));
        var allText = string.Join(" ", texts);
        allText.Should().Contain("appsettings.json");
        allText.Should().Contain("appsettings.Development.json");
        allText.Should().Contain("appsettings.Production.json");
    }

    [Fact]
    public async Task Sidebar_EnvironmentPills_CorrectLabels()
    {
        var page = await fixture.NewPageAsync();

        var basePill = page.Locator(".file-env-pill.base");
        await basePill.WaitForAsync();
        (await basePill.InnerTextAsync()).Should().ContainAny("Base", "base");

        var devPill = page.Locator(".file-env-pill.dev");
        (await devPill.InnerTextAsync()).Length.Should().BeGreaterThan(0);

        var prodPill = page.Locator(".file-env-pill.prod");
        (await prodPill.InnerTextAsync()).Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task NoFileState_ShownOnInitialLoad()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);

        await ui.NoFileState.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        (await ui.NoFileTitle.InnerTextAsync()).Should().Be("No file selected");

        await ui.ToolbarRow1.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden });
        await ui.ToolbarRow2.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden });
    }

    [Fact]
    public async Task SelectingFile_ShowsToolbarAndHidesNoFileState()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);

        await ui.SelectFileAsync("appsettings.json");

        await ui.NoFileState.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden });
        await ui.ToolbarRow1.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await ui.ToolbarRow2.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        var title = await ui.ToolbarTitle.InnerTextAsync();
        title.Should().Contain("appsettings.json");
    }

    [Fact]
    public async Task SelectingFile_MarksItActiveInSidebar()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);

        await ui.SelectFileAsync("appsettings.Development.json");

        var active = await ui.ActiveFileItem.InnerTextAsync();
        active.Should().Contain("appsettings.Development.json");
    }

    [Fact]
    public async Task Guide_ShortcutsUseCloseOnlyDialog()
    {
        var page = await fixture.NewPageAsync();
        await page.Locator("#nav-guide").ClickAsync();
        await page.Locator("#tab-shortcuts").ClickAsync();
        await page.Locator("#shortcut-table").WaitForAsync();
        await page.Keyboard.PressAsync("?");
        var dialog = page.Locator("#shortcut-help");
        await dialog.WaitForAsync();
        (await dialog.Locator("button").CountAsync()).Should().Be(1);
        await page.Keyboard.PressAsync("Escape");
        (await dialog.IsVisibleAsync()).Should().BeFalse();
    }

    [Theory]
    [InlineData("swap", "#view-swap")]
    [InlineData("diff", "#view-diff")]
    [InlineData("guide", "#view-guide")]
    [InlineData("tests", "#view-tests")]
    public async Task NavItems_SwitchView(string navId, string panelSelector)
    {
        var page = await fixture.NewPageAsync();

        if (navId == "swap") await page.Locator("#nav-diff").ClickAsync();
        await page.Locator($"#nav-{navId}").ClickAsync();

        await page.Locator(panelSelector).WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        await page.Locator("#view-editor").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Hidden
        });

        var classes = await page.Locator($"#nav-{navId}").GetAttributeAsync("class");
        classes.Should().Contain("active");
    }

    [Fact]
    public async Task GuidePanel_ContainsBestPracticesContent()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);

        await ui.NavGuide.ClickAsync();
        await ui.GuidePanel.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await page.Locator("#tab-environments").ClickAsync();

        var text = await ui.GuidePanel.InnerTextAsync();
        // The UI renders "✦ BEST PRACTICES" (uppercase) — match case-insensitively
        text.ToUpperInvariant().Should().ContainAny("BEST PRACTICES", "IOPTIONSSNAPSHOT", "IOPTIONSMONITOR");
    }

    [Fact]
    public async Task ThemeToggle_SwitchesToLightAndBack()
    {
        var page = await fixture.NewPageAsync();

        var htmlTheme = await page.EvaluateAsync<string>(
            "() => document.documentElement.getAttribute('data-theme')");
        htmlTheme.Should().Be("dark");

        await page.GetByTitle("Toggle theme").ClickAsync();

        htmlTheme = await page.EvaluateAsync<string>(
            "() => document.documentElement.getAttribute('data-theme')");
        htmlTheme.Should().Be("light");

        await page.GetByTitle("Toggle theme").ClickAsync();
        htmlTheme = await page.EvaluateAsync<string>(
            "() => document.documentElement.getAttribute('data-theme')");
        htmlTheme.Should().Be("dark");
    }
}
