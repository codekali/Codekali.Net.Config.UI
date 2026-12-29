# Codekali.Net.Config.UI

Manage ASP.NET Core `appsettings.json` files in the browser. Edit keys in a tree or Monaco, compare environments, restore backups, inspect audit entries and run configuration checks. Monaco runs from embedded assets.

## Try the sample

With the .NET 8 SDK and runtime installed, run these commands from the repository root.

```sh
dotnet build Codekali.Net.Config.UI.sln
dotnet run --project samples/SampleWebApp --urls http://localhost:5100
```

Open [the sample editor](http://localhost:5100/config-ui) in Development. Use disposable settings when experimenting. Saves change the files in the configured directory.

## Add to an application

Install `Codekali.Net.Config.UI` and register it in `Program.cs`.

```csharp
using Codekali.Net.Config.UI.Extensions;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddConfigUI(options => options.EnableAntiforgery = true);
var app = builder.Build();
app.UseConfigUI();
app.Run();
```

The default allow-list is Development only. For shared hosts, use a named authorization policy and authenticate users before the middleware runs. The editor can read and change sensitive configuration.

## Project documentation

- [Package configuration, security and examples](src/Codekali.Net.Config.UI/docs/README.md)
- [Release status and decisions](REVIEW_AND_RELEASE_PLAN.md)
- [Folder guide](folder-guide.md)
- [Contributing and testing](CONTRIBUTING.md)
