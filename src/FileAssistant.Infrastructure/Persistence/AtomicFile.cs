using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace FileAssistant.Infrastructure.Persistence;

/// <summary>
/// Crash-safe atomic file replacement via unique hidden sibling temporary files with optional hardware flush.
/// </summary>
public static class AtomicFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void WriteStream(string targetPath, Action<FileStream> writer, bool durable = false)
    {
        var full = Path.GetFullPath(targetPath);
        var directory = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var options = durable ? FileOptions.WriteThrough : FileOptions.None;
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, options))
            {
                writer(stream);
                stream.Flush(flushToDisk: durable);
            }
            File.Move(temporary, full, overwrite: true);
        }
        finally
        {
            TryDeleteTemp(temporary);
        }
    }

    public static async Task WriteTextAsync(string targetPath, string contents, bool durable = false, CancellationToken token = default)
    {
        var full = Path.GetFullPath(targetPath);
        var directory = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var options = FileOptions.Asynchronous | (durable ? FileOptions.WriteThrough : FileOptions.None);
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, options))
            {
                var bytes = Utf8NoBom.GetBytes(contents);
                await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                if (durable) stream.Flush(flushToDisk: true);
                else await stream.FlushAsync(token).ConfigureAwait(false);
            }
            File.Move(temporary, full, overwrite: true);
        }
        finally
        {
            TryDeleteTemp(temporary);
        }
    }

    public static void WriteText(string targetPath, string contents, bool durable = false) =>
        WriteStream(targetPath, stream =>
        {
            using var writer = new StreamWriter(stream, Utf8NoBom, bufferSize: 16 * 1024, leaveOpen: true);
            writer.Write(contents);
            writer.Flush();
        }, durable);

    public static void WriteJson<T>(string targetPath, T value, JsonSerializerOptions? options = null, bool durable = false) =>
        WriteStream(targetPath, stream => JsonSerializer.Serialize(stream, value, options), durable);

    public static void WriteJson<T>(string targetPath, T value, JsonTypeInfo<T> jsonTypeInfo, bool durable = false) =>
        WriteStream(targetPath, stream => JsonSerializer.Serialize(stream, value, jsonTypeInfo), durable);

    private static void TryDeleteTemp(string temporary)
    {
        try { if (File.Exists(temporary)) File.Delete(temporary); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
