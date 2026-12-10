using System.Text;

namespace FileAssistant.Core.Features.Preview;

public enum SyntaxTokenKind
{
    Plain,
    Keyword,
    String,
    Comment,
    Number,
    TypeOrKey,
    Heading,
    Bold,
    InlineCode,
    Quote,
    ListMarker
}

public readonly record struct SyntaxSpan(string Text, SyntaxTokenKind Kind);

public sealed record SyntaxLine(IReadOnlyList<SyntaxSpan> Spans, int HeadingLevel = 0, bool IsCodeFence = false);

/// <summary>
/// Lightweight, zero-dependency, linear-time syntax &amp; Markdown tokenizer for native text previews.
/// Coalesces adjacent same-kind ranges via integer offsets before slicing strings once per visual run.
/// </summary>
public static class SyntaxTokenizer
{
    private enum LanguageKind { Plain, Markdown, Json, YamlIni, Markup, CStyle, Python, Sql, Shell, Css }

    private static readonly HashSet<string> CStyleKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "async", "await", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
        "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event",
        "explicit", "export", "extends", "extern", "false", "finally", "fixed", "float", "fn", "for", "foreach",
        "from", "func", "function", "get", "goto", "if", "impl", "implements", "import", "in", "init", "int",
        "interface", "internal", "is", "let", "lock", "long", "match", "mod", "mut", "namespace", "new", "null",
        "object", "operator", "out", "override", "package", "params", "private", "protected", "pub", "public",
        "readonly", "record", "ref", "required", "return", "sbyte", "sealed", "select", "set", "short", "sizeof",
        "static", "string", "struct", "super", "switch", "this", "throw", "trait", "true", "try", "type", "typeof",
        "uint", "ulong", "unchecked", "undefined", "unsafe", "use", "ushort", "using", "var", "virtual", "void",
        "volatile", "where", "while", "with", "yield", "auto", "constexpr", "include", "nullptr", "template",
        "typename", "final", "throws", "synchronized", "fun", "val", "when", "go", "defer", "chan", "range"
    };

    private static readonly HashSet<string> PythonKeywords = new(StringComparer.Ordinal)
    {
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "class", "continue", "def",
        "del", "elif", "else", "except", "finally", "for", "from", "global", "if", "import", "in", "is", "lambda",
        "match", "case", "nonlocal", "not", "or", "pass", "raise", "return", "try", "while", "with", "yield", "self"
    };

    private static readonly HashSet<string> SqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "FROM", "WHERE", "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "CREATE", "ALTER", "DROP",
        "TABLE", "VIEW", "INDEX", "JOIN", "INNER", "LEFT", "RIGHT", "OUTER", "FULL", "CROSS", "ON", "AS", "AND",
        "OR", "NOT", "IN", "IS", "NULL", "LIKE", "BETWEEN", "ORDER", "BY", "GROUP", "HAVING", "LIMIT", "OFFSET",
        "TOP", "DISTINCT", "UNION", "ALL", "CASE", "WHEN", "THEN", "ELSE", "END", "PRIMARY", "KEY", "FOREIGN",
        "REFERENCES", "DEFAULT", "CONSTRAINT", "EXISTS", "COUNT", "SUM", "AVG", "MIN", "MAX", "ASC", "DESC", "WITH"
    };

    private static readonly HashSet<string> ShellKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "if", "then", "else", "elif", "fi", "for", "foreach", "in", "do", "done", "while", "until", "case", "esac",
        "function", "param", "return", "exit", "break", "continue", "try", "catch", "finally", "throw", "switch",
        "export", "local", "set", "echo", "Write-Host", "Write-Output", "Set-Location", "Get-ChildItem", "true", "false"
    };

    private static readonly HashSet<string> CssKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "import", "media", "keyframes", "supports", "font-face", "layer", "important", "none", "auto", "inherit",
        "initial", "unset", "block", "inline", "flex", "grid", "relative", "absolute", "fixed", "sticky", "solid",
        "transparent", "center", "left", "right", "top", "bottom", "bold", "normal", "italic", "hidden", "visible"
    };

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> CStyleLookup = CStyleKeywords.GetAlternateLookup<ReadOnlySpan<char>>();
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> PythonLookup = PythonKeywords.GetAlternateLookup<ReadOnlySpan<char>>();
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SqlLookup = SqlKeywords.GetAlternateLookup<ReadOnlySpan<char>>();
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> ShellLookup = ShellKeywords.GetAlternateLookup<ReadOnlySpan<char>>();
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> CssLookup = CssKeywords.GetAlternateLookup<ReadOnlySpan<char>>();

    private struct LineSpanBuilder(string line)
    {
        private readonly List<SyntaxSpan> spans = [];
        private int pendingStart = -1;
        private int pendingEnd = -1;
        private SyntaxTokenKind pendingKind;

        public void Add(int start, int end, SyntaxTokenKind kind)
        {
            if (end <= start) return;
            if (pendingStart >= 0 && pendingKind == kind && pendingEnd == start)
            {
                pendingEnd = end;
                return;
            }
            FlushPending();
            pendingStart = start;
            pendingEnd = end;
            pendingKind = kind;
        }

        private void FlushPending()
        {
            if (pendingStart >= 0)
            {
                spans.Add(new SyntaxSpan(line[pendingStart..pendingEnd], pendingKind));
                pendingStart = -1;
            }
        }

        public List<SyntaxSpan> Build()
        {
            FlushPending();
            return spans;
        }
    }

    public static bool IsMarkdown(string? pathOrExtension) => DetectLanguage(pathOrExtension) == LanguageKind.Markdown;

    public static bool SupportsHighlight(string? pathOrExtension) => DetectLanguage(pathOrExtension) != LanguageKind.Plain;

    public static IReadOnlyList<SyntaxLine> Tokenize(string text, string? pathOrExtension)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var normalized = text.Contains('\r') ? text.Replace("\r\n", "\n").Replace('\r', '\n') : text;
        var rawLines = normalized.Split('\n');
        var lang = DetectLanguage(pathOrExtension);
        if (lang == LanguageKind.Plain)
            return rawLines.Select(line => new SyntaxLine([new SyntaxSpan(line, SyntaxTokenKind.Plain)])).ToArray();

        if (lang == LanguageKind.Markdown)
            return TokenizeMarkdown(rawLines);

        var result = new List<SyntaxLine>(rawLines.Length);
        var inBlockComment = false;
        foreach (var line in rawLines)
        {
            var spans = lang switch
            {
                LanguageKind.Json => TokenizeJsonLine(line, ref inBlockComment),
                LanguageKind.YamlIni => TokenizeYamlIniLine(line),
                LanguageKind.Markup => TokenizeMarkupLine(line, ref inBlockComment),
                _ => TokenizeCodeLine(line, lang, ref inBlockComment)
            };
            result.Add(new SyntaxLine(spans));
        }
        return result;
    }

    private static LanguageKind DetectLanguage(string? pathOrExtension)
    {
        if (string.IsNullOrWhiteSpace(pathOrExtension)) return LanguageKind.Plain;
        var ext = pathOrExtension.Contains('.')
            ? Path.GetExtension(pathOrExtension).ToLowerInvariant()
            : "." + pathOrExtension.Trim().ToLowerInvariant();
        return ext switch
        {
            ".md" or ".markdown" => LanguageKind.Markdown,
            ".json" or ".jsonc" => LanguageKind.Json,
            ".yaml" or ".yml" or ".toml" or ".ini" or ".cfg" or ".conf" or ".env" => LanguageKind.YamlIni,
            ".xml" or ".xaml" or ".html" or ".htm" or ".csproj" or ".props" or ".targets" or ".vue" or ".svg" => LanguageKind.Markup,
            ".cs" or ".csharp" or ".js" or ".javascript" or ".mjs" or ".cjs" or ".jsx" or ".ts" or ".typescript" or ".tsx"
                or ".go" or ".golang" or ".rs" or ".rust" or ".java" or ".kt" or ".kotlin"
                or ".c" or ".h" or ".cpp" or ".cxx" or ".hpp" => LanguageKind.CStyle,
            ".py" or ".python" => LanguageKind.Python,
            ".sql" => LanguageKind.Sql,
            ".sh" or ".bash" or ".zsh" or ".shell" or ".ps1" or ".ps" or ".pwsh" or ".powershell" or ".bat" or ".cmd" => LanguageKind.Shell,
            ".css" or ".scss" or ".less" => LanguageKind.Css,
            _ => LanguageKind.Plain
        };
    }

    private static List<SyntaxLine> TokenizeMarkdown(string[] lines)
    {
        var result = new List<SyntaxLine>(lines.Length);
        var inFence = false;
        var fenceLang = LanguageKind.Plain;
        var inBlockComment = false;

        foreach (var line in lines)
        {
            var trimmed = line.AsSpan().TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (!inFence)
                {
                    inFence = true;
                    inBlockComment = false;
                    var hint = trimmed[3..].Trim();
                    fenceLang = hint.IsEmpty ? LanguageKind.Plain : DetectLanguage("." + hint.ToString());
                }
                else
                {
                    inFence = false;
                    fenceLang = LanguageKind.Plain;
                    inBlockComment = false;
                }
                result.Add(new SyntaxLine([new SyntaxSpan(line, SyntaxTokenKind.Comment)], IsCodeFence: true));
                continue;
            }

            if (inFence)
            {
                var spans = fenceLang switch
                {
                    LanguageKind.Json => TokenizeJsonLine(line, ref inBlockComment),
                    LanguageKind.YamlIni => TokenizeYamlIniLine(line),
                    LanguageKind.Markup => TokenizeMarkupLine(line, ref inBlockComment),
                    LanguageKind.Plain => [new SyntaxSpan(line, SyntaxTokenKind.InlineCode)],
                    _ => TokenizeCodeLine(line, fenceLang, ref inBlockComment)
                };
                result.Add(new SyntaxLine(spans, IsCodeFence: true));
                continue;
            }

            var headingLevel = 0;
            while (headingLevel < trimmed.Length && headingLevel < 6 && trimmed[headingLevel] == '#') headingLevel++;
            if (headingLevel > 0 && headingLevel < trimmed.Length && trimmed[headingLevel] == ' ')
            {
                result.Add(new SyntaxLine([new SyntaxSpan(trimmed[(headingLevel + 1)..].ToString(), SyntaxTokenKind.Heading)], Math.Min(headingLevel, 3)));
                continue;
            }

            if (trimmed.StartsWith("> ", StringComparison.Ordinal) || trimmed.SequenceEqual(">"))
            {
                var content = trimmed.Length > 2 ? trimmed[2..].ToString() : "";
                result.Add(new SyntaxLine([new SyntaxSpan("│ " + content, SyntaxTokenKind.Quote)]));
                continue;
            }

            var inlineSpans = new List<SyntaxSpan>(4);
            var start = 0;
            var indentLen = line.Length - trimmed.Length;
            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal) || trimmed.StartsWith("+ ", StringComparison.Ordinal))
            {
                if (indentLen > 0) inlineSpans.Add(new SyntaxSpan(line[..indentLen], SyntaxTokenKind.Plain));
                inlineSpans.Add(new SyntaxSpan("• ", SyntaxTokenKind.ListMarker));
                start = indentLen + 2;
            }
            else if (TryMatchOrderedList(trimmed, out var markerLen))
            {
                if (indentLen > 0) inlineSpans.Add(new SyntaxSpan(line[..indentLen], SyntaxTokenKind.Plain));
                inlineSpans.Add(new SyntaxSpan(line.Substring(indentLen, markerLen), SyntaxTokenKind.ListMarker));
                start = indentLen + markerLen;
            }

            ParseMarkdownInline(line, start, inlineSpans);
            result.Add(new SyntaxLine(Coalesce(inlineSpans)));
        }

        return result;
    }

    private static bool TryMatchOrderedList(ReadOnlySpan<char> trimmed, out int markerLength)
    {
        markerLength = 0;
        var i = 0;
        while (i < trimmed.Length && char.IsAsciiDigit(trimmed[i]) && i < 4) i++;
        if (i > 0 && i + 1 < trimmed.Length && trimmed[i] == '.' && trimmed[i + 1] == ' ')
        {
            markerLength = i + 2;
            return true;
        }
        return false;
    }

    private static void ParseMarkdownInline(string line, int start, List<SyntaxSpan> spans)
    {
        var i = start;
        var plainStart = start;
        void FlushPlain(int end)
        {
            if (end > plainStart) spans.Add(new SyntaxSpan(line[plainStart..end], SyntaxTokenKind.Plain));
        }

        while (i < line.Length)
        {
            if (line[i] == '`')
            {
                var close = line.IndexOf('`', i + 1);
                if (close > i)
                {
                    FlushPlain(i);
                    spans.Add(new SyntaxSpan(line[(i + 1)..close], SyntaxTokenKind.InlineCode));
                    i = close + 1;
                    plainStart = i;
                    continue;
                }
            }
            else if (i + 1 < line.Length && line[i] == '*' && line[i + 1] == '*')
            {
                var close = line.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    FlushPlain(i);
                    spans.Add(new SyntaxSpan(line[(i + 2)..close], SyntaxTokenKind.Bold));
                    i = close + 2;
                    plainStart = i;
                    continue;
                }
            }
            i++;
        }
        FlushPlain(line.Length);
        if (spans.Count == 0) spans.Add(new SyntaxSpan(string.Empty, SyntaxTokenKind.Plain));
    }

    private static List<SyntaxSpan> TokenizeJsonLine(string line, ref bool inBlockComment)
    {
        var builder = new LineSpanBuilder(line);
        var i = 0;
        while (i < line.Length)
        {
            if (inBlockComment)
            {
                var end = line.IndexOf("*/", i, StringComparison.Ordinal);
                if (end < 0) { builder.Add(i, line.Length, SyntaxTokenKind.Comment); break; }
                builder.Add(i, end + 2, SyntaxTokenKind.Comment);
                inBlockComment = false;
                i = end + 2;
                continue;
            }
            if (i + 1 < line.Length && line[i] == '/' && line[i + 1] == '/')
            {
                builder.Add(i, line.Length, SyntaxTokenKind.Comment);
                break;
            }
            if (i + 1 < line.Length && line[i] == '/' && line[i + 1] == '*')
            {
                inBlockComment = true;
                var end = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) { builder.Add(i, line.Length, SyntaxTokenKind.Comment); break; }
                builder.Add(i, end + 2, SyntaxTokenKind.Comment);
                inBlockComment = false;
                i = end + 2;
                continue;
            }
            if (line[i] == '"')
            {
                var end = ReadQuoted(line, i, '"');
                var next = end;
                while (next < line.Length && char.IsWhiteSpace(line[next])) next++;
                var kind = next < line.Length && line[next] == ':' ? SyntaxTokenKind.TypeOrKey : SyntaxTokenKind.String;
                builder.Add(i, end, kind);
                i = end;
                continue;
            }
            if (char.IsAsciiDigit(line[i]) || (line[i] == '-' && i + 1 < line.Length && char.IsAsciiDigit(line[i + 1])))
            {
                var end = ReadNumber(line, i);
                builder.Add(i, end, SyntaxTokenKind.Number);
                i = end;
                continue;
            }
            if (char.IsAsciiLetter(line[i]))
            {
                var end = ReadIdentifier(line, i);
                var word = line.AsSpan(i, end - i);
                var kind = word.SequenceEqual("true") || word.SequenceEqual("false") || word.SequenceEqual("null")
                    ? SyntaxTokenKind.Keyword : SyntaxTokenKind.Plain;
                builder.Add(i, end, kind);
                i = end;
                continue;
            }
            builder.Add(i, i + 1, SyntaxTokenKind.Plain);
            i++;
        }
        return builder.Build();
    }

    private static List<SyntaxSpan> TokenizeYamlIniLine(string line)
    {
        var trimmed = line.AsSpan().TrimStart();
        if (trimmed.StartsWith("#", StringComparison.Ordinal) || trimmed.StartsWith(";", StringComparison.Ordinal))
            return [new SyntaxSpan(line, SyntaxTokenKind.Comment)];
        if (trimmed.StartsWith("[", StringComparison.Ordinal) && trimmed.EndsWith("]", StringComparison.Ordinal))
            return [new SyntaxSpan(line, SyntaxTokenKind.Heading)];

        var sep = line.AsSpan().IndexOfAny(':', '=');
        if (sep > 0)
        {
            var keyPart = line.AsSpan(0, sep);
            if (!keyPart.Contains('"') && !keyPart.Contains('\''))
            {
                var builder = new LineSpanBuilder(line);
                builder.Add(0, sep, SyntaxTokenKind.TypeOrKey);
                builder.Add(sep, sep + 1, SyntaxTokenKind.Plain);
                TokenizeYamlValue(line, sep + 1, ref builder);
                return builder.Build();
            }
        }
        return [new SyntaxSpan(line, SyntaxTokenKind.Plain)];
    }

    private static void TokenizeYamlValue(string line, int start, ref LineSpanBuilder builder)
    {
        var i = start;
        while (i < line.Length)
        {
            if (line[i] == '#' && (i == start || char.IsWhiteSpace(line[i - 1])))
            {
                builder.Add(i, line.Length, SyntaxTokenKind.Comment);
                return;
            }
            if (line[i] is '"' or '\'')
            {
                var end = ReadQuoted(line, i, line[i]);
                builder.Add(i, end, SyntaxTokenKind.String);
                i = end;
                continue;
            }
            if (char.IsAsciiDigit(line[i]) && (i == start || char.IsWhiteSpace(line[i - 1]) || line[i - 1] is '[' or ','))
            {
                var end = ReadNumber(line, i);
                builder.Add(i, end, SyntaxTokenKind.Number);
                i = end;
                continue;
            }
            if (char.IsAsciiLetter(line[i]) && (i == start || char.IsWhiteSpace(line[i - 1])))
            {
                var end = ReadIdentifier(line, i);
                var word = line.AsSpan(i, end - i);
                var kind = word.Equals("true", StringComparison.OrdinalIgnoreCase)
                    || word.Equals("false", StringComparison.OrdinalIgnoreCase)
                    || word.Equals("null", StringComparison.OrdinalIgnoreCase)
                    ? SyntaxTokenKind.Keyword : SyntaxTokenKind.Plain;
                builder.Add(i, end, kind);
                i = end;
                continue;
            }
            builder.Add(i, i + 1, SyntaxTokenKind.Plain);
            i++;
        }
    }

    private static List<SyntaxSpan> TokenizeMarkupLine(string line, ref bool inComment)
    {
        var builder = new LineSpanBuilder(line);
        var i = 0;
        while (i < line.Length)
        {
            if (inComment)
            {
                var end = line.IndexOf("-->", i, StringComparison.Ordinal);
                if (end < 0) { builder.Add(i, line.Length, SyntaxTokenKind.Comment); break; }
                builder.Add(i, end + 3, SyntaxTokenKind.Comment);
                inComment = false;
                i = end + 3;
                continue;
            }
            if (line.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
            {
                inComment = true;
                var end = line.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (end < 0) { builder.Add(i, line.Length, SyntaxTokenKind.Comment); break; }
                builder.Add(i, end + 3, SyntaxTokenKind.Comment);
                inComment = false;
                i = end + 3;
                continue;
            }
            if (line[i] == '<')
            {
                var tagEnd = line.IndexOf('>', i + 1);
                var end = tagEnd < 0 ? line.Length : tagEnd + 1;
                TokenizeMarkupTag(line, i, end, ref builder);
                i = end;
                continue;
            }
            var nextTag = line.IndexOf('<', i);
            var textEnd = nextTag < 0 ? line.Length : nextTag;
            builder.Add(i, textEnd, SyntaxTokenKind.Plain);
            i = textEnd;
        }
        return builder.Build();
    }

    private static void TokenizeMarkupTag(string line, int tagStart, int tagEnd, ref LineSpanBuilder builder)
    {
        var i = tagStart;
        var seenName = false;
        while (i < tagEnd)
        {
            if (line[i] is '"' or '\'')
            {
                var end = Math.Min(tagEnd, ReadQuoted(line, i, line[i]));
                builder.Add(i, end, SyntaxTokenKind.String);
                i = end;
                continue;
            }
            if (!seenName && (char.IsAsciiLetter(line[i]) || line[i] is '_' or ':'))
            {
                var end = i;
                while (end < tagEnd && (char.IsAsciiLetterOrDigit(line[end]) || line[end] is '_' or '-' or ':' or '.')) end++;
                builder.Add(i, end, SyntaxTokenKind.Keyword);
                seenName = true;
                i = end;
                continue;
            }
            if (seenName && (char.IsAsciiLetter(line[i]) || line[i] is '_' or ':'))
            {
                var end = i;
                while (end < tagEnd && (char.IsAsciiLetterOrDigit(line[end]) || line[end] is '_' or '-' or ':' or '.')) end++;
                builder.Add(i, end, SyntaxTokenKind.TypeOrKey);
                i = end;
                continue;
            }
            builder.Add(i, i + 1, SyntaxTokenKind.Plain);
            i++;
        }
    }

    private static List<SyntaxSpan> TokenizeCodeLine(string line, LanguageKind lang, ref bool inBlockComment)
    {
        var builder = new LineSpanBuilder(line);
        var i = 0;
        var hashComment = lang is LanguageKind.Python or LanguageKind.Shell;
        var slashComment = lang is LanguageKind.CStyle or LanguageKind.Css;
        var dashComment = lang == LanguageKind.Sql;
        var blockCommentAllowed = lang is LanguageKind.CStyle or LanguageKind.Css or LanguageKind.Sql;

        while (i < line.Length)
        {
            if (inBlockComment)
            {
                var end = line.IndexOf("*/", i, StringComparison.Ordinal);
                if (end < 0) { builder.Add(i, line.Length, SyntaxTokenKind.Comment); break; }
                builder.Add(i, end + 2, SyntaxTokenKind.Comment);
                inBlockComment = false;
                i = end + 2;
                continue;
            }
            if (blockCommentAllowed && i + 1 < line.Length && line[i] == '/' && line[i + 1] == '*')
            {
                inBlockComment = true;
                var end = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) { builder.Add(i, line.Length, SyntaxTokenKind.Comment); break; }
                builder.Add(i, end + 2, SyntaxTokenKind.Comment);
                inBlockComment = false;
                i = end + 2;
                continue;
            }
            if ((slashComment && i + 1 < line.Length && line[i] == '/' && line[i + 1] == '/')
                || (hashComment && line[i] == '#')
                || (dashComment && i + 1 < line.Length && line[i] == '-' && line[i + 1] == '-'))
            {
                builder.Add(i, line.Length, SyntaxTokenKind.Comment);
                break;
            }
            if (line[i] is '"' or '\'' or '`')
            {
                var end = ReadQuoted(line, i, line[i]);
                builder.Add(i, end, SyntaxTokenKind.String);
                i = end;
                continue;
            }
            if (lang == LanguageKind.Shell && line[i] == '$' && i + 1 < line.Length && (char.IsAsciiLetter(line[i + 1]) || line[i + 1] == '_'))
            {
                var end = ReadIdentifier(line, i + 1);
                builder.Add(i, end, SyntaxTokenKind.TypeOrKey);
                i = end;
                continue;
            }
            if (lang == LanguageKind.Css && line[i] == '@' && i + 1 < line.Length && char.IsAsciiLetter(line[i + 1]))
            {
                var end = ReadCssIdentifier(line, i + 1);
                builder.Add(i, end, SyntaxTokenKind.Keyword);
                i = end;
                continue;
            }
            if (char.IsAsciiDigit(line[i]) && (i == 0 || !char.IsAsciiLetterOrDigit(line[i - 1]) && line[i - 1] != '_'))
            {
                var end = ReadNumber(line, i);
                builder.Add(i, end, SyntaxTokenKind.Number);
                i = end;
                continue;
            }
            if (char.IsAsciiLetter(line[i]) || line[i] == '_')
            {
                var end = lang == LanguageKind.Css || lang == LanguageKind.Shell
                    ? ReadCssIdentifier(line, i)
                    : ReadIdentifier(line, i);
                var kind = ClassifyWord(line.AsSpan(i, end - i), lang);
                builder.Add(i, end, kind);
                i = end;
                continue;
            }
            builder.Add(i, i + 1, SyntaxTokenKind.Plain);
            i++;
        }
        return builder.Build();
    }

    private static bool HasAsciiLower(ReadOnlySpan<char> word)
    {
        for (var i = 1; i < word.Length; i++)
        {
            if (char.IsAsciiLetterLower(word[i])) return true;
        }
        return false;
    }

    private static SyntaxTokenKind ClassifyWord(ReadOnlySpan<char> word, LanguageKind lang) => lang switch
    {
        LanguageKind.CStyle => CStyleLookup.Contains(word) ? SyntaxTokenKind.Keyword
            : (word.Length >= 2 && char.IsAsciiLetterUpper(word[0]) && HasAsciiLower(word) ? SyntaxTokenKind.TypeOrKey : SyntaxTokenKind.Plain),
        LanguageKind.Python => PythonLookup.Contains(word) ? SyntaxTokenKind.Keyword
            : (word.Length >= 2 && char.IsAsciiLetterUpper(word[0]) && HasAsciiLower(word) ? SyntaxTokenKind.TypeOrKey : SyntaxTokenKind.Plain),
        LanguageKind.Sql => SqlLookup.Contains(word) ? SyntaxTokenKind.Keyword : SyntaxTokenKind.Plain,
        LanguageKind.Shell => ShellLookup.Contains(word) ? SyntaxTokenKind.Keyword : SyntaxTokenKind.Plain,
        LanguageKind.Css => CssLookup.Contains(word) ? SyntaxTokenKind.Keyword : SyntaxTokenKind.Plain,
        _ => SyntaxTokenKind.Plain
    };

    private static int ReadQuoted(string line, int start, char quote)
    {
        var i = start + 1;
        while (i < line.Length)
        {
            if (line[i] == '\\' && i + 1 < line.Length) { i += 2; continue; }
            if (line[i] == quote) return i + 1;
            i++;
        }
        return line.Length;
    }

    private static int ReadNumber(string line, int start)
    {
        var i = start;
        if (line[i] == '-') i++;
        if (i + 1 < line.Length && line[i] == '0' && line[i + 1] is 'x' or 'X')
        {
            i += 2;
            while (i < line.Length && Uri.IsHexDigit(line[i])) i++;
            return i;
        }
        while (i < line.Length && (char.IsAsciiDigit(line[i]) || line[i] is '.' or '_')) i++;
        while (i < line.Length && char.IsAsciiLetter(line[i])) i++;
        return i;
    }

    private static int ReadIdentifier(string line, int start)
    {
        var i = start;
        while (i < line.Length && (char.IsAsciiLetterOrDigit(line[i]) || line[i] == '_')) i++;
        return i;
    }

    private static int ReadCssIdentifier(string line, int start)
    {
        var i = start;
        while (i < line.Length && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '_' or '-')) i++;
        return i;
    }

    private static List<SyntaxSpan> Coalesce(List<SyntaxSpan> spans)
    {
        if (spans.Count <= 1) return spans;
        var merged = new List<SyntaxSpan>(spans.Count);
        var i = 0;
        while (i < spans.Count)
        {
            var j = i + 1;
            while (j < spans.Count && spans[j].Kind == spans[i].Kind) j++;
            if (j == i + 1)
            {
                merged.Add(spans[i]);
            }
            else if (j == i + 2)
            {
                merged.Add(new SyntaxSpan(spans[i].Text + spans[i + 1].Text, spans[i].Kind));
            }
            else
            {
                var totalLen = 0;
                for (var k = i; k < j; k++) totalLen += spans[k].Text.Length;
                var sb = new StringBuilder(totalLen);
                for (var k = i; k < j; k++) sb.Append(spans[k].Text);
                merged.Add(new SyntaxSpan(sb.ToString(), spans[i].Kind));
            }
            i = j;
        }
        return merged;
    }
}
