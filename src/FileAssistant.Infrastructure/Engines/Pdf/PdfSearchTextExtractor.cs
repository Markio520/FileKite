using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace FileAssistant.Infrastructure.Engines.Pdf;

/// <summary>Fast, allocation-light PDF text extractor used on demand by content: and full-text search.</summary>
public static class PdfSearchTextExtractor
{
    private static readonly ParsingOptions Options = new()
    {
        ClipPaths = false,
        SkipMissingFonts = true,
        UseLenientParsing = true
    };

    public static string? Extract(string path, int maxChars, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(path) || maxChars <= 0) return null;
        try
        {
            token.ThrowIfCancellationRequested();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 16384, FileOptions.SequentialScan);
            if (stream.Length < 8) return null;
            using var pdf = PdfDocument.Open(stream, Options);
            var sb = new StringBuilder(Math.Min(maxChars, 8192));
            int pageCount = pdf.NumberOfPages;
            for (int pageNum = 1; pageNum <= pageCount; pageNum++)
            {
                token.ThrowIfCancellationRequested();
                if (sb.Length >= maxChars) break;
                string? raw;
                try
                {
                    var page = pdf.GetPage(pageNum);
                    raw = ContentOrderTextExtractor.GetText(page);
                    if (string.IsNullOrWhiteSpace(raw))
                        raw = page.Text;
                }
                catch
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(raw)) continue;
                if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
                AppendNormalized(sb, raw, maxChars);
            }
            return sb.Length == 0 ? string.Empty : sb.ToString();
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return null;
        }
    }

    internal static void AppendNormalized(StringBuilder sb, ReadOnlySpan<char> raw, int maxChars)
    {
        for (int i = 0; i < raw.Length && sb.Length < maxChars; i++)
        {
            char c = raw[i];
            if (c is '\0' or '\u00AD' or '\u200B' or '\uFEFF') continue;
            if (c is '\uFB00' or '\uFB01' or '\uFB02' or '\uFB03' or '\uFB04')
            {
                string lig = c switch
                {
                    '\uFB00' => "ff",
                    '\uFB01' => "fi",
                    '\uFB02' => "fl",
                    '\uFB03' => "ffi",
                    _ => "ffl"
                };
                int take = Math.Min(lig.Length, maxChars - sb.Length);
                sb.Append(lig.AsSpan(0, take));
                continue;
            }
            if (c is ' ' or '\t')
            {
                if (sb.Length == 0 || sb[^1] is ' ' or '\n') continue;
                int nextIdx = i + 1;
                while (nextIdx < raw.Length && raw[nextIdx] is ' ' or '\t' or '\u00AD' or '\u200B') nextIdx++;
                i = nextIdx - 1;
                // PDF glyph positioning frequently inserts spaces between every CJK character ("采 购 合 同").
                // Collapse inter-CJK horizontal spaces so phrase search matches naturally while preserving English spaces.
                if (nextIdx < raw.Length && IsCjk(sb[^1]) && IsCjk(raw[nextIdx]))
                    continue;
                sb.Append(' ');
                continue;
            }
            if (c == '\r')
            {
                if (i + 1 < raw.Length && raw[i + 1] == '\n') i++;
                c = '\n';
            }
            if (c == '\n')
            {
                if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
                continue;
            }
            sb.Append(c);
        }
    }

    private static bool IsCjk(char c) =>
        c is (>= '\u2E80' and <= '\u9FFF')
          or (>= '\uF900' and <= '\uFAFF')
          or (>= '\u3000' and <= '\u303F')
          or (>= '\uFF01' and <= '\uFF60');
}
