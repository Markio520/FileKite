using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.Search;

namespace FileAssistant.Indexing;

public static class LocalSearchFiles
{
    static LocalSearchFiles()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    internal const FileAttributes Hidden = FileAttributes.Hidden | FileAttributes.System;
    private const FileAttributes Unavailable = FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x00440000;
    private const int MaxExtractedDocumentChars = 262_144;
    private const int MaxCachedDocuments = 768;
    private const int MaxCachedBytes = 4 * 1024 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Lazy<Encoding?> Gb18030 = new(() =>
    {
        try { return Encoding.GetEncoding(54936); }
        catch { return null; }
    });

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".log", ".json", ".jsonc", ".xml", ".xaml",
        ".yaml", ".yml", ".ini", ".cfg", ".conf", ".toml", ".html", ".htm", ".css", ".scss",
        ".js", ".jsx", ".ts", ".tsx", ".cs", ".py", ".java", ".go", ".rs", ".c", ".cpp", ".h",
        ".sql", ".ps1", ".bat", ".cmd", ".sh", ".srt", ".vtt"
    };

    private static readonly HashSet<string> ZipDocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".docx", ".docm", ".dotx", ".xlsx", ".xlsm", ".pptx", ".pptm", ".odt", ".ods", ".odp" };

    private static readonly HashSet<string> LegacyDocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".rtf", ".doc", ".xls", ".ppt" };

    private static readonly string[] BaseUpperExtensions = TextExtensions
        .Concat(ZipDocumentExtensions)
        .Concat(LegacyDocumentExtensions)
        .Select(e => e.TrimStart('.').ToUpperInvariant())
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    private static readonly string[] WithPdfUpperExtensions = [.. BaseUpperExtensions, "PDF"];

    public static IReadOnlyList<string> GetSupportedContentExtensionsUpper() =>
        PdfTextExtractor is not null ? WithPdfUpperExtensions : BaseUpperExtensions;

    private readonly record struct DocumentCacheKey(string Path, long Length, long ModifiedUtcTicks);
    private sealed class CachedDocument(string? text, byte[]? compressed, int length)
    {
        public int Cost => (compressed?.Length ?? length * sizeof(char)) + 192 + (Node?.Value.Path.Length ?? 0) * sizeof(char);
        public LinkedListNode<DocumentCacheKey>? Node { get; set; }

        public static CachedDocument Pack(string text)
        {
            if (text.Length >= 512)
            {
                var source = MemoryMarshal.AsBytes(text.AsSpan());
                using var buffer = new MemoryStream();
                using (var deflate = new DeflateStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
                    deflate.Write(source);
                if (buffer.Length < source.Length / 2)
                    return new(null, buffer.ToArray(), text.Length);
            }
            return new(text, null, text.Length);
        }

        public TResult Read<TResult>(Func<ReadOnlySpan<char>, TResult> consume)
        {
            if (text is not null) return consume(text.AsSpan());
            var buffer = ArrayPool<char>.Shared.Rent(length);
            try
            {
                var chars = buffer.AsSpan(0, length);
                using var packed = new MemoryStream(compressed!, writable: false);
                using var deflate = new DeflateStream(packed, CompressionMode.Decompress);
                deflate.ReadExactly(MemoryMarshal.AsBytes(chars));
                return consume(chars);
            }
            finally { ArrayPool<char>.Shared.Return(buffer); }
        }
    }

    private static readonly object CacheGate = new();
    private static readonly Dictionary<DocumentCacheKey, CachedDocument> DocumentCache = [];
    private static readonly LinkedList<DocumentCacheKey> DocumentLru = [];
    private static int cachedBytes;

    /// <summary>Optional PDF text extractor plugged in by the host (e.g. PdfPig in Infrastructure).</summary>
    public static Func<string, int, CancellationToken, string?>? PdfTextExtractor { get; set; }

    public static bool SupportsContentSearch(string path)
    {
        var ext = Path.GetExtension(path);
        return TextExtensions.Contains(ext)
            || ZipDocumentExtensions.Contains(ext)
            || LegacyDocumentExtensions.Contains(ext)
            || (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) && PdfTextExtractor is not null);
    }

    /// <summary>
    /// On full-drive ("Everything") content searches, skip OS/application runtime directories
    /// (Windows, Program Files, AppData, etc.) so user documents return in sub-second time.
    /// Folder-scoped and non-root test volumes are never skipped here.
    /// </summary>
    internal static bool IsGlobalContentNoisePath(string storeRoot, string fullPath)
    {
        if (storeRoot.Length != 3 || storeRoot[1] != ':') return false;
        if (fullPath.Length <= 3) return false;
        var rel = fullPath.AsSpan(3);
        if (rel.StartsWith("Windows\\", StringComparison.OrdinalIgnoreCase) ||
            rel.StartsWith("Program Files\\", StringComparison.OrdinalIgnoreCase) ||
            rel.StartsWith("Program Files (x86)\\", StringComparison.OrdinalIgnoreCase) ||
            rel.StartsWith("ProgramData\\", StringComparison.OrdinalIgnoreCase) ||
            rel.StartsWith("$Recycle.Bin\\", StringComparison.OrdinalIgnoreCase) ||
            rel.StartsWith("System Volume Information\\", StringComparison.OrdinalIgnoreCase) ||
            rel.StartsWith("Recovery\\", StringComparison.OrdinalIgnoreCase) ||
            rel.StartsWith("PerfLogs\\", StringComparison.OrdinalIgnoreCase))
            return true;
        if (rel.StartsWith("Users\\", StringComparison.OrdinalIgnoreCase) &&
            rel.IndexOf("\\AppData\\", StringComparison.OrdinalIgnoreCase) >= 0)
            return true;
        return false;
    }

    public static void ClearDocumentTextCache()
    {
        lock (CacheGate)
        {
            DocumentCache.Clear();
            DocumentLru.Clear();
            cachedBytes = 0;
        }
    }

    public static SearchPage Filter(IReadOnlyList<SearchFile> files, SearchRequest request, string source, CancellationToken token)
        => SearchRules.Filter(files, request, source, cancellationToken: token, contentMatcher: ContentMatcher(request, token), visible: Visibility(request));

    public static Func<SearchFile, bool> Visibility(SearchRequest request)
    {
        if (request.ShowHidden && request.ExcludedDirectories.Count == 0) return _ => true;
        var excluded = new SearchDirectoryFilter(request.ExcludedDirectories);
        var directories = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        bool AllowedDirectory(string path)
        {
            if (directories.TryGetValue(path, out var known)) return known;
            bool visible = !excluded.Excludes(path);
            if (visible && !request.ShowHidden)
            {
                for (var current = path; current != null; current = Path.GetDirectoryName(current))
                {
                    if (directories.TryGetValue(current, out visible)) break;
                    visible = VisibleAttributes(current);
                    if (!visible || request.Scope == SearchScope.Folder && string.Equals(current, request.Folder, StringComparison.OrdinalIgnoreCase)) break;
                }
            }
            if (directories.Count >= 8192) directories.Clear();
            directories[path] = visible;
            return visible;
        }

        return item => item.IsFolder ? AllowedDirectory(item.FullPath) :
            (request.ShowHidden || VisibleAttributes(item.FullPath)) && AllowedDirectory(item.Directory);
    }

    private static bool VisibleAttributes(string path)
    {
        // Windows marks the drive root Hidden/System. Its contents still follow their own attributes.
        if (Path.GetPathRoot(path) == path) return true;
        try { return (File.GetAttributes(path) & Hidden) == 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    public static Func<SearchFile, string, bool> ContentMatcher(SearchRequest request, CancellationToken token) =>
        (file, term) => !file.IsFolder && !file.IsReparsePoint && ContainsText(file.FullPath, term, request.ContentLimitMB, token);

    private static bool IsDocumentExtension(ReadOnlySpan<char> ext) =>
        ZipDocumentExtensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(ext) ||
        LegacyDocumentExtensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(ext) ||
        ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    // Only the opened result is read here. The indexed candidate scan still uses ContainsText.
    public static string? ReadContentPreview(string path, ContentPreviewQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (query.Terms.Count == 0 || query.LimitMB < 0 || !SupportsContentSearch(path)) return null;
        long limit = query.LimitMB == 0 ? long.MaxValue : (long)query.LimitMB * 1024 * 1024;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & Unavailable) != 0 || info.Length == 0 || info.Length > limit) return null;
            if (IsDocumentExtension(info.Extension))
            {
                return ReadDocumentText<string?>(info, info.Extension, token,
                    text => SliceMatchContext(text, FirstMatchOffset(text, query.Terms), 0), null);
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                1, FileOptions.SequentialScan);
            if (stream.Length > limit) return null;
            try
            {
                using var reader = new StreamReader(stream, StrictUtf8, detectEncodingFromByteOrderMarks: true, bufferSize: 8192, leaveOpen: true);
                return ReadMatchContext(reader, query.Terms, token);
            }
            catch (DecoderFallbackException)
            {
                if (Gb18030.Value is not { } gb) return null;
                stream.Position = 0;
                using var reader = new StreamReader(stream, gb, detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
                return ReadMatchContext(reader, query.Terms, token);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException)
        {
            return null;
        }
    }

    private static string? ReadMatchContext(TextReader reader, IReadOnlyList<string> terms, CancellationToken token)
    {
        const int blockSize = 8192;
        int longest = terms.Max(term => term.Length);
        int overlap = PreviewLeadingChars + longest - 1;
        var buffer = ArrayPool<char>.Shared.Rent(overlap + blockSize);
        try
        {
            int carry = 0;
            long discarded = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = reader.ReadBlock(buffer, carry, blockSize);
                var text = buffer.AsSpan(0, carry + read);
                if (text.Contains('\0')) return null;
                int first = FirstMatchOffset(text, terms);
                if (first < text.Length && (read < blockSize || first <= text.Length - longest))
                    return SliceMatchContext(text, first, discarded, hasMore: read == blockSize);
                if (read < blockSize) return null;
                carry = Math.Min(overlap, text.Length);
                discarded += text.Length - carry;
                text[^carry..].CopyTo(buffer);
            }
        }
        finally { ArrayPool<char>.Shared.Return(buffer); }
    }

    private const int PreviewLeadingChars = 64;

    private static int FirstMatchOffset(ReadOnlySpan<char> text, IReadOnlyList<string> terms)
    {
        int first = text.Length;
        foreach (var term in terms)
        {
            int index = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (index >= 0) first = Math.Min(first, index);
        }
        return first;
    }

    private static string? SliceMatchContext(ReadOnlySpan<char> text, int first, long discarded, bool hasMore = false)
    {
        if (first >= text.Length) return null;
        int start = Math.Max(0, first - PreviewLeadingChars);
        int line = text[start..first].LastIndexOf('\n');
        if ((discarded != 0 || start != 0) && line >= 0) start += line + 1;
        if (char.IsLowSurrogate(text[start]) && start < first) start++;
        int end = Math.Min(text.Length, first + 8192);
        bool truncated = hasMore || end < text.Length;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return string.Concat(discarded + start == 0 ? "" : "…\n", text[start..end], truncated ? "\n…" : "");
    }

    public static string? TryExtractSnippet(string path, string term, int? limitMB, CancellationToken token, int contextRadius = 36)
    {
        token.ThrowIfCancellationRequested();
        if (limitMB is null or < 0 || string.IsNullOrEmpty(term)) return null;
        var ext = Path.GetExtension(path);
        long limit = limitMB == 0 ? long.MaxValue : (long)limitMB * 1024 * 1024;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & Unavailable) != 0 || info.Length == 0 || info.Length > limit) return null;
            string? text = null;
            if (IsDocumentExtension(ext))
            {
                text = ReadDocumentText<string?>(info, ext, token, chars =>
                {
                    int match = chars.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                    if (match < 0) return null;
                    int start = Math.Max(0, match - contextRadius);
                    int end = Math.Min(chars.Length, match + term.Length + contextRadius);
                    return string.Concat(start > 0 ? "…" : "", NormalizeSnippet(chars[start..end].ToString()), end < chars.Length ? "…" : "");
                }, null);
                return text;
            }
            else if (TextExtensions.Contains(ext))
            {
                text = ReadPlainTextSample(path, Math.Min(MaxExtractedDocumentChars, 65_536));
            }
            if (string.IsNullOrEmpty(text)) return null;
            int idx = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            int start = Math.Max(0, idx - contextRadius);
            int end = Math.Min(text.Length, idx + term.Length + contextRadius);
            var slice = NormalizeSnippet(text[start..end]);
            return (start > 0 ? "…" : "") + slice + (end < text.Length ? "…" : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException)
        {
            return null;
        }
    }

    private static string NormalizeSnippet(string text)
    {
        var slice = text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        while (slice.Contains("  ", StringComparison.Ordinal))
            slice = slice.Replace("  ", " ", StringComparison.Ordinal);
        return slice;
    }

    internal static bool ContainsText(string path, string term, int? limitMB, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (limitMB is null or < 0 || term.Length == 0) return false;
        var ext = Path.GetExtension(path.AsSpan());
        long limit = limitMB == 0 ? long.MaxValue : (long)limitMB * 1024 * 1024;

        if (IsDocumentExtension(ext))
            return ContainsDocumentText(path, ext.ToString(), term, limit, token);

        if (!TextExtensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(ext)) return false;
        try
        {
            if ((File.GetAttributes(path) & Unavailable) != 0) return false;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            long length = stream.Length;
            if (length == 0 || length > limit) return false;
            if (length <= 32_768) return SmallTextContains(stream, (int)length, term, token);
            try
            {
                return StreamContainsTerm(stream, StrictUtf8, detectBom: true, term, limit, token);
            }
            catch (DecoderFallbackException)
            {
                if (Gb18030.Value is not { } gb) return false;
                stream.Position = 0;
                return StreamContainsTerm(stream, gb, detectBom: false, term, limit, token);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return false;
    }

    private static bool SmallTextContains(FileStream stream, int length, string term, CancellationToken token)
    {
        var bytes = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            int count = stream.ReadAtLeast(bytes.AsSpan(0, length), length, throwOnEndOfStream: false);
            token.ThrowIfCancellationRequested();
            var source = bytes.AsSpan(0, count);
            var encoding = DetectTextEncoding(source, out int bom);
            var chars = ArrayPool<char>.Shared.Rent(count + 2);
            try
            {
                int decoded;
                try { decoded = encoding.GetChars(source[bom..], chars); }
                catch (DecoderFallbackException)
                {
                    if (Gb18030.Value is not { } gb) return false;
                    decoded = gb.GetChars(source, chars);
                }
                var text = chars.AsSpan(0, decoded);
                return !text.Contains('\0') && text.Contains(term, StringComparison.OrdinalIgnoreCase);
            }
            finally { ArrayPool<char>.Shared.Return(chars); }
        }
        finally { ArrayPool<byte>.Shared.Return(bytes); }
    }

    private static readonly Encoding BigEndianUtf32 = new UTF32Encoding(bigEndian: true, byteOrderMark: true);

    private static Encoding DetectTextEncoding(ReadOnlySpan<byte> bytes, out int bom)
    {
        bom = 4;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xff, 0xfe, 0, 0])) return Encoding.UTF32;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0, 0, 0xfe, 0xff])) return BigEndianUtf32;
        bom = 3;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xef, 0xbb, 0xbf])) return Encoding.UTF8;
        bom = 2;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xff, 0xfe])) return Encoding.Unicode;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xfe, 0xff])) return Encoding.BigEndianUnicode;
        bom = 0;
        return StrictUtf8;
    }

    private static bool StreamContainsTerm(FileStream stream, Encoding encoding, bool detectBom, string term, long limit, CancellationToken token)
    {
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: detectBom, bufferSize: 8192, leaveOpen: true);
        var buffer = ArrayPool<char>.Shared.Rent(8192 + term.Length);
        try
        {
            int carry = 0, read;
            while ((read = reader.Read(buffer, carry, 8192)) > 0)
            {
                token.ThrowIfCancellationRequested();
                if (stream.Position > limit) return false;
                var text = buffer.AsSpan(0, carry + read);
                if (text.Contains('\0')) return false;
                if (text.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
                carry = Math.Min(text.Length, term.Length - 1);
                text[^carry..].CopyTo(buffer);
            }
        }
        finally { ArrayPool<char>.Shared.Return(buffer); }
        return false;
    }

    private static string? ReadPlainTextSample(string path, int maxLen)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, FileOptions.SequentialScan);
        var buf = ArrayPool<char>.Shared.Rent(maxLen);
        try
        {
            try
            {
                using var reader = new StreamReader(stream, StrictUtf8, detectEncodingFromByteOrderMarks: true, bufferSize: 8192, leaveOpen: true);
                int count = reader.Read(buf, 0, maxLen);
                if (count > 0 && !buf.AsSpan(0, count).Contains('\0'))
                    return new string(buf, 0, count);
                return null;
            }
            catch (DecoderFallbackException)
            {
                if (Gb18030.Value is not { } gb) return null;
                stream.Position = 0;
                using var reader = new StreamReader(stream, gb, detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
                int count = reader.Read(buf, 0, maxLen);
                return count > 0 && !buf.AsSpan(0, count).Contains('\0') ? new string(buf, 0, count) : null;
            }
        }
        finally { ArrayPool<char>.Shared.Return(buf); }
    }

    private static bool ContainsDocumentText(string path, string ext, string term, long limit, CancellationToken token)
    {
        if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) && PdfTextExtractor is null)
            return false;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & Unavailable) != 0 || info.Length > limit) return false;
            return ReadDocumentText(info, ext, token, chars => chars.Contains(term, StringComparison.OrdinalIgnoreCase), false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException)
        {
            return false;
        }
    }

    private static TResult ReadDocumentText<TResult>(FileInfo info, string ext, CancellationToken token,
        Func<ReadOnlySpan<char>, TResult> consume, TResult missing)
    {
        var key = new DocumentCacheKey(info.FullName, info.Length, info.LastWriteTimeUtc.Ticks);
        CachedDocument? cached;
        lock (CacheGate)
        {
            if (DocumentCache.TryGetValue(key, out cached) && cached.Node is { } node)
            {
                DocumentLru.Remove(node);
                DocumentLru.AddFirst(node);
            }
        }
        if (cached is not null) return cached.Read(consume);

        string? extracted;
        if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            extracted = PdfTextExtractor?.Invoke(info.FullName, MaxExtractedDocumentChars, token);
        }
        else if (ZipDocumentExtensions.Contains(ext))
        {
            extracted = ExtractZipDocumentText(info.FullName, ext, MaxExtractedDocumentChars, token);
        }
        else
        {
            extracted = ExtractLegacyOrRtfText(info.FullName, ext, MaxExtractedDocumentChars, token);
        }
        if (extracted is null) return missing;

        token.ThrowIfCancellationRequested();
        var document = CachedDocument.Pack(extracted);
        lock (CacheGate)
        {
            if (!DocumentCache.ContainsKey(key))
            {
                document.Node = DocumentLru.AddFirst(key);
                DocumentCache[key] = document;
                cachedBytes += document.Cost;
                while ((DocumentCache.Count > MaxCachedDocuments || cachedBytes > MaxCachedBytes)
                    && DocumentLru.Last is { } oldest)
                {
                    if (DocumentCache.Remove(oldest.Value, out var evicted))
                        cachedBytes -= evicted.Cost;
                    DocumentLru.RemoveLast();
                }
            }
        }
        return consume(extracted.AsSpan());
    }

    private static string? ExtractZipDocumentText(string path, string ext, int maxChars, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, FileOptions.SequentialScan);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        var sb = new StringBuilder(4096);
        string lowerExt = ext.ToLowerInvariant();
        bool formattedRuns = lowerExt is ".docx" or ".docm" or ".dotx" or ".pptx" or ".pptm";

        // Excel stores text primarily in sharedStrings.xml, while sheet*.xml can contain tens of thousands
        // of integer shared-string indices (<c t="s"><v>0</v></c>). Always read sharedStrings.xml FIRST!
        IEnumerable<ZipArchiveEntry> entries = lowerExt switch
        {
            ".docx" or ".docm" or ".dotx" => archive.Entries.Where(e =>
                e.FullName.Equals(OfficeXmlText.WordBody, StringComparison.OrdinalIgnoreCase) ||
                (e.FullName.StartsWith("word/header", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) ||
                (e.FullName.StartsWith("word/footer", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(e => e.FullName.Equals(OfficeXmlText.WordBody, StringComparison.OrdinalIgnoreCase) ? 0 : 1),
            ".xlsx" or ".xlsm" => archive.Entries.Where(e =>
                e.FullName.Equals("xl/sharedStrings.xml", StringComparison.OrdinalIgnoreCase) ||
                (e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(e => e.FullName.Equals("xl/sharedStrings.xml", StringComparison.OrdinalIgnoreCase) ? 0 : 1),
            ".pptx" or ".pptm" => archive.Entries.Where(e =>
                (e.FullName.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase) ||
                 e.FullName.StartsWith("ppt/notesSlides/notesSlide", StringComparison.OrdinalIgnoreCase)) &&
                e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)),
            ".odt" or ".ods" or ".odp" => archive.Entries.Where(e =>
                e.FullName.Equals("content.xml", StringComparison.OrdinalIgnoreCase)),
            _ => []
        };

        var xmlSettings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true
        };

        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (sb.Length >= maxChars) break;
            bool isExcelSheet = (lowerExt is ".xlsx" or ".xlsm") &&
                entry.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase);
            try
            {
                using var entryStream = entry.Open();
                if (formattedRuns)
                {
                    OfficeXmlText.AppendRuns(entryStream, sb, maxChars, token);
                    if (sb.Length > 0 && sb.Length < maxChars && sb[^1] != '\n') sb.Append('\n');
                    continue;
                }
                using var reader = XmlReader.Create(entryStream, xmlSettings);
                bool skipSharedIndexValue = false;
                bool inFormula = false;
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (isExcelSheet)
                    {
                        if (reader.NodeType == XmlNodeType.Element)
                        {
                            if (reader.LocalName == "c")
                            {
                                var cellType = reader.GetAttribute("t");
                                skipSharedIndexValue = cellType == "s";
                            }
                            else if (reader.LocalName == "f")
                            {
                                inFormula = true;
                            }
                        }
                        else if (reader.NodeType == XmlNodeType.EndElement)
                        {
                            if (reader.LocalName == "c") skipSharedIndexValue = false;
                            else if (reader.LocalName == "f") inFormula = false;
                        }
                    }

                    if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                    {
                        if (isExcelSheet && (skipSharedIndexValue || inFormula)) continue;
                        var val = reader.Value;
                        if (string.IsNullOrWhiteSpace(val)) continue;
                        if (sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '\n')
                            sb.Append(' ');
                        int remaining = maxChars - sb.Length;
                        if (remaining <= 0) break;
                        sb.Append(val.Length <= remaining ? val : val[..remaining]);
                    }
                    else if (reader.NodeType == XmlNodeType.EndElement &&
                             reader.LocalName is "p" or "row" or "tr" or "br" or "si" &&
                             sb.Length > 0 && sb[^1] != '\n' && sb.Length < maxChars)
                    {
                        sb.Append('\n');
                    }
                }
            }
            catch (XmlException) { }
        }
        return sb.ToString();
    }

    private static string? ExtractLegacyOrRtfText(string path, string ext, int maxChars, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, FileOptions.SequentialScan);
        if (stream.Length < 4) return null;
        Span<byte> header = stackalloc byte[8];
        int headerRead = stream.Read(header);
        stream.Position = 0;

        // Disguised OpenXML ZIP (e.g. .docx renamed to .doc)
        if (headerRead >= 4 && header[0] == 'P' && header[1] == 'K' && header[2] == 3 && header[3] == 4)
        {
            string mappedExt = ext.Equals(".xls", StringComparison.OrdinalIgnoreCase) ? ".xlsx"
                : ext.Equals(".ppt", StringComparison.OrdinalIgnoreCase) ? ".pptx" : ".docx";
            stream.Dispose();
            return ExtractZipDocumentText(path, mappedExt, maxChars, token);
        }

        // RTF document (either .rtf or .doc saved as RTF)
        if (headerRead >= 5 && header[..5].SequenceEqual("{\\rtf"u8))
            return ExtractRtfStream(stream, maxChars, token);

        // OLE2 Compound Binary (.doc / .xls / .ppt)
        if (headerRead >= 8 && header.SequenceEqual(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }))
            return ExtractOle2TextRuns(stream, maxChars, token);

        // Plain XML / HTML / Text saved with .doc or .xls extension
        stream.Dispose();
        return ReadPlainTextSample(path, maxChars);
    }

    private static string ExtractRtfStream(Stream stream, int maxChars, CancellationToken token)
    {
        int maxBytes = (int)Math.Min(stream.Length, 4 * 1024 * 1024);
        var bytes = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            int len = stream.ReadAtLeast(bytes.AsSpan(0, maxBytes), maxBytes, throwOnEndOfStream: false);
            var sb = new StringBuilder(Math.Min(maxChars, 4096));
            var hexRun = new List<byte>(32);
            var gb = Gb18030.Value ?? Encoding.UTF8;
            int depth = 0, skipDepth = int.MaxValue;
            int ucSkip = 1;

            void FlushHex()
            {
                if (hexRun.Count == 0) return;
                var decoded = gb.GetString(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(hexRun));
                hexRun.Clear();
                if (sb.Length < maxChars)
                {
                    int take = Math.Min(decoded.Length, maxChars - sb.Length);
                    sb.Append(decoded.AsSpan(0, take));
                }
            }

            for (int i = 0; i < len && sb.Length < maxChars;)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                byte b = bytes[i];
                if (b == '{') { FlushHex(); depth++; i++; continue; }
                if (b == '}')
                {
                    FlushHex();
                    if (depth == skipDepth) skipDepth = int.MaxValue;
                    depth = Math.Max(0, depth - 1);
                    i++;
                    continue;
                }
                if (depth >= skipDepth) { i++; continue; }
                if (b == '\\')
                {
                    i++;
                    if (i >= len) break;
                    byte next = bytes[i];
                    if (next == '\'' && i + 2 < len && TryHex(bytes[i + 1], bytes[i + 2], out byte hexByte))
                    {
                        hexRun.Add(hexByte);
                        i += 3;
                        continue;
                    }
                    FlushHex();
                    if (next is (byte)'\\' or (byte)'{' or (byte)'}')
                    {
                        sb.Append((char)next);
                        i++;
                        continue;
                    }
                    if (next == '*')
                    {
                        skipDepth = Math.Min(skipDepth, depth);
                        i++;
                        continue;
                    }
                    if (!char.IsAsciiLetter((char)next)) { i++; continue; }
                    int wordStart = i;
                    while (i < len && char.IsAsciiLetter((char)bytes[i])) i++;
                    var word = Encoding.ASCII.GetString(bytes, wordStart, i - wordStart);
                    bool neg = false;
                    if (i < len && bytes[i] == '-') { neg = true; i++; }
                    int num = 0;
                    bool hasNum = false;
                    while (i < len && char.IsAsciiDigit((char)bytes[i]))
                    {
                        hasNum = true;
                        num = num * 10 + (bytes[i] - '0');
                        i++;
                    }
                    if (neg) num = -num;
                    if (i < len && bytes[i] == ' ') i++;

                    if (word is "fonttbl" or "colortbl" or "stylesheet" or "pict" or "info" or "header" or "footer")
                    {
                        skipDepth = Math.Min(skipDepth, depth);
                    }
                    else if (word == "uc" && hasNum && num >= 0 && num <= 8)
                    {
                        ucSkip = num;
                    }
                    else if (word == "u" && hasNum)
                    {
                        int code = num < 0 ? num + 65536 : num;
                        if (code is > 0 and <= 0xFFFF) sb.Append((char)code);
                        for (int s = 0; s < ucSkip && i < len; s++)
                        {
                            if (bytes[i] == '\\' && i + 3 < len && bytes[i + 1] == '\'') i += 4;
                            else i++;
                        }
                    }
                    else if (word is "par" or "line" or "row")
                    {
                        if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
                    }
                    else if (word is "tab" or "cell")
                    {
                        if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
                    }
                    continue;
                }
                if (b is (byte)'\r' or (byte)'\n') { i++; continue; }
                FlushHex();
                if (b >= 32) sb.Append((char)b);
                i++;
            }
            FlushHex();
            return sb.ToString();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    private static bool TryHex(byte hi, byte lo, out byte value)
    {
        static int Nibble(byte c) => c is >= (byte)'0' and <= (byte)'9' ? c - '0'
            : c is >= (byte)'a' and <= (byte)'f' ? c - 'a' + 10
            : c is >= (byte)'A' and <= (byte)'F' ? c - 'A' + 10 : -1;
        int a = Nibble(hi), b = Nibble(lo);
        if (a < 0 || b < 0) { value = 0; return false; }
        value = (byte)((a << 4) | b);
        return true;
    }

    private static string ExtractOle2TextRuns(Stream stream, int maxChars, CancellationToken token)
    {
        // Legacy .doc / .xls / .ppt store Unicode text as contiguous UTF-16LE runs and Latin text as ASCII runs.
        int maxBytes = (int)Math.Min(stream.Length, 8 * 1024 * 1024);
        var buf = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            int len = stream.ReadAtLeast(buf.AsSpan(0, maxBytes), maxBytes, throwOnEndOfStream: false);
            var sb = new StringBuilder(Math.Min(maxChars, 8192));

            // Pass 1: UTF-16LE text runs (both even and odd byte alignments inside OLE sectors)
            for (int parity = 0; parity < 2 && sb.Length < maxChars; parity++)
            {
                int runStart = -1, cjkCount = 0, charCount = 0;
                for (int i = 512 + parity; i + 1 < len && sb.Length < maxChars; i += 2)
                {
                    if (((i - parity) & 8191) == 0) token.ThrowIfCancellationRequested();
                    char ch = (char)(buf[i] | (buf[i + 1] << 8));
                    bool valid = IsLikelyOleUnicodeChar(ch, out bool isCjk);
                    if (valid)
                    {
                        if (runStart < 0) runStart = i;
                        charCount++;
                        if (isCjk) cjkCount++;
                    }
                    else if (runStart >= 0)
                    {
                        if (cjkCount >= 2 || charCount >= 5)
                            AppendUtf16Run(sb, buf.AsSpan(runStart, i - runStart), maxChars);
                        runStart = -1;
                        cjkCount = charCount = 0;
                    }
                }
                if (runStart >= 0 && (cjkCount >= 2 || charCount >= 5) && sb.Length < maxChars)
                    AppendUtf16Run(sb, buf.AsSpan(runStart, (len - runStart) & ~1), maxChars);
            }

            // Pass 2: Printable ASCII text runs (Word/Excel compressed single-byte Latin strings)
            int asciiStart = -1;
            for (int i = 512; i < len && sb.Length < maxChars; i++)
            {
                if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
                byte b = buf[i];
                bool printable = b is (>= 32 and <= 126) or (byte)'\r' or (byte)'\n' or (byte)'\t';
                if (printable)
                {
                    if (asciiStart < 0) asciiStart = i;
                }
                else if (asciiStart >= 0)
                {
                    int runLen = i - asciiStart;
                    if (runLen >= 5)
                    {
                        if (sb.Length > 0 && sb[^1] != '\n') sb.Append(' ');
                        int take = Math.Min(runLen, maxChars - sb.Length);
                        for (int k = 0; k < take; k++) sb.Append((char)buf[asciiStart + k]);
                    }
                    asciiStart = -1;
                }
            }
            return sb.ToString();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    private static bool IsLikelyOleUnicodeChar(char ch, out bool isCjk)
    {
        isCjk = ch is (>= '\u4E00' and <= '\u9FFF') or (>= '\u3000' and <= '\u303F') or (>= '\uFF01' and <= '\uFF5E');
        if (isCjk) return true;
        return ch is (>= ' ' and <= '~') or '\r' or '\n' or '\t' or '—' or '…' or '·' or '“' or '”' or '‘' or '’';
    }

    private static void AppendUtf16Run(StringBuilder sb, ReadOnlySpan<byte> utf16Bytes, int maxChars)
    {
        var chars = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(utf16Bytes);
        if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
        int take = Math.Min(chars.Length, maxChars - sb.Length);
        sb.Append(chars[..take]);
    }
}
