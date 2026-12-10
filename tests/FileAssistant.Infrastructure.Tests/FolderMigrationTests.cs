using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Windows;

namespace FileAssistant.Infrastructure.Tests;

public sealed class FolderMigrationTests : IDisposable
{
    private readonly string tempRoot;

    public FolderMigrationTests()
    {
        tempRoot = Path.Combine(Path.GetTempPath(), "fk-folder-migration-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);
    }

    public void Dispose()
    {
        try { FolderMigrationEngine.SafeDeleteTreeNoFollow(tempRoot); } catch { }
    }

    [Fact]
    public void NtfsJunction_CreateReadAndDeleteWithoutTouchingTarget()
    {
        var target = Path.Combine(tempRoot, "real-target");
        var link = Path.Combine(tempRoot, "junction-link");
        Directory.CreateDirectory(target);
        var sentinel = Path.Combine(target, "keep.txt");
        File.WriteAllText(sentinel, "precious-data");

        NtfsJunction.Create(link, target);

        Assert.True(NtfsJunction.IsJunction(link));
        Assert.True(NtfsJunction.TryReadTarget(link, out var resolved));
        Assert.Equal(Path.GetFullPath(target), resolved, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("precious-data", File.ReadAllText(Path.Combine(link, "keep.txt")));

        NtfsJunction.DeleteJunction(link);

        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(sentinel));
        Assert.Equal("precious-data", File.ReadAllText(sentinel));
    }

    [Fact]
    public async Task FolderMigrationEngine_EndToEndMigrateRepairAndRestore()
    {
        var profile = Path.Combine(tempRoot, "profile");
        var source = Path.Combine(tempRoot, "src-app-cache");
        var target = Path.Combine(tempRoot, "dst-migrated", "src-app-cache");
        Directory.CreateDirectory(Path.Combine(source, "sub", "empty-dir"));

        var fileA = Path.Combine(source, "readme.txt");
        var fileB = Path.Combine(source, "sub", "blob.bin");
        File.WriteAllText(fileA, "hello-filekite-migration");
        var rawBytes = new byte[65537];
        new Random(42).NextBytes(rawBytes);
        File.WriteAllBytes(fileB, rawBytes);
        File.SetAttributes(fileA, FileAttributes.ReadOnly);

        var engine = new FolderMigrationEngine(profile);

        // 1. Inspect
        var plan = await engine.InspectAsync(source, target, CancellationToken.None);
        Assert.True(plan.CanExecute);
        Assert.Equal(2, plan.FileCount);
        Assert.True(plan.TotalBytes >= rawBytes.Length);

        // 2. Migrate with SHA-256 verification + NTFS junction switch
        var migrateRes = await engine.MigrateAsync(source, target, progress: null, CancellationToken.None);
        Assert.True(migrateRes.Succeeded, migrateRes.Message);
        Assert.NotNull(migrateRes.Record);
        Assert.True(NtfsJunction.IsJunction(source));
        Assert.Equal(FolderMigrationHealth.Healthy, FolderMigrationEngine.CheckHealth(migrateRes.Record!));
        Assert.Equal("hello-filekite-migration", File.ReadAllText(Path.Combine(source, "readme.txt")));
        Assert.Equal(rawBytes, File.ReadAllBytes(Path.Combine(source, "sub", "blob.bin")));
        Assert.True(Directory.Exists(Path.Combine(source, "sub", "empty-dir")));
        Assert.Single(engine.LoadRecords());

        // 3. Simulate deleted junction -> RepairJunction
        NtfsJunction.DeleteJunction(source);
        Assert.Equal(FolderMigrationHealth.SourceMissing, FolderMigrationEngine.CheckHealth(migrateRes.Record!));
        var repairRes = engine.RepairJunction(migrateRes.Record!);
        Assert.True(repairRes.Succeeded, repairRes.Message);
        Assert.Equal(FolderMigrationHealth.Healthy, FolderMigrationEngine.CheckHealth(migrateRes.Record!));

        // 4. One-click lossless Restore back to original path
        var restoreRes = await engine.RestoreAsync(migrateRes.Record!, progress: null, CancellationToken.None);
        Assert.True(restoreRes.Succeeded, restoreRes.Message);
        Assert.False(NtfsJunction.IsJunction(source));
        Assert.True(Directory.Exists(source));
        Assert.False(Directory.Exists(target));
        Assert.Empty(engine.LoadRecords());
        Assert.Equal("hello-filekite-migration", File.ReadAllText(Path.Combine(source, "readme.txt")));
        Assert.Equal(rawBytes, File.ReadAllBytes(Path.Combine(source, "sub", "blob.bin")));
    }

    [Fact]
    public void TargetCreatedDuringScanIsNeverTreatedAsAnOwnedMigrationCopy()
    {
        var source = Directory.CreateDirectory(Path.Combine(tempRoot, "source")).FullName;
        var target = Path.Combine(tempRoot, "destination");
        File.WriteAllText(Path.Combine(source, "marker.txt"), "source");
        var engine = new FolderMigrationEngine(tempRoot);
        var result = engine.Migrate(source, target, new ProgressCallback(p =>
        {
            if (p.Stage != FolderMigrationStage.Scanning) return;
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "marker.txt"), "other writer");
        }), default);

        Assert.False(result.Succeeded);
        Assert.Equal("source", File.ReadAllText(Path.Combine(source, "marker.txt")));
        Assert.Equal("other writer", File.ReadAllText(Path.Combine(target, "marker.txt")));
    }

    [Fact]
    public void ContentsAddedAfterVerificationSurviveARolledBackSwitch()
    {
        var source = Directory.CreateDirectory(Path.Combine(tempRoot, "source")).FullName;
        var target = Path.Combine(tempRoot, "destination");
        File.WriteAllText(Path.Combine(source, "original.txt"), "original");
        var engine = new FolderMigrationEngine(tempRoot);
        var result = engine.Migrate(source, target, new ProgressCallback(p =>
        {
            if (p.Stage == FolderMigrationStage.Switching)
                File.WriteAllText(Path.Combine(source, "late.txt"), "added after verification");
        }), default);

        Assert.False(result.Succeeded);
        Assert.Equal("added after verification", File.ReadAllText(Path.Combine(source, "late.txt")));
        Assert.False(Directory.Exists(target));
        Assert.Empty(engine.LoadRecords());
    }

    [Fact]
    public void RestoreRebasesInternalJunctionToFinalPathAndRefusesLinkedCleanupRoot()
    {
        var source = Directory.CreateDirectory(Path.Combine(tempRoot, "source")).FullName;
        var target = Path.Combine(tempRoot, "destination");
        var child = Directory.CreateDirectory(Path.Combine(source, "child")).FullName;
        var alias = Path.Combine(source, "alias");
        File.WriteAllText(Path.Combine(child, "body.txt"), "preserve");
        NtfsJunction.Create(alias, child);
        Assert.False(FolderMigrationEngine.SafeDeleteTreeNoFollow(alias));
        Assert.Equal("preserve", File.ReadAllText(Path.Combine(alias, "body.txt")));

        var engine = new FolderMigrationEngine(tempRoot);
        var moved = engine.Migrate(source, target, null, default);
        Assert.True(moved.Succeeded, moved.Message);
        var restored = engine.Restore(moved.Record!, null, default);
        Assert.True(restored.Succeeded, restored.Message);
        Assert.True(NtfsJunction.TryReadTarget(alias, out var nested));
        Assert.Equal(child, nested, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("preserve", File.ReadAllText(Path.Combine(alias, "body.txt")));
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void ChecksumFailureDiscardsOnlyTheMigrationCopy()
    {
        var source = Directory.CreateDirectory(Path.Combine(tempRoot, "source")).FullName;
        var target = Path.Combine(tempRoot, "destination");
        File.WriteAllText(Path.Combine(source, "original.txt"), "original");
        var engine = new FolderMigrationEngine(tempRoot);

        var result = engine.Migrate(source, target, new ProgressCallback(p =>
        {
            if (p.Stage == FolderMigrationStage.Copying && p.CompletedFiles == p.TotalFiles)
                File.WriteAllText(Path.Combine(target, "original.txt"), "modified");
        }), default);

        Assert.False(result.Succeeded);
        Assert.Contains("SHA-256", result.Message);
        Assert.Equal("original", File.ReadAllText(Path.Combine(source, "original.txt")));
        Assert.False(Directory.Exists(target));
        Assert.Empty(engine.LoadRecords());
    }

    [Fact]
    public void AlternateDataStreamStopsMigrationBeforeSourceDeletion()
    {
        var source = Directory.CreateDirectory(Path.Combine(tempRoot, "source")).FullName;
        var target = Path.Combine(tempRoot, "destination");
        var file = Path.Combine(source, "original.txt");
        File.WriteAllText(file, "original");
        File.WriteAllText(file + ":metadata", "additional data");

        var result = new FolderMigrationEngine(tempRoot).Migrate(source, target, null, default);

        Assert.False(result.Succeeded);
        Assert.Contains("备用数据流", result.Message);
        Assert.Equal("original", File.ReadAllText(file));
        Assert.Equal("additional data", File.ReadAllText(file + ":metadata"));
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void InvalidLedgerDoesNotGetOverwrittenAndMigrationRollsBack()
    {
        var source = Directory.CreateDirectory(Path.Combine(tempRoot, "source")).FullName;
        var target = Path.Combine(tempRoot, "destination");
        var ledger = Path.Combine(tempRoot, "folder-migrations.json");
        File.WriteAllText(ledger, "{ damaged ledger }");
        File.WriteAllText(Path.Combine(source, "original.txt"), "original");

        var result = new FolderMigrationEngine(tempRoot).Migrate(source, target, null, default);
        Assert.False(result.Succeeded);
        Assert.False(NtfsJunction.IsJunction(source));
        Assert.Equal("original", File.ReadAllText(Path.Combine(source, "original.txt")));
        Assert.Equal("{ damaged ledger }", File.ReadAllText(ledger));
        Assert.False(Directory.Exists(target));
    }

    private sealed class ProgressCallback(Action<FolderMigrationProgress> callback) : IProgress<FolderMigrationProgress>
    {
        public void Report(FolderMigrationProgress value) => callback(value);
    }
}
