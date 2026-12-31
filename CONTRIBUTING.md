# Codekali.Net.Config.UI

See [Getting started](README.md) and the [folder guide](folder-guide.md) before making changes.

## Making changes

- Add behavior to the relevant service and route HTTP requests through the corresponding feature handler. Keep status codes and payload shapes stable.
- Exercise API changes in the unit suite. Cover visible interaction changes in the Chromium suite. Use a disposable config directory.
- Edit the source HTML, CSS and JavaScript. Release builds regenerate minified assets. Leave bundled Monaco files untouched unless updating the editor itself.
- Keep the package guide and sample in sync with public options. Do not commit credentials, configuration backups or local package outputs.

## Development

```bash
# Build (Debug)
dotnet build Codekali.Net.Config.UI.sln

# Build Release (triggers asset minification)
dotnet build Codekali.Net.Config.UI.sln -c Release

# Run tests
dotnet test tests/Codekali.Net.Config.UI.Tests -c Release --no-build

# Run sample app
dotnet run --project samples/SampleWebApp --urls http://localhost:5100

# Pack NuGet
dotnet pack src/Codekali.Net.Config.UI -c Release --no-build -o nupkg -p:RepositoryBranch=develop
```

> Asset minification (HTML, CSS, JS) runs automatically as part of the Release build via inline MSBuild tasks defined in the `.csproj`. No external toolchain required.

---

## Architecture Notes

**Read path** uses `System.Text.Json` — fast, allocation-efficient, no third-party dependency.

**Write path** uses `Newtonsoft.Json` with `CommentHandling.Load` so `//` and `/* */` developer comments survive every Add, Update, Delete, and Save Raw operation. This is positional string surgery — not DOM re-serialisation — to guarantee no formatting loss.

**Backup policy** — backups are not created automatically on every save. Users trigger them explicitly via the UI. The `IBackupService` is also called internally before environment swap operations.

**Middleware guard order** — static assets load separately. Environment and host restrictions apply to the editor page and API, followed by the configured policy. API requests also enforce the configured access token and write controls.

**Monaco is bundled, not fetched** — the editor ships inside the package (`UI/wwwroot/vs/`) and is served from the app's own path prefix. There is no CDN request at runtime, so the UI works fully offline. `MonacoEnvironment.getWorkerUrl` in `index.html` points the web-worker bootstrap at the bundled `base/worker/workerMain.js`; the bootstrap then loads the language-specific module over AMD, using its own relative paths.

---

## Version History

### v2.1.0

The dashboard combines comparison and transfers, adds a dedicated Backups tab and brings audit history and value restoration into Tree view. See [Changes in 2.1.0](src/Codekali.Net.Config.UI/docs/README.md#changes-in-210).

### v2.0.0

See the [2.0.0 release checklist](REVIEW_AND_RELEASE_PLAN.md) for changes and local verification.

### v1.3.1
- Bug fixes and stability improvements for schema validation and assertion runner

### v1.3.0
- **Schema Validation Engine** — JSON Schema draft-07 subset; blocks saves on violations; schema fed to Monaco for live autocomplete and hover docs
- **Configuration Assertion Runner** — `IConfigurationTest` interface; DI-discoverable; on-demand from the Tests panel

### v1.2.x
- **Versioned Backup System** — sequential `.bak` files with `BackupVersionPrefix` support; history panel with key-level diff preview; one-click restore with automatic pre-restore backup
- **Change Audit Log** — append-only `.audit.json` per file; Audit sidebar tab; optional `ILogger` forwarding

### v1.1.x
- **Monaco Editor** — VS Code engine; JSON highlighting, bracket matching, schema autocomplete, `Ctrl+Shift+S`
- **Comment Preservation** — `//` and `/* */` survive all write operations via `JsonCommentPreservingWriter`
- **ASP.NET Core Identity Authorization** — `AuthorizationPolicy` option works with any identity provider
- **Hot Reload Detection** — `FileSystemWatcher`-backed banner on external file changes
- **Empty State Guidance Panel** — best practices panel when no file is selected

### v1.0.0
- Initial release — tree editor, raw editor, Copy/Move/Diff, sensitive value masking, dark/light mode, `.bak` backups, Development-only middleware, access token auth

---

## Further reading

[Browser test setup](tests/Codekali.Net.Config.UI.UITests/README.md) · [Package guide](src/Codekali.Net.Config.UI/docs/README.md)
