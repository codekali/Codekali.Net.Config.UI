# Repository guide for 2.1.0

Use `Codekali.Net.Config.UI.sln` for builds and the project under `src` for packaging. The empty project at the repository root is outside the solution.

| Location | Responsibility |
| --- | --- |
| `src/Codekali.Net.Config.UI/Extensions` | Service registration, startup diagnostics, comment-preserving JSON writes |
| `src/Codekali.Net.Config.UI/Middleware` | Page delivery, access checks, routing, shared response helpers and feature handlers |
| `src/Codekali.Net.Config.UI/Services` | File I/O, entries, swaps, backups, audit, validation and assertions |
| `src/Codekali.Net.Config.UI/Models` and `Interfaces` | Options, environment names, data types and service contracts |
| `src/Codekali.Net.Config.UI/UI/wwwroot` | Browser sources and bundled Monaco under `vs` |
| `src/Codekali.Net.Config.UI/docs/README.md` | Documentation shipped inside the NuGet package |
| `samples/SampleWebApp` | Development host and test application |
| `tests/Codekali.Net.Config.UI.Tests` | Service and HTTP handler tests |
| `tests/Codekali.Net.Config.UI.UITests` | Playwright tests and disposable file fixtures |
| `.github/workflows` | Build matrix including comment tests. Pushes to `main` reuse the matrix and publish the tested .NET 8 Linux package after all jobs pass. |
| `nupkg` | Local packages and symbols, excluded from Git. Select the 2.1.0 pair explicitly |

See [Contributing](CONTRIBUTING.md) for commands and [the project overview](README.md) for setup.
