# Framework support in 2.0.0

The package targets **net8.0 only**. Version 1.3.2 remains the choice for hosts that require the .NET Standard 2.1 assembly. See the [current release decisions](REVIEW_AND_RELEASE_PLAN.md).

## Archived multi-target proposal

The following proposal was superseded. Its project examples and support descriptions do not apply to 2.0.0.

This guide describes how to expand `Codekali.Net.Config.UI` from its previous dual target (`net8.0` + `netstandard2.1`) to a broader set of runtimes — specifically **netcore3.1, .NET 6, .NET 7, and .NET 8** — while removing `netstandard2.1`.

It includes:
- Updated `csproj` with multi-TF and conditional PackageReferences
- Polyfill adjustments for `IsExternalInit`
- CI matrix setup for parallel builds and tests
- Local development tips (dotnet SDK/workload installation)
- Validation checklist

---

## 1. Why This Target Set?

| Target | Type | Status | Reason |
|--------|------|--------|--------|
| `net8.0` | SDK-style | Current LTS | Primary target — full .NET 8 features |
| `net7.0` | SDK-style | Support band | Covers recent adopters |
| `net6.0` | SDK-style | LTS | Widespread in enterprise |
| `netcore3.1` | SDK-style | Legacy LTS | Covers older Linux/macOS deployments |
| ~~`netstandard2.1`~~ | Standard | Removed | Superseded by direct runtime TFMs |

**Key principle:** By targeting concrete runtimes instead of a standard, we avoid the `netstandard2.1` polyfill entirely and gain per-runtime optimizations automatically.

---

## 2. Updated `Codekali.Net.Config.UI.csproj`

### 2.1 Multi-TF Target List

Replace:
```xml
<TargetFrameworks>net8.0;netstandard2.1</TargetFrameworks>
```

With:
```xml
<TargetFrameworks>netcore3.1;net6.0;net7.0;net8.0</TargetFrameworks>
```

### 2.2 Conditional PackageReferences

Each target runtime needs the appropriate version of ASP.NET Core and Extensions packages. Add this **after the existing `PackageReference` for `Newtonsoft.Json` and `System.Text.Json`**:

```xml
<!-- Framework-specific references and packages -->
<ItemGroup Condition="'$(TargetFramework)' == 'net8.0'">
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
</ItemGroup>

<ItemGroup Condition="'$(TargetFramework)' == 'net7.0'">
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
</ItemGroup>

<ItemGroup Condition="'$(TargetFramework)' == 'net6.0'">
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
</ItemGroup>

<ItemGroup Condition="'$(TargetFramework)' == 'netcore3.1'">
    <PackageReference Include="Microsoft.AspNetCore.Authorization" Version="3.1.30" />
    <PackageReference Include="Microsoft.AspNetCore.Http.Abstractions" Version="3.1.30" />
    <PackageReference Include="Microsoft.Extensions.DependencyInjection.Abstractions" Version="3.1.30" />
    <PackageReference Include="Microsoft.Extensions.Hosting.Abstractions" Version="3.1.30" />
</ItemGroup>
```

### 2.3 FrameworkReference vs PackageReference

| Target | `Microsoft.AspNetCore.App` | `System.Text.Json` | Notes |
|--------|---------------------------|---------------------|-------|
| `net8.0` | FrameworkReference | Included | No NuGet packages needed |
| `net7.0` | FrameworkReference | Included | No NuGet packages needed |
| `net6.0` | FrameworkReference | Included | No NuGet packages needed |
| `netcore3.1` | Packages via NuGet | Needs package | Must reference individual packages |

**Remove the old conditional block** (lines 203-208 in original csproj):
```xml
<ItemGroup Condition="'$(TargetFramework)' == 'netstandard2.1'">
    <PackageReference Include="Microsoft.AspNetCore.Authorization" Version="2.2.0" />
    ...
</ItemGroup>
```

### 2.4 System.Text.Json Version

For `netcore3.1`, `System.Text.Json` is version 5.0.x (from the 3.1 runtime). The existing `PackageReference` uses version `8.0.5`. On `net8.0`, the framework provides `8.0.x`. On `netcore3.1`, you may need to downgrade or remove the explicit reference.

**Add a conditional override:**
```xml
<ItemGroup Condition="'$(TargetFramework)' == 'netcore3.1'">
    <PackageReference Include="System.Text.Json" Version="7.0.4" />
</ItemGroup>
```

### 2.5 Complete Updated csproj (Key Snippets)

```xml
<Project Sdk="Microsoft.NET.Sdk">

    <PropertyGroup>
        <TargetFrameworks>netcore3.1;net6.0;net7.0;net8.0</TargetFrameworks>
        <Nullable>enable</Nullable>
        <ImplicitUsings>enable</ImplicitUsings>
        <LangVersion>latest</LangVersion>
        <!-- ... rest unchanged ... -->
    </PropertyGroup>

    <!-- ... existing NuGet metadata ... -->

    <ItemGroup>
        <PackageReference Include="NUglify" Version="1.21.0" PrivateAssets="all" />
    </ItemGroup>

    <!-- Minification targets (unchanged) -->

    <ItemGroup>
        <EmbeddedResource Include="UI\wwwroot\**\*" />
        <EmbeddedResource Remove="UI\wwwroot\**\*.min.*" Condition="'$(Configuration)' == 'Release'" />
        <EmbeddedResource Remove="UI\wwwroot\**\*.map" Condition="'$(Configuration)' == 'Release'" />
    </ItemGroup>

    <ItemGroup>
        <None Include="docs\README.md" Pack="true" PackagePath="\" />
        <None Include="..\..\icon.png" Pack="true" PackagePath="\" />
    </ItemGroup>

    <ItemGroup>
        <InternalsVisibleTo Include="Codekali.Net.Config.UI.Tests" />
    </ItemGroup>

    <!-- Framework-specific packages -->
    <ItemGroup Condition="'$(TargetFramework)' == 'net8.0' OR '$(TargetFramework)' == 'net7.0' OR '$(TargetFramework)' == 'net6.0'">
        <FrameworkReference Include="Microsoft.AspNetCore.App" />
    </ItemGroup>

    <ItemGroup Condition="'$(TargetFramework)' == 'netcore3.1'">
        <PackageReference Include="Microsoft.AspNetCore.Authorization" Version="3.1.30" />
        <PackageReference Include="Microsoft.AspNetCore.Http.Abstractions" Version="3.1.30" />
        <PackageReference Include="Microsoft.Extensions.DependencyInjection.Abstractions" Version="3.1.30" />
        <PackageReference Include="Microsoft.Extensions.Hosting.Abstractions" Version="3.1.30" />
        <PackageReference Include="System.Text.Json" Version="7.0.4" />
    </ItemGroup>

    <!-- Shared packages (all targets) -->
    <ItemGroup>
        <PackageReference Include="Microsoft.Extensions.Logging.Abstractions" Version="8.0.0" />
        <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
    </ItemGroup>

</Project>
```

---

## 3. Polyfill Adjustments

### 3.1 Remove `IsExternalInit.cs` (Recommended)

Since we are **no longer targeting `netstandard2.1`**, the `IsExternalInit` polyfill may not be needed for `net6.0`, `net7.0`, and `net8.0`. However, **`netcore3.1` still requires the polyfill** because:
- `netcore3.1` uses C# 8 (no `init`-only setter support built-in).
- The compiler emits a reference to `IsExternalInit` when it sees `init:` properties.

**Two options:**

#### Option A: Keep the file with expanded conditionals (Recommended for netcore3.1 support)

```csharp
// IsExternalInit.cs
#if NETCOREAPP3_1
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit { }
}
#endif
```

#### Option B: Use a multi-target-aware conditional

If you want to be defensive across all TFMs:

```csharp
#if NETSTANDARD2_1 || NETCOREAPP3_1
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit { }
}
#endif
```

### 3.2 Other Conditional Compilation Directives

Check all files for `#if NET8_0_OR_GREATER` or `#if NETSTANDARD2_1` directives. The main one is in `ConfigUIMiddleware.cs`:

```csharp
#if NET8_0_OR_GREATER
using Microsoft.AspNetCore.Authorization;
#endif
```

This must become:
```csharp
#if NETCORE3_1_OR_GREATER
using Microsoft.AspNetCore.Authorization;
#endif
```

But since all our targets (`net6.0`, `net7.0`, `net8.0`, `netcore3.1`) have `AuthorizationService` available, we can remove the `#if` entirely and always include the import.

**Files requiring `#if` checks:**
| File | Directive | Change Required? |
|------|-----------|-----------------|
| `ConfigUIMiddleware.cs:2` | `#if NET8_0_OR_GREATER` | Remove or broaden to `#if !NETCORE3_1` — actually remove entirely |
| `IsExternalInit.cs` | `#if NETSTANDARD2_1` | Change to `#if NETCOREAPP3_1` |

---

## 4. CI Matrix Setup (GitHub Actions Example)

Create `.github/workflows/build.yml` or update existing:

```yaml
name: Build and Test

on:
  push:
    branches: [main, develop]
  pull_request:
    branches: [main, develop]

jobs:
  build-and-test:
    runs-on: ubuntu-latest
    strategy:
      matrix:
        dotnet-version: ['3.1.x', '6.0.x', '7.0.x', '8.0.x']
        target-framework: ['netcore3.1', 'net6.0', 'net7.0', 'net8.0']

    steps:
      - uses: actions/checkout@v4

      - name: Setup .NET
        uses: actions/setup-dotnet@v4
        with:
          dotnet-version: ${{ matrix.dotnet-version }}

      - name: Restore
        run: dotnet restore

      - name: Build
        run: dotnet build --no-restore --configuration Release
        env:
          TargetFramework: ${{ matrix.target-framework }}

      - name: Run Unit Tests
        run: dotnet test tests/Codekali.Net.Config.UI.Tests --framework ${{ matrix.target-framework }} --no-build
```

**Important:** Only **unit tests** need to run on each TF. The Playwright **UI tests** run on a single .NET version (`net8.0`) — they don't need to be repeated because the UI is server-side-rendered.

---

## 5. Local Development Workflow

### 5.1 Required SDKs

Install all target SDKs locally:

```bash
# On Windows/macOS:
dotnet sdk list       # check installed versions
dotnet sdk install 3.1.426   # example version
dotnet sdk install 6.0.421
dotnet sdk install 7.0.304
dotnet sdk install 8.0.401
```

Or via CLI:
```bash
dotnet new uninstall  # list installed templates
# Download SDKs manually or use `dotnet-install.ps1`
```

### 5.2 Build Single TF

```bash
dotnet build -f netcore3.1 -c Release
dotnet build -f net8.0 -c Release
```

### 5.3 Run Tests Per TF

```bash
dotnet test tests/Codekali.Net.Config.UI.Tests -f netcore3.1
dotnet test tests/Codekali.Net.Config.UI.Tests -f net8.0
```

### 5.4 Pack Single TF (For Validation)

```bash
dotnet pack -c Release -f net8.0
```

---

## 6. Backward Compatibility Notes

| Change | Breaks Existing Consumers? |
|--------|---------------------------|
| Drop `netstandard2.1` | Only if consumer targets `netstandard2.1` directly — they should update to a runtime TF |
| Keep `IConfigurationTest`, `ConfigUIOptions`, service interfaces | No API changes to public surface |
| `IsExternalInit` relocation | Internal only — not public |

**No breaking changes to the public API.**

---

## 7. Validation Checklist

- [ ] All TFMs build cleanly with `dotnet build --no-restore`
- [ ] Unit tests pass on `netcore3.1`, `net6.0`, `net7.0`, `net8.0`
- [ ] Package packs for all TFMs: `dotnet pack -c Release`
- [ ] Sample app builds and runs on `net6.0`, `net8.0`
- [ ] UI tests pass (on `net8.0` target only)
- [ ] Embedded resources resolve in all TFMs (critical for static asset serving)
- [ ] `IsExternalInit` polyfill emits correctly for `netcore3.1`
- [ ] `PackageReleaseNotes` in `.csproj` updated with new target info

---

## 8. Effort Summary

| Phase | Days |
|-------|------|
| Project config + csproj changes | 0.5 |
| Polyfill + #if directive fixes | 0.5 |
| CI matrix setup | 1 |
| Local validation (build/test/pack) | 2 |
| Documentation update | 0.5 |
| **Total** | **~4 days** |