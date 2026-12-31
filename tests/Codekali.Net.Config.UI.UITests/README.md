# Codekali.Net.Config.UI — UI Tests

End-to-end UI tests using **Playwright** + **xUnit**. Every test spins up a real Chromium browser and drives the Config UI exactly as a developer would, verifying that the full middleware pipeline — API, embedded assets, Monaco, tree rendering — works correctly after any redesign.

---

## Release 2.1.0

The Release build exercises the minified browser assets and bundled Monaco. The disposable sample server enables antiforgery protection. Navigation tests cover keyboard focus, breadcrumbs, remembered preferences, schema hints and copying errors.

## Prerequisites

- .NET 8 SDK
- Node.js (for `playwright install` — only needed once)

---

## One-time setup

```bash
# From the repository root, build the sample and browser tests together
dotnet build Codekali.Net.Config.UI.sln

# 2. Install Playwright's Chromium browser
pwsh tests/Codekali.Net.Config.UI.UITests/bin/Debug/net8.0/playwright.ps1 install chromium
cd tests/Codekali.Net.Config.UI.UITests
```

---

## Running tests

### Against a running instance

Use a dedicated throwaway directory. Tests overwrite the seeded appsettings files and clear backups and audit logs there. The host and tests must share this directory. The fixture leaves an explicitly supplied directory in place.

```bash
# From the repository root in terminal 1
CONFIGUI_CONFIG_DIRECTORY=/tmp/configui-shared \
dotnet run --project samples/SampleWebApp --urls http://localhost:5100

# From the browser test project in terminal 2
CONFIGUI_TEST_URL=http://localhost:5100 \
CONFIGUI_TEST_CONFIG_DIRECTORY=/tmp/configui-shared \
dotnet test
```

Set `CONFIGUI_TEST_PATH_PREFIX` for custom paths. The sample uses `/config-ui`.

### Letting the tests start the host themselves (local dev)

The fixture will `dotnet run` the sample app automatically if `CONFIGUI_TEST_URL` is not set. The sample app must be in `samples/SampleWebApp/` relative to the solution root.

```bash
dotnet test
```

### With an access token

```bash
CONFIGUI_TEST_URL=http://localhost:5100 \
CONFIGUI_TEST_CONFIG_DIRECTORY=/tmp/configui-shared \
CONFIGUI_ACCESS_TOKEN=your-secret-token \
dotnet test
```

---

## Watching tests run (debug mode)

In `ConfigUITestFixture.cs`, change:

```csharp
Headless = true,
```

to:

```csharp
Headless = false,
SlowMo = 300,
```

Re-run and Chromium opens visually.

---

## Test structure

| File | What it covers |
|---|---|
| `ConfigUITestFixture.cs` | Host lifecycle, Playwright browser + context, temp config directory seeding |
| `ConfigUIPage.cs` | **Page Object Model** — all selectors in one place |
| `SidebarAndNavigationTests.cs` | Sidebar file list, env pills, no-file state, nav switching, theme toggle |
| `CrudOperationTests.cs` | Add key, inline edit (Enter/Escape/blur), delete + confirm modal, search/filter, sensitive masking |
| `RawEditorTests.cs` | Tree↔Raw toggle, Monaco status badge, Ctrl+Shift+S save, Format, invalid JSON rejection |
| `MonacoBundleTests.cs` | Monaco assets served from the app's path prefix, editor boots from the bundled copy, no external CDN request |
| `Tests/SwapAndDiffTests.cs` | Swap panel key list, copy/move confirm modal, same-source guard; diff table rendering, identical files, reset on nav |
| `Tests/BackupAndAuditTests.cs` | Backups tab, create, compare, restore and delete backups, Tree audit panel, key filter and previous-value restore |
| `Tests/AdvancedFeatureTests.cs` | Array add/append/delete badge, schema banner dismiss, assertion runner, read-only mode, refresh, welcome stats |

---

## Adding tests for a new design

1. **Never hardcode selectors in test files** — add new locators to `ConfigUIPage.cs`.
2. Each test calls `fixture.NewPageAsync()` which navigates fresh — tests are stateless by design.
3. Config files are re-seeded before **every test** via `ResetConfigFiles()`, called inside `NewPageAsync()`. If a test needs a clean slate mid-run, write to `fixture.ConfigDirectory` directly.
4. Keep assertions specific: prefer `contain("AllowedHosts")` over `not be empty()` — vague assertions pass on broken UIs that still render something.

---

## CI integration (GitHub Actions example)

```yaml
- name: Install .NET
  uses: actions/setup-dotnet@v4
  with:
    dotnet-version: '8.0.x'

- name: Build
  run: dotnet build Codekali.Net.Config.UI.sln --configuration Release

- name: Install Playwright browsers
  run: pwsh tests/Codekali.Net.Config.UI.UITests/bin/Release/net8.0/playwright.ps1 install chromium

- name: Run UI tests
  run: dotnet test tests/Codekali.Net.Config.UI.UITests -c Release --no-build --logger "trx;LogFileName=results.trx"

- name: Upload test results
  if: always()
  uses: actions/upload-artifact@v4
  with:
    name: ui-test-results
    path: "**/*.trx"
```
