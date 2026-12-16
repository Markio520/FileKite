using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Features.FileCollections;
using FileAssistant.Core.Features.Organize;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Cleanup;
using FileAssistant.Infrastructure.Engines;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Persistence;
using FileAssistant.Indexing;

namespace FileAssistant.McpServer;

internal sealed partial class WorkbenchTools(string profile)
{
    private readonly Lock gate = new();
    private readonly NamingService naming = new(Path.Combine(profile, "McpWorkbench", "RenameRecovery"));
    private readonly CopyService copying = new(Path.Combine(profile, "McpWorkbench", "CopyRecovery"));
    private readonly PathEvidence evidence = new(profile);
    private readonly JsonFileCollectionStore basket = new(Path.Combine(profile, "McpWorkbench", "staging.json"));
    private readonly IndexCatalog indexes = new(Path.Combine(profile, "Indexes"));
    private readonly string mutexName = @"Local\FileKite.AiBasket." + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)).ToUpperInvariant())));
    private static readonly StringComparer PathsComparer = StringComparer.OrdinalIgnoreCase;
    private WorkbenchBatch? current, lastRun;
    public object? LatestBatchPlan
    {
        get
        {
            if (!gate.TryEnter()) return null;
            try { return current?.View(); }
            finally { gate.Exit(); }
        }
    }

    public object Call(string name, JsonElement args, CancellationToken token = default)
    {
        WorkbenchCatalog.Validate(name, args);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            return name switch
            {
                "filekite_staging" => Stage(args),
                "filekite_batch_preview" => Preview(args, token),
                "filekite_batch_execute" => Execute(args, token),
                "filekite_batch_undo" => Undo(args, token),
                "filekite_batch_status" => BatchStatus(args),
                "filekite_clean_residue" => CleanResidue(args, token),
                "filekite_cleanup_scan" => Scan(args, token),
                "filekite_quicklook" => QuickLook(args, token),
                "filekite_space_growth" => Growth(args, token),
                "filekite_folder_migrate" => Migrate(args, token),
                "filekite_shred_paths" => Shred(args, token),
                "filekite_unlock" => Unlock(args, token),
                _ => throw new ArgumentException("Unknown workbench tool.")
            };
        }
    }

    private static string? Str(JsonElement args, string name, string? fallback = null) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value)
            ? value.GetString() ?? throw new ArgumentException("Expected string: " + name) : fallback;
    private static bool Confirmed(JsonElement args) => args.TryGetProperty("confirmed", out var value) && value.GetBoolean();

    private static string[] Paths(JsonElement args)
    {
        var array = args.GetProperty("paths");
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() is < 1 or > 100)
            throw new ArgumentException("Specify between 1 and 100 paths.");
        return array.EnumerateArray().Select(value => CleanupPathPolicy.Normalize(value.GetString() ?? ""))
            .Distinct(PathsComparer).ToArray();
    }

    private FileCollection WithBasket(Action<FileCollection>? change = null)
    {
        using var mutex = new Mutex(false, mutexName);
        try
        {
            try { if (!mutex.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("Staging is busy."); }
            catch (AbandonedMutexException) { /* The atomic JSON store retains the last complete snapshot. */ }
            var load = basket.LoadAsync(default).GetAwaiter().GetResult();
            if (!load.CanSave || load.Snapshot is null && load.Message is not null) throw new IOException(load.Message);
            var collection = load.Snapshot is null ? new FileCollection() : FileCollection.Restore(load.Snapshot);
            if (change is not null)
            {
                change(collection);
                basket.SaveAsync(collection.Snapshot(), default).GetAwaiter().GetResult();
            }
            return collection;
        }
        finally { try { mutex.ReleaseMutex(); } catch (ApplicationException) { } }
    }

    private object Stage(JsonElement args)
    {
        var action = Str(args, "action");
        var paths = action is "add" or "remove" ? Paths(args) : [];
        var collection = action switch
        {
            "list" => WithBasket(),
            "add" => WithBasket(c => c.AddFiles(Guid.Empty, paths.Select(ReadReference).ToArray())),
            "remove" => WithBasket(c => c.Remove([], c.Entries.Where(e => paths.Contains(e.File.FullPath, PathsComparer)).Select(e => e.Id).ToArray())),
            "clear" => WithBasket(c => c.ClearFiles(Guid.Empty)),
            _ => throw new ArgumentException("Unknown staging action.")
        };
        using var sizeBudget = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
        var locations = collection.Entries.Any(e => e.File.IsFolder) ? indexes.List(_ => { }) : [];
        var items = collection.Entries.Select(entry => new
        {
            path = entry.File.FullPath, name = Path.GetFileName(entry.File.FullPath) is { Length: > 0 } n ? n : entry.File.FullPath,
            kind = entry.Error is not null ? "missing" : entry.File.IsFolder ? "directory" : "file",
            sizeBytes = entry.Error is not null ? null : entry.File.IsFolder ? FolderBytes(entry.File, locations, sizeBudget.Token) : entry.File.Size,
            modifiedUtc = entry.File.Modified, message = entry.Error
        }).ToArray();
        var folders = items.Where(i => i.kind == "directory" && i.sizeBytes.HasValue).Select(i => i.path).ToHashSet(PathsComparer);
        var folderLookup = folders.GetAlternateLookup<ReadOnlySpan<char>>();
        long totalBytes = 0;
        foreach (var item in items)
        {
            if (item.sizeBytes is not long bytes) continue;
            var parent = Path.GetDirectoryName(item.path.AsSpan());
            while (!parent.IsEmpty && !folderLookup.Contains(parent)) parent = Path.GetDirectoryName(parent);
            if (parent.IsEmpty) totalBytes = checked(totalBytes + bytes);
        }
        return new { items, count = items.Length, totalBytes, unknownSizes = items.Count(i => i.sizeBytes is null) };
    }

    private long? FolderBytes(SearchFile folder, IReadOnlyList<IndexInfo> locations, CancellationToken token)
    {
        if (folder.IsReparsePoint || token.IsCancellationRequested) return null;
        try
        {
            var info = locations.Where(i => i.HasFullSnapshot && IndexStore.Within(folder.FullPath, i.Root)).MaxBy(i => i.Root.Length);
            if (info is not null && indexes.ForRoot(info.Root).ReadDirectoryLogicalBytes(info, folder.FullPath, token) is { } indexed)
                return indexed;
            using var live = new SpaceScanner().Scan(folder.FullPath, null, token);
            return live.IsPartial ? null : live.Entries[0].LogicalBytes;
        }
        catch (Exception e) when (SpaceScanner.IsFileError(e) || e is OperationCanceledException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        { return null; }
    }

    private static SearchFile ReadReference(string path)
    {
        CleanupPathPolicy.CheckAncestors(path);
        using var handle = SpaceFileMetadata.Open(path);
        var data = SpaceFileMetadata.Read(handle);
        return SearchFile.FromAttributes(path, data.Stamp.Attributes, data.Stamp.IsDirectory ? null : data.Length,
            DateTime.FromFileTimeUtc(data.Stamp.Modified));
    }

    private void RemapStage(IReadOnlyList<PathChange> changes)
    {
        if (changes.Count == 0) return;
        WithBasket(collection =>
        {
            var snapshot = FileCollection.Remap(collection.Snapshot(), changes, []);
            collection.ClearFiles(Guid.Empty);
            collection.AddFiles(Guid.Empty, snapshot.Entries.Select(e => e.File));
        });
    }

    private LocalFileProcessingService Converter(Action<string, FileStamp>? converted = null)
    {
        var preferences = new AppPreferences(new JsonSettingsStore(Path.Combine(profile, "settings-v6.json")));
        preferences.LoadAsync().GetAwaiter().GetResult();
        return new(EnginePaths.Installed with { ManagedEnginesDirectory = Path.Combine(profile, "Engines"),
            CacheDirectory = Path.Combine(profile, "McpWorkbench", "Previews"), Preferences = () => preferences.Current }, convertedOutput: converted);
    }
}
