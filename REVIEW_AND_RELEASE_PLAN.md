# Codekali.Net.Config.UI — Comprehensive Review & Release Plan

## Local release status — 29 December 2026

Release **2.0.0** is the single upgrade from public version 1.3.2. The .NET Standard 2.1 assembly was removed. Versions 1.3.3 through 1.4.3 were development milestones and should not be published as intermediate releases. The October 22 consolidated review selected T-01 through T-18. Those items are represented in local history through `1e58eee`. This update also incorporates the 1.4.x implementation phases and U-01 through U-05. The original review below is retained as historical context. Use the [package guide](src/Codekali.Net.Config.UI/docs/README.md) for current setup.

| Scope | Implementation |
| --- | --- |
| P1 | Ten-second polling, protection for unsaved edits, async schema reads, direct backup deletion, optional antiforgery headers, middleware guidance and startup reminders |
| P2 | Entries, backup, swap, schema and audit handlers, cached line offsets, environment constants and helpers, streamed audit snapshots with daily JSON Lines archives |
| P3 | Host-compatible antiforgery tokens, nonce-based content security policy, package metadata and symbol validation |
| P4 | Single net8.0 assembly, no netstandard2.1 polyfill. The later T-02 decision supersedes the older multi-target proposal. |
| UI | Schema hints, copyable errors, key breadcrumbs, saved theme and editor mode, keyboard navigation and visible focus. Secondary text contrast on the three theme surfaces ranges from 6.14 to 7.57 in dark mode and 5.29 to 6.22 in light mode. |

### Local verification

On Windows, the Release solution build completed with zero warnings and errors. All 126 unit and handler tests and all 76 Chromium tests passed. A separate .NET 8 consumer restored the local NuGet package, built the app, verified the 12 embedded resources including minified assets and Monaco, and matched the portable PDB identifier to the DLL. Remote workflows and publication require separate verification.

### Implementation choices

- Active audit logs retain their newest-first JSON array contract. The file repository streams an atomic replacement with a default limit of 500 entries. Daily JSON Lines archives append on rotation. The active file still incurs linear I/O.
- Policy-based access requires a populated principal. Use authentication before the UI. The optional startup message provides guidance because arbitrary middleware ordering cannot be reliably inferred at registration time.
- The CSP allows inline event attributes and styles for compatibility. The nonce applies to inline script blocks.
- The package build generates minified assets for Release. The project under `src` is the package source. CI builds the solution before running tests.

### Separate backlog

The extended roadmap beyond 1.4.x includes assertion history, multi-project operations and plugin features. The registration redesign, database storage and separate per-editor diff views remain wishlist items. The current file comparison view is shared.

## Release procedure

1. Verify that the intended commit is on `develop` and the remote checks pass.
2. Confirm the package and matching symbols in `nupkg` both have version 2.0.0 and refer to that commit.
3. Publish only `Codekali.Net.Config.UI.2.0.0.nupkg` with its matching `.snupkg` beside it. Do not use a wildcard in a directory containing older builds. A push to `main` also triggers the automated release workflow.

## Historical review

### 1. Overview

This document captures all architectural, design, efficiency, optimization, and security findings from a thorough review of the `Codekali.Net.Config.UI` NuGet package. 

**Version:** 1.3.10 (target: `net8.0` / `netstandard2.1`)  
**Target Framework Decision:** Drop `netstandard2.1` support (per user request)  
**Date:** 2026-10-16

---

## 2. Issues Summary (Grouped by Priority)

### 🔴 Critical
| # | Issue | File | Fix |
|---|-------|------|-----|
| 1 | **Hot-reload polling interval = 1,000,000 ms (~11.5 days)** — effectively disables hot reload detection | `src/Codekali.Net.Config.UI/UI/wwwroot/js/NetConfigUI.js:74` | Change `1000000` to `10000` (10 seconds) |
| 2 | `EnsureLoaded()` uses `.GetAwaiter().GetResult()` — can deadlock in ASP.NET contexts | `src/Codekali.Net.Config.UI/Services/SchemaValidationService.cs:60` | Refactor to proper `async` pattern; make `EnsureLoadedAsync` the entry point |

### 🟠 High
| # | Issue | File | Fix |
|---|-------|------|-----|
| 3 | `ConfigUIApiHandler` is a "God class" (~440 lines, handles 20+ routes) | `src/Codekali.Net.Config.UI/Middleware/ConfigUIApiHandler.cs` | Split into feature-based handlers: `EntriesApiHandler`, `BackupApiHandler`, `SwapApiHandler`, `SchemaApiHandler` |
| 4 | Token embedded in HTML page source (`window.CONFIG_UI_ACCESS_TOKEN`) — visible in DevTools | `src/Codekali.Net.Config.UI/Middleware/ConfigUIStaticHandler.cs:24`, `src/Codekali.Net.Config.UI/UI/wwwroot/index.html:358` | Does it really make sense to keep it entirely. The functionality makes no sense to me actually. Document that production should always use `AuthorizationPolicy`. Add optional opt-out or warning. |
| 5 | No CSRF protection on state-changing API endpoints (POST/PUT/DELETE) | `src/Codekali.Net.Config.UI/Middleware/ConfigUIApiHandler.cs` | Add optional CSRF token support via header `X-XSRF-TOKEN` (OWASP recommendation) |

### 🟡 Medium
| # | Issue | File | Fix |
|---|-------|------|-----|
| 6 | `AuditService.RecordAsync` reads/writes entire audit file per entry — O(n²) on large logs | `src/Codekali.Net.Config.UI/Services/AuditService.cs` | Implement true append-only log: keep file size bounded, or use a streaming approach |
| 7 | `BackupService.DeleteBackupAsync` uses unnecessary `Task.Run(() => File.Delete(...))` | `src/Codekali.Net.Config.UI/Services/BackupService.cs:188` | Remove `Task.Run`, call `File.Delete` directly |
| 8 | `ConfigUIMiddlewareHelpers.IsStaticAsset` called on every request | `src/Codekali.Net.Config.UI/Middleware/ConfigUIMiddlewareHelpers.cs:45` | Precompute extension hash set — negligible but clean |

### 🟢 Low
| # | Issue | File | Fix |
|---|-------|------|-----|
| 9 | `LineStart()` in `JsonCommentPreservingWriter` scans from file start each mutation | `src/Codekali.Net.Config.UI/Extensions/JsonCommentPreservingWriter.cs:197-207` | Cache line offsets or compute once per write operation |
| 10 | `escAttr` doesn't handle newlines in HTML attribute values | `src/Codekali.Net.Config.UI/UI/wwwroot/js/NetConfigUI.js:1367` | Escape newlines: `s.replace(/\n/g, '&#10;')` |

### 📋 Design / Documentation
| # | Issue | File | Fix |
|---|-------|------|-----|
| 11 | `netstandard2.1` support maintenance burden; `IsExternalInit.cs` polyfill | `src/Codekali.Net.Config.UI/IsExternalInit.cs`, `Codekali.Net.Config.UI.csproj ItemGroup 203-208` | **Drop netstandard2.1** — update csproj, remove polyfill, verify all deps work on `net8.0` only |

---

## 3. Fixing / Release Plan

### Phase 1 — Immediate (Release 1.4.0)

| Task | Owner | Effort | Dependencies |
|------|-------|--------|--------------|
| **P1-1**: Fix hot-reload interval typo | Developer | 5 min | None |
| **P1-2**: Refactor `SchemaValidationService.EnsureLoaded()` to async | Developer | 30 min | None |
| **P1-3**: Remove `Task.Run` from `BackupService.DeleteBackupAsync` | Developer | 5 min | None |
| **P1-4**: Add CSRF header support to `ConfigUIApiHandler` | Developer | 45 min | Must verify `X-Config-Token` flow still works |
| **P1-5**: Update `Features.txt` status — mark items per user responses | Maintainer | 10 min | None |

### Phase 2 — Mid-term (Release 1.4.1)

| Task | Owner | Effort | Dependencies |
|------|-------|--------|--------------|
| **P2-1**: Split `ConfigUIApiHandler` into feature handlers | Architect | 2-3 days | Must keep API contract identical |
| **P2-2**: AuditService append-only log redesign | Developer | 1-2 days | Must not break existing audit data format |
| **P2-3**: Improve `JsonCommentPreservingWriter.LineStart()` caching | Developer | 2-3 days | Must preserve comment-preservation guarantee |

### Phase 3 — Future (Release 1.4.2)

| Task | Owner | Effort | Notes |
|------|-------|--------|-------|
| **P3-1**: Optional CSRF token flow (header-based) | Developer | 2-3 days | Only if user wants it; `X-Config-Token` already provides bearer auth |
| **P3-2**: CSP headers on served HTML | DevOps | 1 day | `index.html` already has inline script; add `<meta http-equiv="Content-Security-Policy">` |
| **P3-3**: NuGet metadata enhancements | Maintainer | 1 day | Add `<PackageIconUrl>`, `<PackageTags>`, `<PublishUrl>` if needed |
| **P3-3**: NuGet symbol package verification | Maintainer | Ongoing | Ensure `dotnet pack` produces valid symbols |

### Phase 4 — netstandard2.1 Removal  (Release 1.4.3)

| Task | Owner | Effort | Impact |
|------|-------|--------|--------|
| **P4-1**: Remove `netstandard2.1` TargetFramework from csproj | Developer | 15 min | `Codekali.Net.Config.UI.csproj` line 4: change `<TargetFrameworks>net8.0;netstandard2.1</TargetFrameworks>` to `<TargetFramework>net8.0</TargetFramework>` |
| **P4-2**: Remove `IsExternalInit.cs` polyfill file | Developer | 5 min | Delete the file; it's only needed for `netstandard2.1` |
| **P4-3**: Remove `netstandard2.1`-conditional `PackageReference`s from csproj (lines 203-208) | Developer | 5 min | Remove the `<ItemGroup Condition="...netstandard2.1...">` block entirely |
| **P4-4**: Verify all NuGet package references work on `net8.0` only | Developer | 30 min | Check `Newtonsoft.Json 13.0.3`, `Microsoft.AspNetCore.App` framework reference |
| **P4-5**: Update README — remove `netstandard2.1` references in docs | Maintainer | 10 min | Line 184 in README: "Target Frameworks: `net8.0` · `netstandard2.1`" → "`net8.0`" |

---

## 4. Additional Analysis & Plan Items (Per User Queries)

### 4.1 AuthorizationPolicy Middleware Ordering

**Question:** *How will our AuthorizationPolicy be affected if we have made it mandatory to keep the registration of the package 'app.UseConfigUI' to be before authentication and authorization in the middleware pipeline?*

**Analysis:**  
The `ConfigUIMiddleware` performs its own token-based authentication (via `X-Config-Token` header) and, if `options.AuthorizationPolicy` is set, it runs `IAuthorizationService.AuthorizeAsync` internally **after** the environment and token guards but **before** calling the next middleware. Therefore, placing `app.UseConfigUI()` before `app.UseAuthentication()` and `app.UseAuthorization()` does **not** interfere with the `AuthorizationPolicy` feature—it merely ensures that ASP.NET Core’s authentication system does not short‑circuit the request with a 401 before our token check runs.  

If a developer mistakenly places `UseConfigUI()` after the authentication middleware, unauthenticated requests would receive a 401 from ASP.NET Core before our token validation, breaking the intended behavior. Enforcing the order (via strong documentation and, optionally, a startup warning) protects against this misconfiguration.

**Decision:**  
Add a runtime diagnostic that logs a warning if authentication middleware appears to be registered before `UseConfigUI`. Since directly inspecting the middleware pipeline from an extension method is non‑trivial, we can instead:

- Add an XML comment to `UseConfigUI` extension method reiterating the ordering requirement.
- Optionally, expose a boolean flag `options.ValidateMiddlewareOrder` that, when true, attempts to detect if `IAuthenticationService` is registered before `UseConfigUI` and logs a warning.

**Plan Item:**  
| Task | Owner | Effort | Notes |
|------|-------|--------|-------|
| **P1-6**: Add XML comment and optional startup warning for middleware ordering | Developer | 20 min | Low‑risk, improves correctness without breaking changes |

### 4.2 Enums / Constants for Allowed Environments

**Question:** *Should I create enums/constants for different allowed environments (e.g., Development, Staging, Production) to avoid magic strings in the codebase? And also provide support for adding custom strings along with the enums/constants for better readability and maintainability?*

**Analysis:**  
Currently `ConfigUIOptions.AllowedEnvironments` is an `IReadOnlyList<string>` initialized with `[\"Development\"]`. Throughout the codebase (e.g., `ConfigUIMiddlewareHelpers.IsAllowedEnvironment`, `AuditService.ExtractEnvironment`, UI environment pill rendering) we compare strings directly. This leads to:

- Magic strings scattered across files.
- No compile‑time safety if a string is misspelled.
- Inconsistent casing (though we use `OrdinalIgnoreCase`).

Introducing an `enum AllowedEnvironment { Development, Staging, Production, Custom }` (or a static class with `const` strings) would give developers IntelliSense and prevent typos. However, the requirement to support *custom* environment names (e.g., \"UAT\", \"PerfTest\") means we cannot rely solely on an enum; we need a hybrid approach.

**Recommended Approach:**  
1. Define `public static class EnvironmentNames` with `public const string Development = \"Development\";` etc.  
2. Keep `AllowedEnvironments` as `IReadOnlyList<string>` but provide helper methods:  
   - `public static IReadOnlyList<string> FromEnum(params AllowedEnvironment[] values)`  
   - `public static IReadOnlyList<string> AddCustom(this IReadOnlyList<string> list, string custom)`  
   - Extension methods on `ConfigUIOptions` to set allowed environments via enum or custom strings.  
3. Update all internal string comparisons to use the constants from `EnvironmentNames` where applicable.  
4. Update UI rendering (environment pill, toast messages) to use the constants.

This gives the best of both worlds: compile‑time safety for known environments and flexibility for custom ones.

**Decision:**  
Yes—add environment name constants and helper methods to eliminate magic strings.

**Plan Item:**  
| Task | Owner | Effort | Notes |
|------|-------|--------|-------|
| **P2-4**: Add `EnvironmentNames` class and helper methods for `AllowedEnvironments` | Developer | 1 day | Update all internal usages; maintain backward compatibility (still accepts arbitrary strings) |
| **P2-5**: Update documentation and XML comments to reflect new usage patterns | Maintainer | 30 min | |

---

## 5. Final Release Plan Summary

```
Codekali.Net.Config.UI v1.3.4 
─────────────────────────────────────
Critical fixes (v1.4.0):
  • Hot-reload interval: 1000000 → 10000 ms
  • SchemaValidationService.EnsureLoaded() → proper async
  • BackupService.DeleteBackupAsync: remove unnecessary Task.Run

Mid-term (v1.4.1):
  • Split ConfigUIApiHandler into feature handlers
  • AuditService append-only log redesign
  • JsonCommentPreservingWriter.LineStart() caching
  • Environment names constants & helpers (P2-4)
  • Optional startup warning for middleware ordering (P1-6)

Future (v1.4.2):
  • Optional CSRF token flow (header-based)
  • CSP headers on served HTML
  • NuGet metadata enhancements
  • NuGet symbol package verification

netstandard2.1 removal + multi-target expansion (v1.4.3):
  • TargetFramework: netcore3.1;net6.0;net7.0;net8.0 (drop netstandard2.1)
  • Remove IsExternalInit.cs polyfill for non-netcore3.1 targets
  • Remove conditional PackageReferences for netstandard2.1
  • Add conditional PackageReferences for netcore3.1
  • Update README and csproj
  • Full guide: see [Extending_Support_For_Other_NET_Versions.md](./Extending_Support_For_Other_NET_Versions.md)

Release checklist:
  • Bump version in csproj
  • dotnet pack -c Release verify package builds for all targets
  • Unit tests pass on all target frameworks: dotnet test tests/Codekali.Net.Config.UI.Tests -c Release -f netcore3.1 -f net6.0 -f net7.0 -f net8.0
  • UI tests pass: dotnet test tests/Codekali.Net.Config.UI.UITests -c Release (run on net8.0 target)
  • Update README: remove netstandard2.1 references, add multi-target info
  • Update CONTRIBUTING.md: remove roadmap.docx mention
  • Verify embedded resources resolve after csproj changes
```

--- 

*End of document*  