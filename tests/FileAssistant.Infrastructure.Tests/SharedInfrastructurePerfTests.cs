using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Persistence;

namespace FileAssistant.Infrastructure.Tests;

public sealed class SharedInfrastructurePerfTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "fk-infra-perf-" + Guid.NewGuid().ToString("N"));

    public SharedInfrastructurePerfTests() => Directory.CreateDirectory(tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
    }

    [Fact]
    public async Task NamingJournalSession_AppendsDeltasAndCompactsCleanlyForUndo()
    {
        var workDir = Directory.CreateDirectory(Path.Combine(tempDir, "batch")).FullName;
        var journalDir = Path.Combine(tempDir, "journals");
        var paths = new List<string>(64);
        for (int i = 0; i < 64; i++)
        {
            var file = Path.Combine(workDir, $"raw_{i:D3}.txt");
            await File.WriteAllTextAsync(file, $"payload-{i}");
            paths.Add(file);
        }

        var service = new NamingService(journalDir);
        var plan = await service.PlanAsync(
            new NamingRequest(NamingMode.Rename, paths, new NamingRules(Pattern: "item_{n}", Digits: 3), NamingConflict.Block),
            CancellationToken.None);

        var report = await service.ExecuteAsync(plan, null, CancellationToken.None);
        Assert.Equal(64, report.Items.Count(x => x.Outcome == NamingOutcome.Success));
        // Compacted snapshot cleans up the transient .jsonl delta log
        Assert.Empty(Directory.GetFiles(journalDir, "*.jsonl"));
        var history = await service.RecoveriesAsync(CancellationToken.None);
        var record = Assert.Single(history);
        Assert.Equal(128, record.Remaining); // 2-phase transactional rename (64 stage + 64 commit)

        await service.RestoreAsync(record.Id, CancellationToken.None);
        Assert.True(File.Exists(paths[0]));
        Assert.True(File.Exists(paths[63]));
    }

    [Fact]
    public void AtomicFile_WritesSourceGeneratedJsonAtomicallyWithoutLeftoverTempFiles()
    {
        var target = Path.Combine(tempDir, "ledger.json");
        var records = new List<FolderMigrationRecord>
        {
            new("id-1", @"C:\Apps\Cache", @"D:\Migrated\Cache", 65536, 12, DateTimeOffset.UtcNow, "test")
        };

        AtomicFile.WriteJson(target, records, FolderMigrationJsonContext.Default.ListFolderMigrationRecord, durable: false);
        Assert.True(File.Exists(target));
        Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

        var store = new FolderMigrationStore(tempDir);
        store.AddOrUpdate(records[0]);
        Assert.Single(store.Load());
    }

    [Fact]
    public void ExplorerWheelSelection_ReturnsEmptyForNullHandleSafely()
    {
        Assert.Empty(FileAssistant.Infrastructure.Windows.ExplorerWheelSelection.Read(0));
    }
}
