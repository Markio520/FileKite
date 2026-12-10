using System.Text;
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

    public Task WriteAsync(string contents) => AtomicFile.WriteTextAsync(path, contents);
}
