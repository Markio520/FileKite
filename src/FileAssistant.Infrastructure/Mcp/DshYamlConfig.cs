using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FileAssistant.Infrastructure.Mcp;

internal static class DshYamlConfig
{
    private static readonly JsonSerializerOptions JsonStringOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static (string Content, bool ReplacedExisting) Upsert(string existingContent, string executablePath, string profileDirectory)
    {
        var lineEnding = existingContent.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var normalized = existingContent.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (normalized.EndsWith('\n')) normalized = normalized[..^1];
        var lines = normalized.Length == 0 ? new List<string>() : normalized.Split('\n').ToList();

        // Check if an existing `- id: mcp-filekite` block exists and replace it preserving its indentation.
        for (int i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (!IsFileKiteItemStart(trimmed)) continue;

            int indent = lines[i].Length - trimmed.Length;
            int end = i + 1;
            while (end < lines.Count)
            {
                var line = lines[end];
                if (string.IsNullOrWhiteSpace(line)) { end++; continue; }
                var nextTrimmed = line.TrimStart();
                int nextIndent = line.Length - nextTrimmed.Length;
                if (nextIndent < indent || (nextIndent == indent && (nextTrimmed.StartsWith('-') || !nextTrimmed.StartsWith('#'))))
                    break;
                end++;
            }
            while (end > i + 1 && string.IsNullOrWhiteSpace(lines[end - 1])) end--;

            var replacement = BuildEntryLines(new string(' ', indent), executablePath, profileDirectory);
            var output = new List<string>(lines.Count + 6);
            output.AddRange(lines.Take(i));
            output.AddRange(replacement);
            output.AddRange(lines.Skip(end));
            return (string.Join(lineEnding, output) + lineEnding, true);
        }

        // Otherwise insert under an existing `plugins:` list if present, or append a top-level list item.
        int pluginsHeader = lines.FindIndex(l => l.Trim().Equals("plugins:", StringComparison.Ordinal));
        if (pluginsHeader >= 0)
        {
            int headerIndent = lines[pluginsHeader].Length - lines[pluginsHeader].TrimStart().Length;
            int insertAt = pluginsHeader + 1;
            int itemIndent = headerIndent + 2;
            while (insertAt < lines.Count)
            {
                var line = lines[insertAt];
                if (string.IsNullOrWhiteSpace(line)) { insertAt++; continue; }
                var t = line.TrimStart();
                int ind = line.Length - t.Length;
                if (ind <= headerIndent && !t.StartsWith('#')) break;
                if (t.StartsWith('-')) itemIndent = ind;
                insertAt++;
            }
            while (insertAt > pluginsHeader + 1 && string.IsNullOrWhiteSpace(lines[insertAt - 1])) insertAt--;

            var entry = BuildEntryLines(new string(' ', itemIndent), executablePath, profileDirectory);
            var output = new List<string>(lines.Count + 8);
            output.AddRange(lines.Take(insertAt));
            output.AddRange(entry);
            output.AddRange(lines.Skip(insertAt));
            return (string.Join(lineEnding, output) + lineEnding, false);
        }

        var appended = new List<string>(lines);
        while (appended.Count > 0 && string.IsNullOrWhiteSpace(appended[^1])) appended.RemoveAt(appended.Count - 1);
        if (appended.Count > 0) appended.Add(string.Empty);
        appended.AddRange(BuildEntryLines(string.Empty, executablePath, profileDirectory));
        return (string.Join(lineEnding, appended) + lineEnding, false);
    }

    private static bool IsFileKiteItemStart(string trimmed) =>
        trimmed.StartsWith("- id: mcp-filekite", StringComparison.Ordinal) ||
        trimmed.StartsWith("- id: 'mcp-filekite'", StringComparison.Ordinal) ||
        trimmed.StartsWith("- id: \"mcp-filekite\"", StringComparison.Ordinal);

    private static string[] BuildEntryLines(string indent, string executablePath, string profileDirectory) =>
    [
        $"{indent}- id: mcp-filekite",
        $"{indent}  name: '@deepseek-ai/dsh-mcp-client'",
        $"{indent}  config:",
        $"{indent}    serverName: filekite",
        $"{indent}    transport: stdio",
        $"{indent}    toolCallTimeoutMs: 300000",
        $"{indent}    command: {JsonSerializer.Serialize(executablePath, JsonStringOptions)}",
        $"{indent}    args: [\"--profile\", {JsonSerializer.Serialize(profileDirectory, JsonStringOptions)}]"
    ];
}
