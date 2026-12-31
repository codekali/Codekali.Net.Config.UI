using Microsoft.Playwright;
using System.Diagnostics;
using Xunit;

namespace Codekali.Net.Config.UI.UITests;

/// <summary>
/// Manages a single Playwright browser context shared across all tests in the collection.
///
/// KEY DESIGN DECISIONS:
///   1. ONE page is created per test via NewPageAsync() — but the page is disposed
///      after each test, keeping a single browser instance alive. This avoids the
///      "new tab per test" problem while still isolating browser state.
///   2. Config files are RESET before each page creation so tests never corrupt
///      each other through shared file state.
///   3. The fixture starts the sample app if CONFIGUI_TEST_URL is not set.
/// </summary>
public sealed class ConfigUITestFixture : IAsyncLifetime
{
    // ── Configuration ─────────────────────────────────────────────────────
    public string BaseUrl { get; private set; } = "http://localhost:5100";

    /// <summary>
    /// The path prefix the Config UI is mounted at. Defaults to <c>/config-ui</c>;
    /// override with <c>CONFIGUI_TEST_PATH_PREFIX</c> when running against an
    /// instance that uses a different prefix.
    /// </summary>
    public string PathPrefix { get; private set; } = "/config-ui";

    public string ConfigUIPath => $"{BaseUrl}{PathPrefix}";
    public string? AccessToken { get; private set; }

    // ── Playwright ────────────────────────────────────────────────────────
    private IPlaywright _playwright = null!;
    private IBrowser _browser = null!;

    // ── Host process ──────────────────────────────────────────────────────
    private Process? _hostProcess;

    /// <summary>The directory the sample app reads appsettings files from.</summary>
    public string ConfigDirectory { get; private set; } = null!;

    // ── IAsyncLifetime ────────────────────────────────────────────────────

    public async Task InitializeAsync()
    {
        BaseUrl = Environment.GetEnvironmentVariable("CONFIGUI_TEST_URL") ?? BaseUrl;
        AccessToken = Environment.GetEnvironmentVariable("CONFIGUI_ACCESS_TOKEN");
        PathPrefix = NormalizePathPrefix(
            Environment.GetEnvironmentVariable("CONFIGUI_TEST_PATH_PREFIX"));

        // The config directory is always a throwaway one. Seeding the sample
        // app's own directory would rewrite tracked appsettings files, and the
        // library would then edit the application's real configuration.
        //
        // When running against an already-running instance, that instance has
        // to be pointed at the same directory — set
        // CONFIGUI_TEST_CONFIG_DIRECTORY to agree on one.
        ConfigDirectory = Environment.GetEnvironmentVariable("CONFIGUI_TEST_CONFIG_DIRECTORY")
            ?? Path.Combine(Path.GetTempPath(), "configui-uitests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(ConfigDirectory);

        // Seed once so the host can start up with valid files.
        ResetConfigFiles();

        if (Environment.GetEnvironmentVariable("CONFIGUI_TEST_URL") is null)
            await StartHostProcessAsync();

        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            // Change to false + SlowMo = 300 to watch tests run visually:
            // Headless = false,
            // SlowMo = 300,
        });

        await WaitForHostAsync();
    }

    public async Task DisposeAsync()
    {
        await _browser.DisposeAsync();
        _playwright.Dispose();

        _hostProcess?.Kill(entireProcessTree: true);
        _hostProcess?.Dispose();

        // Remove the throwaway config directory.
        try
        {
            if (Environment.GetEnvironmentVariable("CONFIGUI_TEST_CONFIG_DIRECTORY") is null && Directory.Exists(ConfigDirectory))
                Directory.Delete(ConfigDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing the test run over.
        }
    }

    // ── Page factory ──────────────────────────────────────────────────────

    /// <summary>
    /// Resets config files to a known clean state, creates a fresh browser context
    /// and page, then navigates to /config-ui.
    ///
    /// Each test gets a clean slate — no leftover keys, no accumulated .bak files
    /// from prior tests, and a brand-new browser context (no cookies/localStorage).
    /// </summary>
    public async Task<IPage> NewPageAsync()
    {
        // Stop the previous test's polling and release its browser resources before reset.
        foreach (var previous in _browser.Contexts.ToArray())
            await previous.CloseAsync();

        // Reset files BEFORE opening the page so the sidebar loads the clean state.
        ResetConfigFiles();

        IBrowserContext context = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = BaseUrl,
            ViewportSize = new ViewportSize { Width = 1440, Height = 900 },
        });

        if (!string.IsNullOrWhiteSpace(AccessToken))
        {
            await context.SetExtraHTTPHeadersAsync(new Dictionary<string, string>
            {
                ["X-Config-Token"] = AccessToken
            });
        }

        var page = await context.NewPageAsync();

        // The token travels in the X-Config-Token header only — query-string
        // token support was removed in v1.3 and the server never reads it.
        await page.GotoAsync(ConfigUIPath);

        // Wait for the file list to finish loading.
        await page.WaitForSelectorAsync("#file-list .file-item", new PageWaitForSelectorOptions
        {
            Timeout = 10_000
        });

        return page;
    }

    // ── File management ───────────────────────────────────────────────────

    /// <summary>
    /// Writes the three canonical test appsettings files and deletes all
    /// accumulated .bak and .audit.json files from prior test runs.
    /// Called before every test via NewPageAsync().
    /// </summary>
    public void ResetConfigFiles()
    {
        // A final file or audit refresh from the previous page can hold a Windows read lock.
        for (var attempt = 0; ; attempt++)
        {
            try { ResetConfigFilesOnce(); return; }
            catch (IOException ex) when (attempt < 10 && (ex.HResult & 0xffff) is 32 or 33)
            {
                Thread.Sleep(25);
            }
        }
    }

    private void ResetConfigFilesOnce()
    {
        // Delete all .bak files so the backup count tests start clean.
        foreach (string bak in Directory.GetFiles(ConfigDirectory, "*.bak"))
            File.Delete(bak);

        // Delete audit files so audit tests start from zero.
        foreach (string audit in Directory.GetFiles(ConfigDirectory, "*.audit.json"))
            File.Delete(audit);

        // Write the three canonical files.
        File.WriteAllText(Path.Combine(ConfigDirectory, "appsettings.json"), """
            {
              "Logging": {
                "LogLevel": {
                  "Default": "Information",
                  "Microsoft.AspNetCore": "Warning"
                }
              },
              "AllowedHosts": "*",
              "ConnectionStrings": {
                "Default": "Server=localhost;Database=MyDb;"
              }
            }
            """);

        File.WriteAllText(Path.Combine(ConfigDirectory, "appsettings.Development.json"), """
            {
              "Logging": {
                "LogLevel": {
                  "Default": "Debug"
                }
              },
              "FeatureFlags": {
                "EnableDarkMode": true,
                "MaxItems": 100
              }
            }
            """);

        File.WriteAllText(Path.Combine(ConfigDirectory, "appsettings.Production.json"), """
            {
              "Logging": {
                "LogLevel": {
                  "Default": "Warning"
                }
              },
              "ConnectionStrings": {
                "Default": "Server=prod-db;Database=MyProdDb;"
              }
            }
            """);
    }

    // ── Host lifecycle ────────────────────────────────────────────────────

    private Task StartHostProcessAsync()
    {
        var sampleAppPath = ResolveSampleAppDirectory();
        if (sampleAppPath is null)
            throw new InvalidOperationException(
                "Sample app not found. Set CONFIGUI_TEST_URL to point at a running instance.");

        _hostProcess = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"run --no-build --no-launch-profile --configuration {new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name} --urls \"{BaseUrl}\"",
                WorkingDirectory = sampleAppPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                EnvironmentVariables =
                {
                    ["ASPNETCORE_ENVIRONMENT"] = "Development",
                    ["CONFIGUI_TEST_HOST"] = "1",
                    // Point the library at our controlled test directory.
                    ["CONFIGUI_CONFIG_DIRECTORY"] = ConfigDirectory,
                    ["CONFIGUI_ACCESS_TOKEN"] = AccessToken ?? string.Empty,
                }
            }
        };

        _hostProcess.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null) Console.WriteLine($"[HOST] {e.Data}");
        };
        _hostProcess.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null) Console.Error.WriteLine($"[HOST ERR] {e.Data}");
        };

        _hostProcess.Start();
        _hostProcess.BeginOutputReadLine();
        _hostProcess.BeginErrorReadLine();

        return Task.CompletedTask;
    }

    private async Task WaitForHostAsync(int maxWaitMs = 30_000)
    {
        using var http = new HttpClient();
        var url = ConfigUIPath;
        var sw = Stopwatch.StartNew();
        Console.WriteLine($"[Fixture] Waiting for host at {url} ...");
        while (sw.ElapsedMilliseconds < maxWaitMs)
        {
            try
            {
                using var resp = await http.GetAsync(url);
                resp.EnsureSuccessStatusCode();
                Console.WriteLine($"[Fixture] Host responded: {(int)resp.StatusCode}");
                return;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Fixture] Not ready yet ({ex.Message}), retrying...");
            }
            await Task.Delay(500);
        }
        throw new TimeoutException(
            $"Config UI host did not become ready within the timeout. Checked: {url}");
    }

    private string? ResolveSampleAppDirectory()
    {
        // Walk up from the test binary to the solution root.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !dir.GetFiles("*.sln").Any())
            dir = dir.Parent;

        if (dir is null) return null;

        var sampleApp = Path.Combine(dir.FullName, "samples", "SampleWebApp");
        return Directory.Exists(sampleApp) ? sampleApp : null;
    }

    /// <summary>
    /// Normalises a path prefix to a leading-slash, no-trailing-slash form.
    /// A POSIX-style value such as <c>/configuration</c> is safe, but a value
    /// that has been mangled into a Windows path (some shells rewrite a
    /// leading-slash argument) must not be appended verbatim to the base URL.
    /// </summary>
    private static string NormalizePathPrefix(string? raw)
    {
        var prefix = (raw ?? "/config-ui").Trim();

        // Guard against a value that arrived as an absolute filesystem path
        // rather than a URL path — keep only the last segment.
        if (prefix.Contains('\\') || (prefix.Length > 1 && prefix[1] == ':'))
        {
            var segments = prefix.Split('\\', '/');
            prefix = "/" + segments.Last(seg => !string.IsNullOrWhiteSpace(seg));
        }

        if (!prefix.StartsWith('/')) prefix = "/" + prefix;
        return prefix.TrimEnd('/');
    }
}

/// <summary>xUnit collection definition — one fixture instance per test run.</summary>
[CollectionDefinition("ConfigUI")]
public sealed class ConfigUICollection : ICollectionFixture<ConfigUITestFixture> { }
