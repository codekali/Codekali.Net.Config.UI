using FluentAssertions;
using Microsoft.Playwright;
using Xunit;

namespace Codekali.Net.Config.UI.UITests;

[Collection("ConfigUI")]
public sealed class BackupAndAuditTests(ConfigUITestFixture fixture)
{
    private static async Task OpenBackupsAsync(ConfigUIPage ui, string file)
    {
        await ui.SelectFileAsync(file);
        await ui.BackupsButton.ClickAsync();
        await ui.BackupsView.WaitForAsync();
        (await ui.Page.Locator("#backup-file").InputValueAsync()).Should().Be(file);
    }

    [Fact]
    public async Task Backups_FilePickerWorksWithoutEditorSelection()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);
        await ui.BackupsButton.ClickAsync();
        await page.Locator("#backup-file").SelectOptionAsync("appsettings.Production.json");
        await ui.NewBackupButton.ClickAsync();
        (await ui.ModalBody.InnerTextAsync()).Should().Contain("appsettings.Production.json");
        await ui.ModalCancelButton.ClickAsync();
        await ui.SelectFileAsync("appsettings.json");
        (await ui.BackupsView.IsVisibleAsync()).Should().BeFalse();
    }

    // ── Create backup ─────────────────────────────────────────────────────

    [Fact]
    public async Task NewBackup_WithDefaultName_AppearsInList()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);

        await OpenBackupsAsync(ui, "appsettings.json");

        await ui.NewBackupButton.ClickAsync();
        await ui.ModalBackdrop.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await ui.ModalConfirmButton.ClickAsync();

        await ui.SuccessToast.WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });

        var items = page.Locator(".backup-item");
        await items.First.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible,
            Timeout = 5000
        });
    }

    [Fact]
    public async Task NewBackup_WithCustomName_AppearsWithThatLabel()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);

        await OpenBackupsAsync(ui, "appsettings.Development.json");

        await ui.NewBackupButton.ClickAsync();
        await ui.ModalBackdrop.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        var nameInput = page.Locator("#modal-backup-name");
        await nameInput.ClearAsync();
        await nameInput.FillAsync("before-refactor");

        await ui.ModalConfirmButton.ClickAsync();

        await ui.SuccessToast.WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });

        var backupName = page.Locator(".backup-name",
            new PageLocatorOptions { HasText = "before-refactor" }).First;
        await backupName.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible,
            Timeout = 5000
        });
    }

    // ── Diff backup ───────────────────────────────────────────────────────

    [Fact]
    public async Task DiffButton_OnBackupItem_OpensModal()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);

        await OpenBackupsAsync(ui, "appsettings.json");

        // Create a backup first.
        await ui.NewBackupButton.ClickAsync();
        await ui.ModalBackdrop.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await ui.ModalConfirmButton.ClickAsync();
        await ui.SuccessToast.WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });

        var diffBtn = page.Locator(".backup-item-actions").First.GetByTitle("Diff");
        await diffBtn.ClickAsync();

        await ui.ModalBackdrop.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        var title = await ui.ModalTitle.InnerTextAsync();
        title.Should().Contain("Diff");

        await ui.ModalCancelButton.ClickAsync();
    }

    // ── Restore backup ────────────────────────────────────────────────────

    [Fact]
    public async Task RestoreButton_ShowsConfirmModal()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);

        await OpenBackupsAsync(ui, "appsettings.json");

        await ui.NewBackupButton.ClickAsync();
        await ui.ModalBackdrop.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await ui.ModalConfirmButton.ClickAsync();
        await ui.SuccessToast.WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });

        var restoreBtn = page.Locator(".backup-item-actions").First.GetByTitle("Restore");
        await restoreBtn.ClickAsync();

        await ui.ModalBackdrop.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        var body = await ui.ModalBody.InnerTextAsync();
        body.Should().ContainAny("Restore", "restore", "backed up");

        await ui.ModalCancelButton.ClickAsync();
    }

    // ── Delete backup ─────────────────────────────────────────────────────

    [Fact]
    public async Task DeleteBackup_AfterConfirm_RemovesItemFromList()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);

        await OpenBackupsAsync(ui, "appsettings.Production.json");

        // Create one backup.
        await ui.NewBackupButton.ClickAsync();
        await ui.ModalBackdrop.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await ui.ModalConfirmButton.ClickAsync();

        // Wait for the single success toast then dismiss it by waiting for it to vanish.
        await ui.SuccessToast.First.WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        await ui.SuccessToast.First.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Hidden,
            Timeout = 5000
        });

        var countBefore = await page.Locator(".backup-item").CountAsync();

        // Delete first item.
        var deleteBtn = page.Locator(".backup-item-actions").First.GetByTitle("Delete");
        await deleteBtn.ClickAsync();
        await ui.ModalBackdrop.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await ui.ModalConfirmButton.ClickAsync();

        // Wait for the delete success toast.
        await page.Locator(".toast.success").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        await page.WaitForTimeoutAsync(300);

        var countAfter = await page.Locator(".backup-item").CountAsync();
        countAfter.Should().Be(countBefore - 1);
    }

    [Fact]
    public async Task Audit_FollowsSelection_RestoresValueAndRecordsChange()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);
        await ui.SelectFileAsync("appsettings.Development.json");
        await ui.TreeRowByKey("FeatureFlags").ClickAsync();
        await ui.EditKeyAsync("MaxItems", "120");
        await page.Locator("[data-was='was 100']").WaitForAsync();
        await ui.AuditToggle.ClickAsync();
        await ui.AuditList.GetByText("120", new() { Exact = true }).WaitForAsync();
        await ui.TreeRowByKey("EnableDarkMode").ClickAsync();
        (await ui.AuditList.InnerTextAsync()).Should().Contain("No changes recorded");
        await ui.TreeRowByKey("FeatureFlags").ClickAsync();
        await ui.AuditList.GetByText("FeatureFlags:MaxItems").WaitForAsync();
        await ui.AuditList.GetByTitle("Restore previous value").ClickAsync();
        (await ui.ModalBody.InnerTextAsync()).Should().Contain("100");
        await ui.ModalConfirmButton.ClickAsync();
        await page.GetByText("Previous value restored").WaitForAsync();
        await page.WaitForFunctionAsync("() => document.querySelectorAll('#audit-list tbody tr').length === 2");
        var cells = ui.AuditList.Locator("tbody tr").First.Locator("td");
        (await cells.Nth(3).InnerTextAsync()).Should().Be("120");
        (await cells.Nth(4).InnerTextAsync()).Should().Be("100");
        await page.GetByTitle("Refresh audit log").ClickAsync();
        await ui.SuccessToast.First.WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        // Selecting the section for its history collapsed the children.
        await ui.TreeRowByKey("FeatureFlags").ClickAsync();
        await ui.EditKeyAsync("EnableDarkMode", "false");
        await page.Locator("[data-was='was true']").WaitForAsync();
        await page.Locator("#audit-file").ClickAsync();
        var filter = page.Locator("#audit-key-filter");
        await filter.Locator("option").Nth(2).WaitForAsync(new() { State = WaitForSelectorState.Attached });
        (await filter.Locator("option").AllTextContentsAsync()).Should().Equal(
            "All keys", "FeatureFlags:EnableDarkMode", "FeatureFlags:MaxItems");
        await filter.SelectOptionAsync("FeatureFlags:MaxItems");
        (await ui.AuditList.Locator("tbody tr").CountAsync()).Should().Be(2);
        (await ui.AuditList.InnerTextAsync()).Should().NotContain("EnableDarkMode");
        await filter.SelectOptionAsync("");
        (await ui.AuditList.Locator("tbody tr").CountAsync()).Should().Be(3);
        await page.Locator("#audit-selected").ClickAsync();
        (await filter.IsVisibleAsync()).Should().BeFalse();
        (await ui.AuditList.Locator("tbody tr").CountAsync()).Should().Be(1);
        await ui.AuditToggle.ClickAsync();
        (await ui.AuditList.IsVisibleAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Audit_FileActivity_RestoresDeletedKeyWithoutExposingSecret()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);
        await ui.SelectFileAsync("appsettings.json");
        await ui.AddKeyAsync("ApiToken", "\"sensitive-test-value\"");
        await ui.TreeRowByKey("ApiToken").WaitForAsync();
        await ui.SuccessToast.First.WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        await ui.DeleteKeyAsync("ApiToken");
        await ui.AuditToggle.ClickAsync();
        await page.Locator("#audit-file").ClickAsync();
        await ui.AuditList.GetByTitle("Restore previous value").WaitForAsync();
        await page.Locator("#audit-key-filter").SelectOptionAsync("ApiToken");
        (await ui.AuditList.InnerTextAsync()).Should().NotContain("sensitive-test-value");
        await ui.AuditList.GetByTitle("Restore previous value").ClickAsync();
        (await ui.ModalBody.InnerTextAsync()).Should().NotContain("sensitive-test-value");
        await ui.ModalConfirmButton.ClickAsync();
        await ui.TreeRowByKey("ApiToken").WaitForAsync();
        File.ReadAllText(Path.Combine(fixture.ConfigDirectory, "appsettings.json")).Should().Contain("sensitive-test-value");
    }

    [Fact]
    public async Task Audit_RemembersSizeAndExpansion_OnlyVisibleInTree()
    {
        var page = await fixture.NewPageAsync();
        var ui = new ConfigUIPage(page);
        await ui.SelectFileAsync("appsettings.json");
        await ui.AuditToggle.ClickAsync();
        var divider = page.Locator("#audit-resizer");
        await divider.PressAsync("ArrowUp");
        var height = await divider.GetAttributeAsync("aria-valuenow");
        await page.ReloadAsync();
        await ui.SelectFileAsync("appsettings.json");
        await ui.AuditList.WaitForAsync();
        (await divider.GetAttributeAsync("aria-valuenow")).Should().Be(height);
        await ui.RawToggle.ClickAsync();
        await ui.RawView.WaitForAsync();
        (await ui.AuditToggle.IsVisibleAsync()).Should().BeFalse();
        (await ui.AuditList.IsVisibleAsync()).Should().BeFalse();
        (await divider.IsVisibleAsync()).Should().BeFalse();
        await ui.TreeToggle.ClickAsync();
        await ui.AuditList.WaitForAsync();
        (await divider.GetAttributeAsync("aria-valuenow")).Should().Be(height);
    }
}
