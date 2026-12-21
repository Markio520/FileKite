using System.Text.Json;
using System.Text.Json.Serialization;
using FileAssistant.Core.Presets;

namespace FileAssistant.Infrastructure.Persistence;

public sealed class BatchPresetStore(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        IgnoreReadOnlyProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        MaxDepth = 20
    };

    private readonly JsonSettingsStore storage = new(path);
    private readonly SemaphoreSlim gate = new(1, 1);

    public static string Serialize(BatchPreset preset) => JsonSerializer.Serialize(preset.Validate(), Json);

    public static BatchPreset Parse(string text)
    {
        if (text.Length > 1024 * 1024) throw new InvalidDataException();
        try { return JsonSerializer.Deserialize<BatchPreset>(text, Json)?.Validate() ?? throw new InvalidDataException(); }
        catch (JsonException error) { throw new InvalidDataException(null, error); }
    }

    public async Task<(IReadOnlyList<BatchPreset> Items, int Invalid)> LoadAsync()
    {
        var text = await storage.ReadAsync().ConfigureAwait(false);
        if (text == null) return ([], 0);
        var items = new List<BatchPreset>();
        var ids = new HashSet<Guid>();
        int invalid = 0;
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return ([], 1);
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                try
                {
                    var preset = Parse(entry.GetRawText());
                    if (!ids.Add(preset.Id)) invalid++;
                    else items.Add(preset);
                }
                catch (InvalidDataException) { invalid++; }
            }
        }
        catch (JsonException) { return ([], 1); }
        return (items, invalid);
    }

    public Task SaveAsync(BatchPreset preset) => UpdateAsync(preset.Id, preset.Validate());
    public Task RemoveAsync(Guid id) => UpdateAsync(id, null);

    public async Task<BatchPreset> ImportAsync(string source)
    {
        if (new FileInfo(source).Length > 1024 * 1024) throw new InvalidDataException();
        var imported = Parse(await File.ReadAllTextAsync(source).ConfigureAwait(false)) with { Id = Guid.NewGuid() };
        await SaveAsync(imported).ConfigureAwait(false);
        return imported;
    }

    public static async Task<string> ExportAsync(BatchPreset preset, string directory)
    {
        var text = Serialize(preset);
        var file = Path.Combine(directory, $"FileKite-{preset.Id:N}-{DateTime.Now:yyyyMMdd-HHmmssfff}.json");
        await using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(text).ConfigureAwait(false);
        return file;
    }

    private async Task UpdateAsync(Guid id, BatchPreset? replacement)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var (items, invalid) = await LoadAsync().ConfigureAwait(false);
            // Preserve unreadable and newer-version entries before repairing the catalog.
            if (invalid != 0) File.Copy(path, path + "." + Guid.NewGuid().ToString("N") + ".bak");
            var updated = items.Where(p => p.Id != id).ToList();
            if (replacement != null) updated.Insert(0, replacement);
            await storage.WriteAsync(JsonSerializer.Serialize(updated, Json)).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
}
