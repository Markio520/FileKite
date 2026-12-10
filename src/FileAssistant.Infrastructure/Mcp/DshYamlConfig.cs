using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FileAssistant.Infrastructure.Mcp;

internal sealed record DshYamlInspection(
    bool Found,
    bool IsWrappedInInsert,
    bool IsLegacyPluginsList,
    string? Command,
    IReadOnlyList<string>? Args,
    string? Cwd,
    bool HasTimeout);

internal static class DshYamlConfig
{
    private static readonly JsonSerializerOptions JsonStringOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static DshYamlInspection Inspect(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return new DshYamlInspection(false, false, false, null, null, null, false);

        var lines = SplitLines(content);
        bool hasPluginsRoot = lines.Any(l => l.Trim().Equals("plugins:", StringComparison.Ordinal));

        // Prefer inspecting a properly wrapped `- insert:` entry if both exist, otherwise inspect the first found block.
        DshYamlInspection? fallback = null;
        for (int i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (!IsFileKiteItemStart(trimmed)) continue;

            int indent = lines[i].Length - trimmed.Length;
            int end = FindBlockEnd(lines, i, indent);
            bool wrappedInInsert = IsInsideInsertBlock(lines, i, indent);
            var (command, args, cwd, hasTimeout) = ParseEntryFields(lines, i, end);
            var result = new DshYamlInspection(true, wrappedInInsert, hasPluginsRoot && !wrappedInInsert, command, args, cwd, hasTimeout);
            if (wrappedInInsert) return result;
            fallback ??= result;
        }
        return fallback ?? new DshYamlInspection(false, false, hasPluginsRoot, null, null, null, false);
    }

    public static (string Content, bool ReplacedExisting) Upsert(
        string existingContent,
        string executablePath,
        string profileDirectory,
        bool preferPatchInsert = true)
    {
        var lineEnding = existingContent.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = SplitLines(existingContent);
        bool hasPluginsRoot = lines.Any(l => l.Trim().Equals("plugins:", StringComparison.Ordinal));
        bool usePatchInsert = preferPatchInsert && !hasPluginsRoot;

        if (!usePatchInsert)
        {
            return UpsertLegacyPlugins(lines, lineEnding, executablePath, profileDirectory);
        }

        // Patch YAML mode (`cordis.patch.yml`):
        // Remove any existing mcp-filekite blocks (legacy bare OR older insert blocks), then append a clean `- insert:` entry.
        var (cleaned, hadExisting) = RemoveInternal(lines);
        while (cleaned.Count > 0 && string.IsNullOrWhiteSpace(cleaned[^1]))
            cleaned.RemoveAt(cleaned.Count - 1);

        if (cleaned.Count > 0)
            cleaned.Add(string.Empty);

        cleaned.AddRange(BuildPatchInsertLines(executablePath, profileDirectory));
        return (string.Join(lineEnding, cleaned) + lineEnding, hadExisting);
    }

    public static (string Content, bool Removed) Remove(string existingContent)
    {
        if (string.IsNullOrWhiteSpace(existingContent))
            return (existingContent, false);

        var lineEnding = existingContent.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = SplitLines(existingContent);
        var (cleaned, removed) = RemoveInternal(lines);
        if (!removed) return (existingContent, false);

        while (cleaned.Count > 0 && string.IsNullOrWhiteSpace(cleaned[^1]))
            cleaned.RemoveAt(cleaned.Count - 1);

        var text = cleaned.Count == 0 ? string.Empty : string.Join(lineEnding, cleaned) + lineEnding;
        return (text, true);
    }

    public static string BuildPatchSnippet(string executablePath, string profileDirectory) =>
        string.Join("\n", BuildPatchInsertLines(executablePath, profileDirectory));

    private static (string Content, bool ReplacedExisting) UpsertLegacyPlugins(
        List<string> lines,
        string lineEnding,
        string executablePath,
        string profileDirectory)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (!IsFileKiteItemStart(trimmed)) continue;

            int indent = lines[i].Length - trimmed.Length;
            int end = FindBlockEnd(lines, i, indent);
            var replacement = BuildEntryLines(new string(' ', indent), executablePath, profileDirectory);
            var output = new List<string>(lines.Count + 8);
            output.AddRange(lines.Take(i));
            output.AddRange(replacement);
            output.AddRange(lines.Skip(end));
            return (string.Join(lineEnding, output) + lineEnding, true);
        }

        int pluginsHeader = lines.FindIndex(l => l.Trim().Equals("plugins:", StringComparison.Ordinal));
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
        var merged = new List<string>(lines.Count + 8);
        merged.AddRange(lines.Take(insertAt));
        merged.AddRange(entry);
        merged.AddRange(lines.Skip(insertAt));
        return (string.Join(lineEnding, merged) + lineEnding, false);
    }

    private static (List<string> Lines, bool Removed) RemoveInternal(List<string> source)
    {
        var lines = new List<string>(source);
        bool removedAny = false;

        while (true)
        {
            int idx = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                if (IsFileKiteItemStart(lines[i].TrimStart()))
                {
                    idx = i;
                    break;
                }
            }
            if (idx < 0) break;

            removedAny = true;
            int indent = lines[idx].Length - lines[idx].TrimStart().Length;
            int end = FindBlockEnd(lines, idx, indent);

            // Check if this entry was the ONLY child inside a `- insert:` wrapper block.
            int insertHeader = FindParentInsertLine(lines, idx, indent);
            lines.RemoveRange(idx, end - idx);

            if (insertHeader >= 0)
            {
                int insertIndent = lines[insertHeader].Length - lines[insertHeader].TrimStart().Length;
                int insertEnd = FindBlockEnd(lines, insertHeader, insertIndent);
                bool hasOtherChildren = false;
                for (int k = insertHeader + 1; k < insertEnd; k++)
                {
                    var t = lines[k].TrimStart();
                    if (t.Length > 0 && !t.StartsWith('#'))
                    {
                        hasOtherChildren = true;
                        break;
                    }
                }
                if (!hasOtherChildren)
                {
                    lines.RemoveRange(insertHeader, insertEnd - insertHeader);
                }
            }

            // Collapse duplicate blank lines created by removal.
            for (int k = lines.Count - 1; k > 0; k--)
            {
                if (string.IsNullOrWhiteSpace(lines[k]) && string.IsNullOrWhiteSpace(lines[k - 1]))
                    lines.RemoveAt(k);
            }
        }

        return (lines, removedAny);
    }

    private static int FindBlockEnd(List<string> lines, int startIndex, int startIndent)
    {
        int end = startIndex + 1;
        while (end < lines.Count)
        {
            var line = lines[end];
            if (string.IsNullOrWhiteSpace(line)) { end++; continue; }
            var nextTrimmed = line.TrimStart();
            int nextIndent = line.Length - nextTrimmed.Length;
            if (nextIndent < startIndent || (nextIndent == startIndent && (nextTrimmed.StartsWith('-') || !nextTrimmed.StartsWith('#'))))
                break;
            end++;
        }
        while (end > startIndex + 1 && string.IsNullOrWhiteSpace(lines[end - 1])) end--;
        return end;
    }

    private static bool IsInsideInsertBlock(List<string> lines, int itemIndex, int itemIndent) =>
        FindParentInsertLine(lines, itemIndex, itemIndent) >= 0;

    private static int FindParentInsertLine(List<string> lines, int itemIndex, int itemIndent)
    {
        if (itemIndent <= 0) return -1;
        for (int i = itemIndex - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith('#')) continue;
            int indent = line.Length - trimmed.Length;
            if (indent < itemIndent)
            {
                if (trimmed.Equals("- insert:", StringComparison.Ordinal) ||
                    trimmed.Equals("insert:", StringComparison.Ordinal))
                    return i;
                return -1;
            }
        }
        return -1;
    }

    private static (string? Command, IReadOnlyList<string>? Args, string? Cwd, bool HasTimeout) ParseEntryFields(
        List<string> lines,
        int start,
        int end)
    {
        string? command = null;
        string? cwd = null;
        bool hasTimeout = false;
        List<string>? args = null;

        for (int i = start + 1; i < end; i++)
        {
            var raw = lines[i];
            var trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

            if (trimmed.StartsWith("command:", StringComparison.Ordinal))
            {
                command = UnquoteYamlScalar(trimmed["command:".Length..]);
            }
            else if (trimmed.StartsWith("cwd:", StringComparison.Ordinal))
            {
                cwd = UnquoteYamlScalar(trimmed["cwd:".Length..]);
            }
            else if (trimmed.StartsWith("toolCallTimeoutMs:", StringComparison.Ordinal))
            {
                hasTimeout = true;
            }
            else if (trimmed.StartsWith("args:", StringComparison.Ordinal))
            {
                var rest = trimmed["args:".Length..].Trim();
                if (rest.StartsWith('[') && rest.EndsWith(']'))
                {
                    try
                    {
                        var parsed = JsonSerializer.Deserialize<string[]>(rest);
                        if (parsed is not null) args = [.. parsed];
                    }
                    catch
                    {
                        args = ParseInlineYamlList(rest);
                    }
                }
                else if (rest.Length == 0)
                {
                    args = [];
                    int argsIndent = raw.Length - raw.TrimStart().Length;
                    for (int j = i + 1; j < end; j++)
                    {
                        var sub = lines[j];
                        if (string.IsNullOrWhiteSpace(sub)) continue;
                        var subTrim = sub.TrimStart();
                        if (subTrim.StartsWith('#')) continue;
                        int subIndent = sub.Length - subTrim.Length;
                        if (subIndent <= argsIndent) break;
                        if (subTrim.StartsWith("- ", StringComparison.Ordinal))
                            args.Add(UnquoteYamlScalar(subTrim[2..]));
                        i = j;
                    }
                }
            }
        }

        return (command, args, cwd, hasTimeout);
    }

    private static List<string> ParseInlineYamlList(string bracketed)
    {
        var inner = bracketed.Trim();
        if (inner.StartsWith('[')) inner = inner[1..];
        if (inner.EndsWith(']')) inner = inner[..^1];
        return inner.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(UnquoteYamlScalar)
            .ToList();
    }

    private static string UnquoteYamlScalar(string raw)
    {
        var value = raw.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            try
            {
                return JsonSerializer.Deserialize<string>(value) ?? value[1..^1];
            }
            catch
            {
                return value[1..^1];
            }
        }
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
        {
            return value[1..^1].Replace("''", "'", StringComparison.Ordinal);
        }
        return value;
    }

    private static List<string> SplitLines(string content)
    {
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (normalized.EndsWith('\n')) normalized = normalized[..^1];
        return normalized.Length == 0 ? [] : [.. normalized.Split('\n')];
    }

    private static bool IsFileKiteItemStart(string trimmed) =>
        trimmed.StartsWith("- id: mcp-filekite", StringComparison.Ordinal) ||
        trimmed.StartsWith("- id: 'mcp-filekite'", StringComparison.Ordinal) ||
        trimmed.StartsWith("- id: \"mcp-filekite\"", StringComparison.Ordinal);

    private static string[] BuildPatchInsertLines(string executablePath, string profileDirectory)
    {
        var result = new List<string>(10) { "- insert:" };
        result.AddRange(BuildEntryLines("    ", executablePath, profileDirectory));
        return [.. result];
    }

    private static string[] BuildEntryLines(string indent, string executablePath, string profileDirectory)
    {
        var cwd = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory;
        return
        [
            $"{indent}- id: mcp-filekite",
            $"{indent}  name: '@deepseek-ai/dsh-mcp-client'",
            $"{indent}  config:",
            $"{indent}    serverName: filekite",
            $"{indent}    transport: stdio",
            $"{indent}    toolCallTimeoutMs: 300000",
            $"{indent}    command: {JsonSerializer.Serialize(executablePath, JsonStringOptions)}",
            $"{indent}    args: [\"--profile\", {JsonSerializer.Serialize(profileDirectory, JsonStringOptions)}]",
            $"{indent}    cwd: {JsonSerializer.Serialize(cwd, JsonStringOptions)}"
        ];
    }
}
