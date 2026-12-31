# Codekali.Net.Config.UI

Browser-based configuration management UI for ASP.NET Core. Edit `appsettings.json` files across environments with a visual tree editor, Monaco code editor, JSON schema validation, and a full audit trail — all via a single NuGet package.

---

## Upgrading from 1.3.2 to 2.0.0

1. Target .NET 8 or later. This package contains only the `net8.0` assembly. Keep 1.3.2 if you still require the .NET Standard 2.1 build.
2. Send API tokens in `X-Config-Token`. Remove tokens from URLs. Use a named policy for shared hosts and call `UseAuthentication()` before `UseConfigUI()`. The policy protects both the page and API.
3. Update external audit readers to accept operation names and legacy numeric values. The active file is a newest-first JSON array. Daily archives contain one JSON object per line.
4. If you enable antiforgery protection, update custom API clients to send the cookie and corresponding request header. The bundled editor handles this automatically.

## Quick Start

```bash
dotnet add package Codekali.Net.Config.UI --version 2.1.0
```

```csharp
// Program.cs
builder.Services.AddConfigUI();
app.UseConfigUI();
```

Open `https://localhost:{PORT}/config-ui`.

---

## Features

| | |
|---|---|
| **Tree view editor** | Expand, edit, add, delete keys and nested objects inline |
| **Array support** | Append items, remove by index, expand in tree |
| **Monaco editor** | VS Code engine — syntax highlighting, `Ctrl+Shift+S`, bracket matching |
| **Comment preservation** | `//` and `/* */` comments survive every save |
| **Schema validation** | Validate against JSON Schema (draft-07) before save; live Monaco autocomplete |
| **Assertion runner** | Define `IConfigurationTest` checks; run on demand from the Tests panel |
| **Copy/Move keys** | Migrate keys between environment files with collision detection |
| **Compare & transfer** | Compare files and copy or move keys in either direction |
| **Versioned backups** | Dedicated Backups tab with a file selector, diff preview and restore |
| **Audit log** | Filter changes by key, restore previous values and retain daily JSON Lines archives |
| **Hot reload detection** | Banner notification when a file changes externally |
| **Sensitive value masking** | Passwords, secrets, tokens masked by default |
| **Dark/Light mode** | Toggle in the UI |

---

## Configuration

```csharp
builder.Services.AddConfigUI(options =>
{
    options.PathPrefix               = "/config-ui";
    options.EnableAntiforgery        = true;
    options.AuthorizationPolicy      = "ConfigUIAccess";        // register this policy on the host
    options.AllowedEnvironments      = ["Development", "Staging"];   // defaults to ["Development"]
    options.AllowedHosts             = null;                   // e.g. ["127.0.0.1", "192.168.1.0/24"]
    options.MaskSensitiveValues      = true;
    options.ReadOnly                 = false;
    options.EnableAutoToken          = false;
    options.ConfigDirectory          = null;                    // defaults to cwd
    options.BackupVersionPrefix      = "v1";                   // e.g. produces v1.3.bak
    options.MaxBackupsPerFile        = 10;                     // 0 = no limit
    options.BackupRetentionDays      = 30;                     // 0 = no expiry
    options.EnableAuditLogging       = true;
    options.MaxAuditLogEntries       = 500;                    // 0 = no trimming
    options.ForwardAuditToLogger     = false;
    options.SchemaPath               = "appsettings.schema.json";
});
```

### Configuration directory

`ConfigDirectory` selects which folder the UI reads and writes `appsettings` files from. It defaults to the process's current directory, and can also be set with the `CONFIGUI_CONFIG_DIRECTORY` environment variable — the option wins when both are present.

### Access token

Passed via header `X-Config-Token: <token>`.

### Explicit Token

```csharp
builder.Services.AddConfigUI(o => o.AccessToken = "your-secret-token");
```

### ASP.NET Core Authorization policy

```csharp
builder.Services.AddAuthorization(o =>
    o.AddPolicy("ConfigUIAccess", p => p.RequireRole("Admin")));

builder.Services.AddConfigUI(options =>
    options.AuthorizationPolicy = "ConfigUIAccess");
```

---

## Middleware Order

For a named authorization policy, authenticate the user before Config UI checks the policy. The policy applies to the HTML page and API. The host must register its authentication scheme and the named policy.

```csharp
app.UseAuthentication();
app.UseConfigUI();
app.UseAuthorization();
app.MapControllers();
```

An earlier fallback authorization policy can block the UI. Set `ValidateMiddlewareOrder = true` to log an order reminder on startup. It cannot inspect the actual order of arbitrary host middleware.

### Environment names

```csharp
using Codekali.Net.Config.UI.Models;

builder.Services.AddConfigUI(o =>
    o.AllowEnvironments(AllowedEnvironment.Development, AllowedEnvironment.Staging)
     .AllowCustomEnvironment("UAT"));
```

String lists and `EnvironmentNames.Production` also work. Environment checks ignore case.

### Antiforgery protection

Set `EnableAntiforgery = true` for cookie-authenticated hosts. This option defaults to false for compatibility. The browser sends the ASP.NET Core antiforgery cookie and request header on writes. To use the header name `X-XSRF-TOKEN`, configure the host with `builder.Services.AddAntiforgery(o => o.HeaderName = "X-XSRF-TOKEN");`. This header name applies across the host. Direct API clients must retain the cookie and send the matching request token from the page. If configured, the access token is also required.

The page uses a per-response nonce for its inline scripts. The content security policy permits inline event attributes and styles for the existing UI and Monaco. Test any stricter host policy with both editors.

## Schema Validation

Supply a JSON Schema (draft-07 subset) to block saves on violations. The schema is also passed to Monaco for live autocomplete and hover documentation.

```csharp
builder.Services.AddConfigUI(options =>
    options.SchemaPath = "appsettings.schema.json");
```

Supported keywords: `type`, `required`, `properties`, `additionalProperties`, `minLength`, `maxLength`, `pattern`, `minimum`, `maximum`, `enum`, `minItems`, `maxItems`.

### Suppressing a violation

If a value is intentionally outside the schema, mark it with a `// schema-ignore` comment. The key — and everything beneath it — is then exempt from validation:

```jsonc
{
  // schema-ignore — this value is set by the deployment pipeline
  "ReleaseChannel": "canary",

  "ConnectionStrings": {
    "Default": "Server=localhost;Database=App"
  }
}
```

The marker may sit on the same line as the key or on the line immediately above it. It must be a `//` line comment whose text is exactly `schema-ignore` — prose may follow it (`// schema-ignore — set by CI`), but a longer word that merely starts with it (`schema-ignore-extra`) is not the marker, and neither is the text appearing inside a value.

---

## Configuration Assertion Runner

Implement `IConfigurationTest` to define assertions against your live configuration. Tests are discovered via DI and runnable on demand from the Tests panel.

```csharp
public class ProductionChecks : IConfigurationTest
{
    public string Name => "Production Readiness";

    public Task<AssertionOutcome> RunAsync(IConfiguration config, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(config["ConnectionStrings:Default"]))
            return Task.FromResult(AssertionOutcome.Fail("ConnectionStrings:Default must not be empty."));

        return Task.FromResult(AssertionOutcome.Pass());
    }
}

// Register
builder.Services.AddSingleton<IConfigurationTest, ProductionChecks>();
```

---

## IOptions Reload Guidance

> ⚠️ Config UI writes directly to disk. Whether your running app picks up changes without a restart depends on how you consume `IConfiguration`.

| Pattern | Picks Up Changes? |
|---|---|
| `IOptions<T>` | ❌ No — restart required |
| `IOptionsSnapshot<T>` | ✅ Yes — per request (scoped services) |
| `IOptionsMonitor<T>` | ✅ Yes — singleton safe, use `CurrentValue` |

`WebApplication.CreateBuilder()` enables `reloadOnChange` for appsettings files by default in .NET 6+.

---

## Security

The middleware returns **404** outside an allowed environment — it does not expose its existence. For non-development use, always set `AllowedEnvironments` and configure `AuthorizationPolicy`. The embedded token is visible to anyone who can load the page.

### Production hardening checklist

Before enabling the Config UI outside development, work through this list:

| # | Check | How |
|---|-------|-----|
| 1 | **Environment is locked down** | `AllowedEnvironments` should list only the environments you intend to expose. The default is `["Development"]` — never widen it to `["*"]` in production. |
| 2 | **Authentication is on** | Use a named `AuthorizationPolicy` and configure host authentication. A page-supplied token alone does not identify the caller. |
| 3 | **Network restriction** | Set `AllowedHosts` to the IP ranges or CIDR blocks that should have access, e.g. `["127.0.0.1", "10.0.0.0/8"]`. Requests from other addresses receive a bare 404 — **note that hostnames like `localhost` are not matched, only literal IP addresses**. If you need to allow localhost, explicitly add IPv6 `::1` and consider the use of `X-Forwarded-For` in a trusted proxy setup. **A reverse proxy must be present** and trusted; without it, a client can forge `X-Forwarded-For` and bypass the allow-list entirely. |
| 4 | **Secrets stay masked** | Keep `MaskSensitiveValues = true` (the default). Values whose key name contains `password`, `secret`, `token`, `apikey` or `connectionstring` are masked until explicitly revealed. |
| 5 | **Read-only where possible** | `ReadOnly = true` rejects every write endpoint with HTTP 403. Use this if developers only need to *inspect* configuration. |
| 6 | **Watch the startup log** | Enabling the UI for `Production` logs a prominent `SECURITY WARNING` at startup. If you also see a second warning about no token and no policy, the UI is unauthenticated. |
| 7 | **Sensitive values** | With masking enabled, Tree and Compare & transfer hide sensitive values until revealed. Audit responses mask sensitive values. Raw JSON and the audit files on disk can contain secrets. Restrict access to the dashboard and configuration directory. |
| 8 | **Keep the audit trail** | Set `EnableAuditLogging = true` so every change is recorded in the per-file `.audit.json` log. |

> ⚠️ Enabling the Config UI in `Production` exposes your application's configuration over HTTP. Treat it as a privileged endpoint.

### IP allow-list

`AllowedHosts` restricts access at the network level. It accepts plain IP addresses (IPv4 and IPv6) and CIDR blocks:

```csharp
builder.Services.AddConfigUI(options =>
{
    options.AllowedEnvironments = ["Staging", "Production"];
    options.AllowedHosts = ["127.0.0.1", "::1", "10.20.30.0/24", "::1/128"];
});
```

IPv6 addresses like `::1` (localhost in IPv6) are fully supported — `IPAddress.TryParse` handles both IPv4 and IPv6 families. Hostnames like `localhost` are not matched — the comparison is done against the raw IP string (`remoteIp.ToString()`), so only literal IP addresses and CIDR blocks work.

When the list is set, a request from an address that is not on it receives **404** — the same response as a disallowed environment, so the UI's existence is not leaked. If your app sits behind a reverse proxy, the first entry of `X-Forwarded-For` is used as the client address. **A trusted proxy must be present**, otherwise a client can forge the header and bypass the allow-list entirely.

### Log redaction

The access token is sent in the `X-Config-Token` **header**, never in the query string, so it
does not appear in standard request URLs or IIS logs. Version 2.0.0 ignores tokens supplied in the URL.

If your logging pipeline captures request headers, configure it to omit `X-Config-Token`
so the token is never persisted in log files:

```json
{
  "Logging": {
    "LogLevel": {
      "Microsoft.AspNetCore.HttpLogging": "Warning"
    },
    "Console": {
      "FormatterName": null,
      "FormatterOptions": {
        "TimestampFormat": "yyyy-MM-dd HH:mm:ss.fff "
      }
    }
  }
}
```

**Important on shared machines:** the user-level env var (`CONFIGUI_ACCESS_TOKEN`) set by
`EnableAutoToken` applies to every later process run by that user account — including
other people on a shared machine, and a reused CI agent across jobs. On shared machines,
prefer setting `CONFIGUI_ACCESS_TOKEN` as a CI-secret or per-session variable instead of
relying on the auto-generated user-level value.

### Auto Token (Development)

```csharp
builder.Services.AddConfigUI(o => o.EnableAutoToken = true);
```

A cryptographically random token is generated on first startup, persisted as a
**user-level environment variable** (`CONFIGUI_ACCESS_TOKEN`) automatically, and
reused on every subsequent restart. The token is active immediately — no manual
steps required.

If the user-level environment variable cannot be written (containers, restricted CI
environments), the token is active for the current run only and a warning is logged.
Set `CONFIGUI_ACCESS_TOKEN` manually in those environments for persistence.

Avoid storing the token in `appsettings.json` or `appsettings.Development.json` —
those files are managed by this library and should never contain secrets.

### Write safety

- **Concurrent writes** are serialised with a per-file lock. If another write holds the lock for more than 5 seconds, the API answers **409 Conflict** with a `Retry-After` header instead of corrupting the file.
- **Writes are atomic** — content is written to a `.tmp` file and then moved over the target, so a crash mid-write can never leave a partially-written `appsettings.json` behind.
- **Path traversal is blocked** — every file name is canonicalised with `Path.GetFullPath` and rejected if it resolves outside `ConfigDirectory`.

---

## Backup strategy

Timestamped `.bak` files accumulate alongside your appsettings files. A retention policy prunes them automatically so a busy machine or CI runner does not fill up with disk.

```csharp
builder.Services.AddConfigUI(options =>
{
    options.MaxBackupsPerFile   = 10;   // keep the 10 newest backups per file
    options.BackupRetentionDays = 30;   // delete backups older than 30 days
});
```

Both limits are applied whenever a backup is created, and either can be disabled by setting it to `0`. The policy is best-effort — a failure to prune never fails the backup itself.

**Recommended strategy for CI and shared machines:** set `MaxBackupsPerFile` low (5–10) and `BackupRetentionDays` to a short window (7–14 days). For a developer workstation, the defaults (10 files / 30 days) are usually enough.

Backups can also be pruned manually from the UI — the Backups tab has a delete action per entry, and the API exposes `DELETE /config-ui/api/files/{file}/backup?path={name}`.

---

## Audit log retention

The built-in file repository streams a newest-first JSON array into an atomic replacement. Daily archives append compact JSON Lines. The active log defaults to 500 entries. A limit of zero disables trimming.

```csharp
builder.Services.AddConfigUI(options =>
{
    options.EnableAuditLogging = true;
    options.MaxAuditLogEntries = 500;   // keep the 500 newest entries
});
```

Set `MaxAuditLogEntries = 0` to disable trimming. The log can also be filtered by date range, which keeps the response small on long-lived files:

```
GET /config-ui/api/files/appsettings.json/audit?from=2026-01-01&to=2026-12-31
```

### Audit log rotation

When the calendar day changes, the active log is archived to a dated sidecar file and the active log starts fresh:

```
appsettings.json.audit.json          ← active log
appsettings.json.audit.2026-01-14.jsonl ← archive (JSON Lines — one entry per line)
```

The archive is written as JSON Lines so it can be streamed or piped into a log shipper without loading the whole file into memory. Rotation is best-effort: if it fails, the audit entry is still recorded in the active log.

---

## Air-gapped and offline environments

The Config UI has **no external runtime dependency**. The Monaco Editor is bundled inside the NuGet package and served from the app's own path prefix (`/config-ui/vs/...`), so the raw JSON editor loads with syntax highlighting, bracket matching and schema autocomplete with no internet access and no CDN request.

The bundle carries the core editor, the base worker bootstrap, the codicon font, the JSON language worker and its localisation bundle — about 4 MB in total, well below the ~13 MB of the full upstream distribution.

If the editor cannot be initialised for any reason, the UI **falls back automatically to a plain `<textarea>` raw editor** and shows a warning badge. The tree editor, diff view, and every other feature keep working — only the syntax highlighting and bracket matching are lost.

---

## How comment preservation works

Config files carry developer intent in `//` and `/* */` comments. The Config UI preserves them exactly across every save.

Neither `JsonConvert.SerializeObject` nor `JToken.WriteTo` emits `JTokenType.Comment` nodes — comments are silently dropped during serialisation even when loaded with `CommentHandling.Load`. The library therefore avoids DOM serialisation entirely and uses **positional string surgery** instead:

1. **Parse with position metadata.** The raw file text is parsed with Newtonsoft using `CommentHandling.Load` and `LineInfoHandling.Load`, so every token knows its exact line and column in the original source.
2. **Locate the target.** The value token for the key being changed is found by walking the colon-separated path through the parsed tree.
3. **Splice, don't re-serialise.** Only the character span occupied by that value is replaced. Every other byte — comments, whitespace, indentation, key order — is left untouched.
4. **Insert for new keys.** An added property is inserted as a new line before the closing brace of its parent object, matching the file's detected indentation unit (tabs or spaces).
5. **Delete for removed keys.** The whole property line is removed — key, value, and trailing comma — without disturbing adjacent lines.

Because the writer never re-emits the document, the result is that a file containing comments comes back byte-for-byte identical in the parts that were not edited.

---

## Target Frameworks

`net8.0`

**Minimum host requirements:** a host that can run ASP.NET Core 8.0 or later. The package depends on `System.Text.Json` 8.0.5 or later and `Microsoft.Extensions.*` 8.0.0 or later (both are declared as package dependencies and resolved automatically).

**Note:** Dropping `netstandard2.1` support is a breaking change for consumers using that target. The library now ships as a single-target `net8.0` package; applications on older frameworks must upgrade before installing this version.

---

## Changes in 2.1.0

- Use the arrows in **Compare & transfer** to copy a key. Choose Move in the confirmation dialog to remove it from the source. The server compares sensitive values before masking them. Use **Show identical** to include matching keys.
- In Tree view, expand **Audit log** for the selected key or section. **File activity** includes deleted keys and Raw JSON saves. Choose a key from the alphabetical list to filter the history.
- **Restore** writes the previous value after confirmation and records a new audit entry. It requires a recorded previous value and write access. Array changes are recorded as whole arrays.
- The browser remembers the theme, editor mode, Save on blur setting and audit panel size and visibility in local storage. Use `Ctrl+Shift+S` to save Raw JSON.
- **Backups** has its own file selector. **Guide** includes keyboard shortcuts.

## Changes in 2.0.0

- The package targets .NET 8. Access tokens travel in request headers only.
- Use arrow keys, Home, End and Enter in the tree. Select a breadcrumb to return to a parent key. Hover over marked rows to read validation errors.
- The browser remembers the theme and editor mode when local storage is available. Error messages include a copy button.
- The raw save endpoint validates submitted JSON against the configured schema. The editor checks for external changes every ten seconds.
- Audit logs accept legacy numeric operations and write names. Daily archives store one JSON object per line.

## Earlier features retained in 2.0.0

- **Schema Validation Engine** — JSON Schema draft-07 subset; violations block saves and appear inline in the tree view and Monaco editor
- **Configuration Assertion Runner** — `IConfigurationTest` interface with in-UI test runner panel
- **Concurrent write protection** — per-file lock with HTTP 409 + `Retry-After` on conflict
- **Atomic writes** — content is written to a `.tmp` file and moved into place
- **Path traversal hardening** — `Path.GetFullPath` canonicalisation with a config-directory guard
- **IP allow-list** — `AllowedHosts` accepts plain addresses and CIDR blocks
- **Production startup warning** — logged when `AllowedEnvironments` includes `"Production"`
- **Backup retention policy** — `MaxBackupsPerFile` and `BackupRetentionDays`
- **Audit log trimming** — `MaxAuditLogEntries`, plus a `?from=&to=` date-range filter
- **`// schema-ignore`** — per-key suppression of schema violations
- **Bundled Monaco Editor** — the editor ships inside the package; no CDN request at runtime
- **In-UI reload warning** — banner reminding developers to use `IOptionsSnapshot`/`IOptionsMonitor`

## v1.2

- **Versioned Backup System** — sequential `.bak` files per environment with history panel, diff preview, and one-click restore
- **Change Audit Log** — active `.audit.json` log per file; optionally forwarded to `ILogger`

---

[GitHub](https://github.com/Codekali/Codekali.Net.Config.UI) · [MIT License](https://github.com/Codekali/Codekali.Net.Config.UI/blob/main/LICENSE) · Made by [Codekali](https://github.com/Codekali)
