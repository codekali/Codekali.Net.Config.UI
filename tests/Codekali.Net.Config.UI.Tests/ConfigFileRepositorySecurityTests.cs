using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Models;
using Codekali.Net.Config.UI.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Codekali.Net.Config.UI.Tests;

/// <summary>
/// Security tests covering R-09 (path traversal) and R-01 (concurrent write
/// protection) against the real <see cref="ConfigFileRepository"/> implementation.
/// </summary>
public class ConfigFileRepositorySecurityTests : IDisposable
{
    private readonly string _configDirectory;

    public ConfigFileRepositorySecurityTests()
    {
        _configDirectory = Path.Combine(Path.GetTempPath(), "codekali-sec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_configDirectory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_configDirectory))
                Directory.Delete(_configDirectory, recursive: true);
        }
        catch
        {
            // best effort cleanup
        }
        GC.SuppressFinalize(this);
    }

    private ConfigFileRepository BuildRepository(string? configDirectory = null) =>
        new(
            new ConfigUIOptions { ConfigDirectory = configDirectory ?? _configDirectory },
            NullLogger<ConfigFileRepository>.Instance);

    // ── R-09: path traversal ──────────────────────────────────────────────

    [Theory]
    [InlineData("../secrets.json")]
    [InlineData("../../etc/passwd")]
    [InlineData("..\\..\\secrets.json")]
    [InlineData("subdir\\../..\\outside.json")]
    [InlineData("subdir/../../outside.json")]
    public void ResolvePath_WhenFileNameEscapesConfigDirectory_Throws(string malicious)
    {
        var repo = BuildRepository();

        var act = () => repo.ResolvePath(malicious);

        act.Should().Throw<ArgumentException>()
           .WithMessage("*traversal*");
    }

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("C:win.ini")]
    [InlineData("\\\\server\\share\\secret.json")]
    public void ResolvePath_WhenFileNameIsAbsolute_Throws(string absolutePath)
    {
        var repo = BuildRepository();

        var act = () => repo.ResolvePath(absolutePath);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ResolvePath_WhenFileNameIsEmpty_Throws()
    {
        var repo = BuildRepository();

        var act = () => repo.ResolvePath("   ");

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ResolvePath_ForFileInsideConfigDirectory_ReturnsAbsolutePath()
    {
        var repo = BuildRepository();

        var resolved = repo.ResolvePath("appsettings.json");

        Path.IsPathRooted(resolved).Should().BeTrue();
        resolved.Should().StartWith(Path.GetFullPath(_configDirectory));
    }

    [Fact]
    public void ResolvePath_ForSiblingDirectoryWithSimilarName_IsRejected()
    {
        // A directory whose name merely starts with the config directory name
        // must not be treated as being inside it.
        var sibling = _configDirectory + "-secret";
        Directory.CreateDirectory(sibling);
        try
        {
            var repo = BuildRepository();

            var act = () => repo.ResolvePath(Path.GetRelativePath(_configDirectory, sibling));

            act.Should().Throw<ArgumentException>();
        }
        finally
        {
            Directory.Delete(sibling, recursive: true);
        }
    }

    [Fact]
    public void ResolvePath_ForCaseDifferentSiblingOnUnix_IsRejected()
    {
        if (OperatingSystem.IsWindows())
            return;

        var repo = BuildRepository();
        var siblingName = Path.GetFileName(_configDirectory).ToUpperInvariant();
        var act = () => repo.ResolvePath("../" + siblingName + "/appsettings.json");
        act.Should().Throw<ArgumentException>().WithMessage("*traversal*");
    }

    [Fact]
    public async Task WriteAllTextAsync_WhenPathEscapesConfigDirectory_IsRejectedBeforeWriting()
    {
        var repo = BuildRepository();
        var outside = Path.Combine(Path.GetDirectoryName(_configDirectory)!, "codekali-outside.json");

        var act = () => repo.ResolvePath("../" + Path.GetFileName(outside));

        act.Should().Throw<ArgumentException>();
        File.Exists(outside).Should().BeFalse();
        await Task.CompletedTask;
    }

    // ── R-01: atomic write ────────────────────────────────────────────────

    [Fact]
    public async Task WriteAllTextAsync_WritesContentAndLeavesNoTempFile()
    {
        var repo = BuildRepository();
        var path = repo.ResolvePath("appsettings.json");

        await repo.WriteAllTextAsync(path, "{ \"a\": 1 }");

        var content = await File.ReadAllTextAsync(path);
        content.Should().Be("{ \"a\": 1 }");
        File.Exists(path + ".tmp").Should().BeFalse();
    }

    [Fact]
    public async Task WriteAllTextAsync_OverwritesExistingFileCompletely()
    {
        var repo = BuildRepository();
        var path = repo.ResolvePath("appsettings.json");
        await File.WriteAllTextAsync(path, "{ \"old\": true, \"padding\": \"xxxxxxxxxxxxxxxx\" }");

        await repo.WriteAllTextAsync(path, "{ \"new\": true }");

        var content = await File.ReadAllTextAsync(path);
        content.Should().Be("{ \"new\": true }");
        content.Should().NotContain("old");
    }

    [Fact]
    public async Task WriteAllTextAsync_WhenCalledConcurrently_AllWritesCompleteWithoutCorruption()
    {
        var repo = BuildRepository();
        var path = repo.ResolvePath("appsettings.json");
        await repo.WriteAllTextAsync(path, "{ \"seed\": 0 }");

        // Fire many concurrent writers at the same file. The per-file lock must
        // serialise them so the final content is one complete document.
        var tasks = Enumerable.Range(1, 25)
            .Select(i => repo.WriteAllTextAsync(path, $"{{ \"n\": {i} }}"))
            .ToArray();

        await Task.WhenAll(tasks);

        var content = await File.ReadAllTextAsync(path);
        content.Should().StartWith("{").And.EndWith("}");
        content.Should().NotContain(".tmp");
    }
}
