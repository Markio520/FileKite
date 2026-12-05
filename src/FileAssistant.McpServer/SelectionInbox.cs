using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FileAssistant.McpServer;

// Writes are per submission. Two windows or two instances of the same CLI cannot overwrite each other's replies.
internal sealed class SelectionInbox(WorkbenchProfile profile, string clientName, string sessionId)
{
    private readonly string directory = Path.Combine(profile.ProfileDirectory, "McpSelections",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clientName))));
    private static readonly TimeSpan Retention = TimeSpan.FromDays(1);

    public void Save(string selectionId, string json)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{sessionId}.{DateTime.UtcNow.Ticks:D19}.{selectionId}.json");
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, json, new UTF8Encoding(false));
            File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow - Retention) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Retention is best effort. The new ticket has already been committed.
        }
    }

    public object Read(string? requestedSession, string? requestedSelection)
    {
        foreach (var id in new[] { requestedSession, requestedSelection })
            if (id != null && !Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Invalid FileKite recovery ID.");
        var target = requestedSession ?? sessionId;
        var recent = Directory.Exists(directory)
            ? new DirectoryInfo(directory).EnumerateFiles("*.json").Where(f => f.LastWriteTimeUtc >= DateTime.UtcNow - Retention)
                .Select(f => (file: f, parts: Path.GetFileNameWithoutExtension(f.Name).Split('.')))
                .Where(r => r.parts.Length == 3).OrderByDescending(r => r.parts[1], StringComparer.Ordinal).ToArray() : [];
        var matches = recent.Where(r => r.parts[0] == target).ToArray();
        var entry = matches.FirstOrDefault(r => requestedSelection == null || r.parts[2] == requestedSelection);
        if (entry.file != null)
        {
            using var data = JsonDocument.Parse(File.ReadAllBytes(entry.file.FullName));
            return new
            {
                available = true, selection = data.RootElement.Clone(), selectionIds = matches.Select(r => r.parts[2]).ToArray(),
                profile.ProfileDirectory, profile.DefaultProfileDirectory, profile.ProfileMismatch
            };
        }
        // An explicit ticket is needed before releasing another session's paths.
        return new
        {
            available = false, sessionId = target, sessions = recent.Select(r => r.parts[0]).Distinct().Take(32).ToArray(),
            profile.ProfileDirectory, profile.DefaultProfileDirectory, profile.ProfileMismatch
        };
    }
}
