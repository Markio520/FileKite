using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FileAssistant.Infrastructure.Mcp;

internal static class CodexTomlConfig
{
    internal sealed record ParsedEntry(bool Found, string? Command, IReadOnlyList<string>? Args, bool IsInvalid, string? Error);

    private const string SectionHeader = "[mcp_servers.filekite]";

    public static ParsedEntry Inspect(string content)
    {
        var lines = SplitLines(content, out _);
        if (!TryLocateSection(lines, out var start, out var end))
            return new ParsedEntry(false, null, null, false, null);

        string? command = null;
        List<string>? args = null;
        for (int i = start + 1; i < end; i++)
        {
            var line = StripComment(lines[i]).Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('[')) break; // Sub-table such as [mcp_servers.filekite.env]

            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();

            if (key.Equals("command", StringComparison.Ordinal))
            {
                if (!TryParseTomlString(value, out var parsed))
                    return new ParsedEntry(true, null, null, true, "Invalid TOML string in [mcp_servers.filekite].command.");
                command = parsed;
            }
            else if (key.Equals("args", StringComparison.Ordinal))
            {
                var buffer = new StringBuilder(value);
                while (!HasMatchingClosingBracket(buffer.ToString()) && i + 1 < end)
                {
                    i++;
                    var nextLine = StripComment(lines[i]).Trim();
                    if (nextLine.StartsWith('[')) break;
                    buffer.Append(' ').Append(nextLine);
                }
                if (!TryParseTomlStringArray(buffer.ToString(), out var parsedArgs))
                    return new ParsedEntry(true, command, null, true, "Invalid TOML array in [mcp_servers.filekite].args.");
                args = parsedArgs;
            }
        }

        if (string.IsNullOrWhiteSpace(command))
            return new ParsedEntry(true, null, args, true, "Missing command in [mcp_servers.filekite].");
        return new ParsedEntry(true, command, args ?? [], false, null);
    }

    public static string Upsert(string existingContent, string executablePath, IReadOnlyList<string> args)
    {
        var lines = SplitLines(existingContent, out var lineEnding);
        var rendered = BuildSectionLines(executablePath, args);

        if (TryLocateSection(lines, out var start, out var end))
        {
            // Preserve any sub-tables like [mcp_servers.filekite.env] if present inside the range?
            // We only replace the primary [mcp_servers.filekite] block up to the next '[' header.
            int blockEnd = end;
            for (int i = start + 1; i < end; i++)
            {
                if (IsTableHeader(lines[i], out _))
                {
                    blockEnd = i;
                    break;
                }
            }

            var output = new List<string>(lines.Count + 4);
            output.AddRange(lines.Take(start));
            output.AddRange(rendered);
            if (blockEnd < lines.Count && !string.IsNullOrWhiteSpace(lines[blockEnd]))
                output.Add(string.Empty);
            output.AddRange(lines.Skip(blockEnd));
            return JoinLines(output, lineEnding);
        }

        var appended = new List<string>(lines);
        while (appended.Count > 0 && string.IsNullOrWhiteSpace(appended[^1]))
            appended.RemoveAt(appended.Count - 1);
        if (appended.Count > 0) appended.Add(string.Empty);
        appended.AddRange(rendered);
        return JoinLines(appended, lineEnding);
    }

    public static (string Content, bool Removed) Remove(string existingContent)
    {
        var lines = SplitLines(existingContent, out var lineEnding);
        if (!TryLocateSection(lines, out var start, out var end))
            return (existingContent, false);

        // Remove [mcp_servers.filekite] and any direct sub-tables [mcp_servers.filekite.*]
        int removeStart = start;
        if (removeStart > 0 && string.IsNullOrWhiteSpace(lines[removeStart - 1]))
            removeStart--;

        var output = new List<string>(lines.Count);
        output.AddRange(lines.Take(removeStart));
        output.AddRange(lines.Skip(end));
        while (output.Count > 0 && string.IsNullOrWhiteSpace(output[0]))
            output.RemoveAt(0);
        return (output.Count == 0 ? string.Empty : JoinLines(output, lineEnding), true);
    }

    private static string[] BuildSectionLines(string executablePath, IReadOnlyList<string> args)
    {
        var formattedArgs = string.Join(", ", args.Select(FormatTomlString));
        return
        [
            SectionHeader,
            $"command = {FormatTomlString(executablePath)}",
            $"args = [{formattedArgs}]"
        ];
    }

    private static bool TryLocateSection(List<string> lines, out int start, out int end)
    {
        start = -1;
        end = lines.Count;
        for (int i = 0; i < lines.Count; i++)
        {
            if (!IsTableHeader(lines[i], out var header)) continue;
            if (start < 0)
            {
                if (IsFileKiteHeader(header, includeSubTables: false))
                    start = i;
            }
            else if (!IsFileKiteHeader(header, includeSubTables: true))
            {
                end = i;
                break;
            }
        }
        return start >= 0;
    }

    private static bool IsTableHeader(string line, out string header)
    {
        header = string.Empty;
        var stripped = StripComment(line).Trim();
        if (stripped.Length < 3 || stripped[0] != '[' || stripped[^1] != ']') return false;
        if (stripped.StartsWith("[[", StringComparison.Ordinal))
        {
            if (!stripped.EndsWith("]]", StringComparison.Ordinal)) return false;
            header = stripped[2..^2].Trim();
            return header.Length > 0;
        }
        header = stripped[1..^1].Trim();
        return header.Length > 0;
    }

    private static bool IsFileKiteHeader(string header, bool includeSubTables)
    {
        var normalized = NormalizeTableKey(header);
        if (normalized.Equals("mcp_servers.filekite", StringComparison.Ordinal))
            return true;
        return includeSubTables && normalized.StartsWith("mcp_servers.filekite.", StringComparison.Ordinal);
    }

    private static string NormalizeTableKey(string header)
    {
        var parts = header.Split('.', StringSplitOptions.TrimEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length >= 2 && ((part[0] == '"' && part[^1] == '"') || (part[0] == '\'' && part[^1] == '\'')))
                parts[i] = part[1..^1];
        }
        return string.Join('.', parts);
    }

    private static List<string> SplitLines(string content, out string lineEnding)
    {
        lineEnding = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (content.Length == 0) return [];
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (normalized.EndsWith('\n')) normalized = normalized[..^1];
        return normalized.Split('\n').ToList();
    }

    private static string JoinLines(List<string> lines, string lineEnding) =>
        lines.Count == 0 ? string.Empty : string.Join(lineEnding, lines) + lineEnding;

    private static string StripComment(string line)
    {
        bool inDouble = false, inSingle = false, escaped = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inDouble)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inDouble = false;
            }
            else if (inSingle)
            {
                if (c == '\'') inSingle = false;
            }
            else
            {
                if (c == '"') inDouble = true;
                else if (c == '\'') inSingle = true;
                else if (c == '#') return line[..i];
            }
        }
        return line;
    }

    private static bool HasMatchingClosingBracket(string text)
    {
        int depth = 0;
        bool inDouble = false, inSingle = false, escaped = false;
        foreach (char c in text)
        {
            if (inDouble)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inDouble = false;
            }
            else if (inSingle)
            {
                if (c == '\'') inSingle = false;
            }
            else
            {
                if (c == '"') inDouble = true;
                else if (c == '\'') inSingle = true;
                else if (c == '[') depth++;
                else if (c == ']')
                {
                    depth--;
                    if (depth == 0) return true;
                }
            }
        }
        return false;
    }

    private static bool TryParseTomlString(string raw, out string value)
    {
        value = string.Empty;
        var text = raw.Trim();
        if (text.Length < 2) return false;
        if (text[0] == '\'' && text[^1] == '\'')
        {
            value = text[1..^1];
            return true;
        }
        if (text[0] != '"' || text[^1] != '"') return false;
        var sb = new StringBuilder(text.Length);
        for (int i = 1; i < text.Length - 1; i++)
        {
            char c = text[i];
            if (c != '\\') { sb.Append(c); continue; }
            if (++i >= text.Length - 1) return false;
            sb.Append(text[i] switch
            {
                '\\' => '\\',
                '"' => '"',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                _ => text[i]
            });
        }
        value = sb.ToString();
        return true;
    }

    private static bool TryParseTomlStringArray(string raw, out List<string> values)
    {
        values = [];
        var text = raw.Trim();
        if (text.Length < 2 || text[0] != '[' || text[^1] != ']') return false;
        int i = 1;
        int end = text.Length - 1;
        while (i < end)
        {
            while (i < end && (char.IsWhiteSpace(text[i]) || text[i] == ',')) i++;
            if (i >= end) break;
            char quote = text[i];
            if (quote is not ('"' or '\'')) return false;
            int start = i++;
            bool escaped = false;
            while (i < end)
            {
                if (quote == '"' && escaped) { escaped = false; i++; continue; }
                if (quote == '"' && text[i] == '\\') { escaped = true; i++; continue; }
                if (text[i] == quote) { i++; break; }
                i++;
            }
            if (!TryParseTomlString(text[start..i], out var item)) return false;
            values.Add(item);
        }
        return true;
    }

    internal static string FormatTomlString(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        sb.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(c); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
