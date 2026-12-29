using System.Text.Json;
using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Models;
using Codekali.Net.Config.UI.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Codekali.Net.Config.UI.Tests;

/// <summary>
/// Tests for R-11 (audit log trimming and date-range filtering) and
/// R-05 (backup retention policy).
/// </summary>
public class RetentionAndAuditTests : IDisposable
{
    private readonly string _configDirectory;

    public RetentionAndAuditTests()
    {
        _configDirectory = Path.Combine(Path.GetTempPath(), "codekali-ret-" + Guid.NewGuid().ToString("N"));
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

    private (ConfigFileRepository repo, ConfigUIOptions opts) BuildRepo(ConfigUIOptions? options = null)
    {
        var opts = options ?? new ConfigUIOptions { ConfigDirectory = _configDirectory };
        var repo = new ConfigFileRepository(opts, NullLogger<ConfigFileRepository>.Instance);
        return (repo, opts);
    }

    // ── R-11: audit log trimming ──────────────────────────────────────────

    [Fact]
    public async Task InvalidAuditFile_IsPreservedDuringStreamingWrite()
    {
        var (repo, options) = BuildRepo();
        options.EnableAuditLogging = true;
        var audit = new AuditService(repo, options, NullLogger<AuditService>.Instance);
        var path = Path.Combine(_configDirectory, "appsettings.json.audit.json");
        await File.WriteAllTextAsync(path, "[{");
        await audit.RecordAsync("appsettings.json", AuditOperation.Update, "Key", "a", "b");
        Assert.Equal("[{", await File.ReadAllTextAsync(path));
        Assert.Single(Directory.GetFiles(_configDirectory));
    }

    [Fact]
    public async Task RecordAsync_WhenLogExceedsMax_TrimsOldestEntries()
    {
        var opts = new ConfigUIOptions
        {
            ConfigDirectory = _configDirectory,
            EnableAuditLogging = true,
            MaxAuditLogEntries = 3
        };
        var (repo, _) = BuildRepo(opts);
        var audit = new AuditService(repo, opts, NullLogger<AuditService>.Instance);

        for (var i = 0; i < 10; i++)
            await audit.RecordAsync("appsettings.json", AuditOperation.Update, $"Key{i}", "old", "new");

        var entries = await audit.GetEntriesAsync("appsettings.json");

        entries.IsSuccess.Should().BeTrue();
        entries.Value.Should().HaveCount(3);

        // Newest first — the last three keys recorded are the ones kept.
        entries.Value!.Select(e => e.KeyPath)
            .Should().ContainInOrder("Key9", "Key8", "Key7");
    }

    [Fact]
    public async Task RecordAsync_WhenMaxIsZero_DoesNotTrim()
    {
        var opts = new ConfigUIOptions
        {
            ConfigDirectory = _configDirectory,
            EnableAuditLogging = true,
            MaxAuditLogEntries = 0
        };
        var (repo, _) = BuildRepo(opts);
        var audit = new AuditService(repo, opts, NullLogger<AuditService>.Instance);

        for (var i = 0; i < 5; i++)
            await audit.RecordAsync("appsettings.json", AuditOperation.Update, $"Key{i}", "old", "new");

        var entries = await audit.GetEntriesAsync("appsettings.json");
        entries.Value.Should().HaveCount(5);
    }

    [Fact]
    public async Task GetEntriesAsync_WithDateRange_FiltersEntries()
    {
        var opts = new ConfigUIOptions
        {
            ConfigDirectory = _configDirectory,
            EnableAuditLogging = true
        };
        var (repo, _) = BuildRepo(opts);
        var audit = new AuditService(repo, opts, NullLogger<AuditService>.Instance);

        await audit.RecordAsync("appsettings.json", AuditOperation.Update, "Before", "a", "b");
        await Task.Delay(50);

        // Capture the cutoff *between* the two records so the split is unambiguous.
        var cutoff = DateTimeOffset.UtcNow;
        await Task.Delay(50);

        await audit.RecordAsync("appsettings.json", AuditOperation.Update, "After", "a", "b");

        var recent = await audit.GetEntriesAsync("appsettings.json", cutoff, null);
        recent.IsSuccess.Should().BeTrue();
        recent.Value.Should().OnlyContain(e => e.KeyPath == "After");

        var old = await audit.GetEntriesAsync("appsettings.json", null, cutoff);
        old.Value.Should().OnlyContain(e => e.KeyPath == "Before");

        var all = await audit.GetEntriesAsync("appsettings.json", null, null);
        all.Value.Should().HaveCount(2);
    }

    // ── R-05: backup retention ────────────────────────────────────────────

    [Fact]
    public async Task CreateBackupAsync_WhenMaxBackupsPerFileExceeded_PrunesOldest()
    {
        const string fileName = "appsettings.json";
        var path = Path.Combine(_configDirectory, fileName);
        await File.WriteAllTextAsync(path, "{ \"a\": 1 }");

        var opts = new ConfigUIOptions
        {
            ConfigDirectory = _configDirectory,
            MaxBackupsPerFile = 3,
            BackupRetentionDays = 0   // disable age-based expiry for this test
        };
        var (repo, _) = BuildRepo(opts);
        var backup = new BackupService(repo, opts, NullLogger<BackupService>.Instance);

        for (var i = 0; i < 6; i++)
        {
            await backup.CreateBackupAsync(fileName);
            // Ensure distinct timestamps so each backup gets its own name.
            await Task.Delay(1100);
        }

        var backups = await backup.ListBackupsAsync(fileName);
        backups.IsSuccess.Should().BeTrue();
        backups.Value.Should().HaveCount(3);
    }

    [Fact]
    public async Task CreateBackupAsync_WhenRetentionDisabled_KeepsAllBackups()
    {
        const string fileName = "appsettings.json";
        var path = Path.Combine(_configDirectory, fileName);
        await File.WriteAllTextAsync(path, "{ \"a\": 1 }");

        var opts = new ConfigUIOptions
        {
            ConfigDirectory = _configDirectory,
            MaxBackupsPerFile = 0,     // disabled
            BackupRetentionDays = 0    // disabled
        };
        var (repo, _) = BuildRepo(opts);
        var backup = new BackupService(repo, opts, NullLogger<BackupService>.Instance);

        for (var i = 0; i < 3; i++)
        {
            await backup.CreateBackupAsync(fileName);
            await Task.Delay(1100);
        }

        var backups = await backup.ListBackupsAsync(fileName);
        backups.Value.Should().HaveCount(3);
    }

    // ── R-11: audit log rotation ──────────────────────────────────────────

    [Fact]
    public async Task RecordAsync_WhenTheLogIsFromAPreviousDay_ArchivesIt()
    {
        var opts = new ConfigUIOptions
        {
            ConfigDirectory = _configDirectory,
            EnableAuditLogging = true
        };
        var (repo, _) = BuildRepo(opts);

        // Seed an active log whose entries are stamped yesterday, as a process
        // that ran yesterday and exited would have left behind.
        var yesterday = DateTimeOffset.UtcNow.AddDays(-1);
        var logPath = Path.Combine(_configDirectory, "appsettings.json.audit.json");
        await File.WriteAllTextAsync(logPath, JsonSerializer.Serialize(new[]
        {
            new AuditEntry
            {
                Timestamp = yesterday,
                Operation = AuditOperation.Update,
                KeyPath = "YesterdayKey",
                OldValue = "a",
                NewValue = "b",
                Environment = "Base"
            }
        }));

        var audit = new AuditService(repo, opts, NullLogger<AuditService>.Instance);
        await audit.RecordAsync("appsettings.json", AuditOperation.Update, "TodayKey", "c", "d");

        // Yesterday's entry must have been archived, not adopted into today's log.
        var archivePath = Path.Combine(
            _configDirectory, $"appsettings.json.audit.{yesterday:yyyy-MM-dd}.jsonl");
        File.Exists(archivePath).Should().BeTrue();

        var archived = File.ReadAllText(archivePath);
        archived.Should().Contain("YesterdayKey");

        var entries = await audit.GetEntriesAsync("appsettings.json");
        entries.Value.Should().NotContain(e => e.KeyPath == "YesterdayKey");
        entries.Value.Should().Contain(e => e.KeyPath == "TodayKey");
    }

    [Fact]
    public async Task RecordAsync_WhenTheLogIsFromToday_DoesNotArchive()
    {
        var opts = new ConfigUIOptions
        {
            ConfigDirectory = _configDirectory,
            EnableAuditLogging = true
        };
        var (repo, _) = BuildRepo(opts);
        var audit = new AuditService(repo, opts, NullLogger<AuditService>.Instance);

        await audit.RecordAsync("appsettings.json", AuditOperation.Update, "Key1", "a", "b");
        await audit.RecordAsync("appsettings.json", AuditOperation.Update, "Key2", "c", "d");

        Directory.GetFiles(_configDirectory, "*.audit.*.jsonl").Should().BeEmpty();

        var entries = await audit.GetEntriesAsync("appsettings.json");
        entries.Value.Should().HaveCount(2);
    }

    [Fact]
    public async Task Rotation_WritesOneJsonObjectPerLine()
    {
        var opts = new ConfigUIOptions
        {
            ConfigDirectory = _configDirectory,
            EnableAuditLogging = true
        };
        var (repo, _) = BuildRepo(opts);

        var yesterday = DateTimeOffset.UtcNow.AddDays(-1);
        var logPath = Path.Combine(_configDirectory, "appsettings.json.audit.json");
        await File.WriteAllTextAsync(logPath, JsonSerializer.Serialize(new[]
        {
            new AuditEntry
            {
                Timestamp = yesterday,
                Operation = AuditOperation.Update,
                KeyPath = "K1",
                OldValue = "a",
                NewValue = "b",
                Environment = "Base"
            },
            new AuditEntry
            {
                Timestamp = yesterday,
                Operation = AuditOperation.Delete,
                KeyPath = "K2",
                OldValue = "c",
                NewValue = null,
                Environment = "Base"
            }
        }));

        var audit = new AuditService(repo, opts, NullLogger<AuditService>.Instance);
        await audit.RecordAsync("appsettings.json", AuditOperation.Update, "Today", "e", "f");

        var archivePath = Path.Combine(
            _configDirectory, $"appsettings.json.audit.{yesterday:yyyy-MM-dd}.jsonl");
        File.Exists(archivePath).Should().BeTrue();

        // The archive is documented as JSON Lines -- one entry per line, so it
        // can be streamed or piped into a log shipper without loading the
        // whole file. Each line must therefore be a complete JSON object.
        var lines = File.ReadAllLines(archivePath).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        lines.Should().HaveCount(2);
        foreach (var line in lines)
        {
            line.Should().StartWith("{").And.EndWith("}");
            // Parses as a single self-contained JSON object.
            var action = () => JsonDocument.Parse(line);
            action.Should().NotThrow();
        }
    }

    [Fact]
    public async Task RecordAsync_WritesTheOperationAsAStringNotANumber()
    {
        var opts = new ConfigUIOptions
        {
            ConfigDirectory = _configDirectory,
            EnableAuditLogging = true
        };
        var (repo, _) = BuildRepo(opts);
        var audit = new AuditService(repo, opts, NullLogger<AuditService>.Instance);

        await audit.RecordAsync("appsettings.json", AuditOperation.Update, "Key1", "a", "b");

        var raw = await File.ReadAllTextAsync(
            Path.Combine(_configDirectory, "appsettings.json.audit.json"));

        // The operation must be a name, not a number: a numeric value binds the
        // enum member order to the file, so reordering the enum would silently
        // reinterpret historical records.
        raw.Should().Contain("\"Operation\": \"Update\"");
        raw.Should().NotContain("\"Operation\": 1");
    }

    [Fact]
    public async Task RecordAsync_CanStillReadAnExistingLogThatStoredTheOperationAsANumber()
    {
        var opts = new ConfigUIOptions
        {
            ConfigDirectory = _configDirectory,
            EnableAuditLogging = true
        };
        var (repo, _) = BuildRepo(opts);

        // A log written before the format change, with the operation as a
        // number. Dated today so it is not rotated away as a previous day's log.
        var logPath = Path.Combine(_configDirectory, "appsettings.json.audit.json");
        var legacyJson = JsonSerializer.Serialize(new[]
        {
            new AuditEntry
            {
                Timestamp = DateTimeOffset.UtcNow,
                Operation = AuditOperation.Update,
                KeyPath = "LegacyKey",
                OldValue = "a",
                NewValue = "b",
                Environment = "Base"
            }
        }).Replace("\"Operation\": \"Update\"", "\"Operation\": 1");

        await File.WriteAllTextAsync(logPath, legacyJson);

        var audit = new AuditService(repo, opts, NullLogger<AuditService>.Instance);
        await audit.RecordAsync("appsettings.json", AuditOperation.Update, "NewKey", "c", "d");

        // The legacy entry must survive the rewrite -- existing audit logs
        // have to keep working across the format change.
        var entries = await audit.GetEntriesAsync("appsettings.json");
        entries.Value.Should().Contain(e => e.KeyPath == "LegacyKey" && e.Operation == AuditOperation.Update);
        entries.Value.Should().Contain(e => e.KeyPath == "NewKey");
    }

    [Fact]
    public async Task RecordAsync_WhenAnArchiveForThatDayAlreadyExists_AppendsWithoutDuplicating()
    {
        var opts = new ConfigUIOptions
        {
            ConfigDirectory = _configDirectory,
            EnableAuditLogging = true
        };
        var (repo, _) = BuildRepo(opts);

        var yesterday = DateTimeOffset.UtcNow.AddDays(-1);
        var archivePath = Path.Combine(
            _configDirectory, $"appsettings.json.audit.{yesterday:yyyy-MM-dd}.jsonl");

        // An archive for yesterday already exists.
        await File.WriteAllTextAsync(archivePath, string.Empty);

        var logPath = Path.Combine(_configDirectory, "appsettings.json.audit.json");
        await File.WriteAllTextAsync(logPath, JsonSerializer.Serialize(new[]
        {
            new AuditEntry
            {
                Timestamp = yesterday,
                Operation = AuditOperation.Update,
                KeyPath = "K1",
                OldValue = "a",
                NewValue = "b",
                Environment = "Base"
            }
        }));

        var audit = new AuditService(repo, opts, NullLogger<AuditService>.Instance);
        await audit.RecordAsync("appsettings.json", AuditOperation.Update, "Today", "e", "f");

        // The day's entries must be preserved in the archive rather than
        // skipped, and a repeated rotation must not duplicate them.
        var lines = File.ReadAllLines(archivePath).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        lines.Should().HaveCount(1);
        lines[0].Should().Contain("K1");
    }
}
