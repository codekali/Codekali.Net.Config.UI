using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Models;
using Codekali.Net.Config.UI.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Codekali.Net.Config.UI.Tests;

/// <summary>
/// R-03: integration tests that verify a save → reload cycle leaves the
/// developer comments in the file untouched.
/// </summary>
public class CommentPreservationIntegrationTests : IDisposable
{
    private readonly string _configDirectory;

    public CommentPreservationIntegrationTests()
    {
        _configDirectory = Path.Combine(Path.GetTempPath(), "codekali-cmt-" + Guid.NewGuid().ToString("N"));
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

    private (AppSettingsService svc, ConfigUIOptions opts) BuildSut()
    {
        var opts = new ConfigUIOptions
        {
            ConfigDirectory = _configDirectory,
            EnableAuditLogging = true
        };

        var repo = new ConfigFileRepository(opts, NullLogger<ConfigFileRepository>.Instance);
        var audit = new AuditService(repo, opts, NullLogger<AuditService>.Instance);

        var svc = new AppSettingsService(repo, audit, opts, NullLogger<AppSettingsService>.Instance);
        return (svc, opts);
    }

    private static int CountComments(string text)
    {
        var count = 0;
        var inString = false;
        var i = 0;

        while (i < text.Length)
        {
            if (!inString && text[i] == '"')
            {
                inString = true;
                i++;
                continue;
            }

            if (inString)
            {
                if (text[i] == '\\') { i += 2; continue; }
                if (text[i] == '"') inString = false;
                i++;
                continue;
            }

            if (text[i] == '/' && i + 1 < text.Length)
            {
                if (text[i + 1] == '/')
                {
                    count++;
                    while (i < text.Length && text[i] != '\n') i++;
                    continue;
                }
                if (text[i + 1] == '*')
                {
                    count++;
                    i += 2;
                    while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/')) i++;
                    i += 2;
                    continue;
                }
            }

            i++;
        }

        return count;
    }

    [Fact]
    public async Task SaveRawJsonAsync_AfterUpdate_PreservesCommentCount()
    {
        const string fileName = "appsettings.json";
        const string original = """
            {
              // The connection string for the primary database.
              "ConnectionStrings": {
                "Default": "Server=localhost;Database=App"
              },

              /* Feature toggles. */
              "FeatureFlags": {
                "NewUi": true
              },

              // Legacy setting — remove after the migration.
              "Legacy": "value"
            }
            """;

        var path = Path.Combine(_configDirectory, fileName);
        await File.WriteAllTextAsync(path, original);

        var before = CountComments(original);
        before.Should().Be(3);

        var (svc, _) = BuildSut();

        var updated = original.Replace("\"NewUi\": true", "\"NewUi\": false");
        var result = await svc.SaveRawJsonAsync(fileName, updated);

        result.IsSuccess.Should().BeTrue();

        var after = await File.ReadAllTextAsync(path);
        CountComments(after).Should().Be(before);
        after.Should().Contain("The connection string for the primary database.");
        after.Should().Contain("Feature toggles.");
        after.Should().Contain("Legacy setting");
    }

    [Fact]
    public async Task UpdateEntryAsync_AfterValueChange_PreservesAllComments()
    {
        const string fileName = "appsettings.json";
        const string original = """
            {
              // Port the app listens on.
              "Urls": "http://localhost:5000",

              /* Database block. */
              "Database": {
                // Max pool size.
                "MaxPoolSize": 100
              }
            }
            """;

        var path = Path.Combine(_configDirectory, fileName);
        await File.WriteAllTextAsync(path, original);

        var (svc, _) = BuildSut();

        var result = await svc.UpdateEntryAsync(fileName, "Urls", "\"http://localhost:6000\"");

        result.IsSuccess.Should().BeTrue();

        var after = await File.ReadAllTextAsync(path);
        CountComments(after).Should().Be(CountComments(original));
        after.Should().Contain("Port the app listens on.");
        after.Should().Contain("Database block.");
        after.Should().Contain("Max pool size.");
        after.Should().Contain("6000");
    }

    [Fact]
    public async Task AddEntryAsync_AfterAddingKey_PreservesAllComments()
    {
        const string fileName = "appsettings.json";
        const string original = """
            {
              // Application title.
              "Title": "My App"
            }
            """;

        var path = Path.Combine(_configDirectory, fileName);
        await File.WriteAllTextAsync(path, original);

        var (svc, _) = BuildSut();

        var result = await svc.AddEntryAsync(fileName, "NewKey", "\"value\"");

        result.IsSuccess.Should().BeTrue();

        var after = await File.ReadAllTextAsync(path);
        CountComments(after).Should().Be(CountComments(original));
        after.Should().Contain("Application title.");
        after.Should().Contain("NewKey");
    }

    [Fact]
    public async Task DeleteEntryAsync_AfterDeletingKey_PreservesRemainingComments()
    {
        const string fileName = "appsettings.json";
        const string original = """
            {
              // Keep this comment.
              "Keep": "yes",

              // Remove this key.
              "Remove": "no"
            }
            """;

        var path = Path.Combine(_configDirectory, fileName);
        await File.WriteAllTextAsync(path, original);

        var (svc, _) = BuildSut();

        var result = await svc.DeleteEntryAsync(fileName, "Remove");

        result.IsSuccess.Should().BeTrue();

        var after = await File.ReadAllTextAsync(path);

        // The deleted key is gone and the surviving key keeps its comment.
        after.Should().NotContain("\"Remove\"");
        after.Should().Contain("\"Keep\"");
        after.Should().Contain("Keep this comment.");

        // The comment that documented the deleted key is left behind as an
        // orphan: the writer removes the property line but never deletes a
        // preceding comment, because a comment may be a section header that
        // applies to the following key. The file therefore stays valid JSON
        // and no comment belonging to a live key is lost.
        var parsed = JsonPatchHelper.ParseObject(after);
        parsed.Should().NotBeNull();
        parsed!.ContainsKey("Keep").Should().BeTrue();
        parsed.ContainsKey("Remove").Should().BeFalse();
    }
}
