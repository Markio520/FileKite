using FileAssistant.Core.Abstractions;

namespace FileAssistant.Infrastructure.Persistence;

public sealed class JsonSettingsStore(string path) : ISettingsStore
{
    public async Task<string?> ReadAsync()
    {
        try { return await File.ReadAllTextAsync(path).ConfigureAwait(false); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public async Task WriteAsync(string contents)
    {
        var target = Path.GetFullPath(path);
        try { await AtomicFile.WriteTextAsync(target, contents).ConfigureAwait(false); }
        catch (UnauthorizedAccessException error) { throw new SettingsFileWriteDeniedException(target, error); }
    }
}

public sealed class SettingsFileWriteDeniedException(string filePath, UnauthorizedAccessException inner)
    : UnauthorizedAccessException(inner.Message, inner)
{
    public string FilePath { get; } = filePath;
}
