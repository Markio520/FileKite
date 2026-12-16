using System.Text.Json;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Core.Settings;

namespace FileAssistant.Infrastructure.FileSystem;

/// <summary>
/// Persists lossless folder migration records in the FileKite profile directory.
/// Uses atomic temp-file replacement to prevent ledger corruption on crash.
/// </summary>
public sealed class FolderMigrationStore
{
    private readonly string filePath;
    private readonly object gate = new();

    public FolderMigrationStore(string profileDirectory)
    {
        filePath = Path.Combine(profileDirectory, "folder-migrations.json");
    }

    public IReadOnlyList<FolderMigrationRecord> Load()
    {
        lock (gate)
        {
            try
            {
                return ReadLocked().OrderByDescending(r => r.MigratedAt).ToArray();
            }
            catch
            {
                return [];
            }
        }
    }

    public void AddOrUpdate(FolderMigrationRecord record)
    {
        lock (gate)
        {
            using var writer = new Persistence.ProfileWriteLock(filePath);
            var list = ReadLocked().Where(r => !string.Equals(r.Id, record.Id, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(r.SourcePath, record.SourcePath, StringComparison.OrdinalIgnoreCase)).ToList();
            list.Insert(0, record);
            WriteLocked(list);
        }
    }

    public bool Remove(string id)
    {
        lock (gate)
        {
            using var writer = new Persistence.ProfileWriteLock(filePath);
            var current = ReadLocked();
            var next = current.Where(r => !string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)).ToList();
            if (next.Count == current.Length) return false;
            WriteLocked(next);
            return true;
        }
    }

    private FolderMigrationRecord[] ReadLocked()
    {
        try
        {
            var json = File.ReadAllText(filePath);
            return JsonSerializer.Deserialize(json, FolderMigrationJsonContext.Default.FolderMigrationRecordArray)
                ?? throw new JsonException("迁移台账为空，已停止写入。");
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    private void WriteLocked(List<FolderMigrationRecord> records) =>
        Persistence.AtomicFile.WriteJson(filePath, records, FolderMigrationJsonContext.Default.ListFolderMigrationRecord, durable: true);
}
