using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.Organize;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Engines.Images;
using FileAssistant.Infrastructure.Engines.Documents;
using FileAssistant.Infrastructure.Engines.Media;
using FileAssistant.Infrastructure.Engines.Pdf;
using ImageMagick;

namespace FileAssistant.Infrastructure.Engines;

/// <summary>Shared local engines. Preview caches are never used as conversion inputs.</summary>
public sealed class LocalFileProcessingService(EnginePaths paths, BatchExecutionSlots? slots = null,
    Action<string, FileAssistant.Core.Features.Organize.FileStamp>? convertedOutput = null) : IFileProcessingService
{
    private const int PreviewConcurrency = 2;
    private readonly SemaphoreSlim previewGate = new(PreviewConcurrency, PreviewConcurrency);
    private readonly SemaphoreSlim clearGate = new(1, 1);
    // The same cache key must not dispatch two native renders. Stripes are
    // bounded even for an arbitrarily long sequence of different thumbnails.
    private readonly SemaphoreSlim[] previewKeys = Enumerable.Range(0, 16).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly object cacheBudget = new();
    private int cacheCount = -1;
    private long cacheBytes;
    private long cacheCheckedAt;
    private readonly BatchExecutionSlots executionSlots = slots ?? new(1);
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".jsonc", ".csv", ".tsv", ".xml", ".xaml", ".csproj", ".props", ".targets",
        ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".log", ".cs", ".js", ".mjs", ".cjs", ".jsx", ".ts", ".tsx",
        ".vue", ".css", ".scss", ".less", ".html", ".htm", ".py", ".go", ".rs", ".java", ".kt", ".c", ".h", ".cpp", ".hpp",
        ".sql", ".sh", ".bash", ".ps1", ".bat", ".cmd", ".gitignore", ".env"
    };

    private static bool IsDesignPreview(string extension) =>
        extension.Equals(".psd", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".psb", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".ai", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<ProcessingEngineInfo> Engines =>
    [
        Describe("magick", "Magick.NET", typeof(MagickImage), "图片预览、图片格式转换", () => _ = MagickNET.Version),
        new("ffmpeg", "FFmpeg", paths.HasFfmpegOverride ? "自定义" : EnginePackageCatalog.Ffmpeg.Version, "视频首帧、音频与视频格式转换", FfmpegReady(), Path.GetDirectoryName(paths.FfmpegExecutable)!),
        new("libreoffice", "LibreOffice 文档引擎", EnginePackageCatalog.LibreOffice.Version, "文本文档、表格、演示互转与 PDF 输出（按需下载）",
            paths.OfficeExecutable is { } office && File.Exists(office), paths.OfficeExecutable ?? "设置 → 引擎管理 → 下载文档引擎"),
        Describe("pdfium", "PDFium / PDFiumCore", typeof(PDFiumCore.fpdfview), "PDF 首页预览、页面导出图片", PdfiumEngine.EnsureAvailable),
        Describe("pdfpig", "PdfPig", typeof(UglyToad.PdfPig.Writer.PdfDocumentBuilder), "图片/多页 TIFF 生成 PDF、PDF 提取文字")
    ];

    // Routing only needs the external package status. Native codec diagnostics run in engine management.
    public bool IsEngineAvailable(string id) => id switch
    {
        "ffmpeg" => FfmpegReady(),
        "libreoffice" => paths.OfficeExecutable is { } office && File.Exists(office),
        _ => Engines.Any(engine => engine.Id == id && engine.IsAvailable)
    };

    private bool FfmpegReady() => paths.HasFfmpegOverride ? File.Exists(paths.FfmpegExecutable) && File.Exists(paths.FfprobeExecutable) : new[] { "ffmpeg.exe", "ffprobe.exe", "avcodec-62.dll", "avdevice-62.dll", "avfilter-11.dll", "avformat-62.dll", "avutil-60.dll", "swresample-6.dll", "swscale-9.dll" }
        .All(name => File.Exists(Path.Combine(Path.GetDirectoryName(paths.FfmpegExecutable)!, name)));
    private static ProcessingEngineInfo Describe(string id, string name, Type type, string capabilities, Action? check = null)
    {
        var available = true;
        try { check?.Invoke(); } catch (Exception) { available = false; }
        return new(id, name, type.Assembly.GetName().Version?.ToString() ?? "未知", capabilities, available, Path.GetDirectoryName(type.Assembly.Location)!);
    }

    public async Task<PreviewResult> PreviewAsync(string path, int maximumEdge, CancellationToken token)
    {
        path = LocalPath(path);
        maximumEdge = Math.Clamp(maximumEdge, 128, 2048);
        try
        {
            return await Task.Run(async () =>
            {
                token.ThrowIfCancellationRequested();
                if (Directory.Exists(path)) return new PreviewResult(PreviewKind.Unsupported, Message: "文件夹");
                var stamp = Stamp(path);
                RejectMetadataFile(path);
                var extension = Path.GetExtension(path);
                if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
                {
                    var preview = ReadWordPreview(path, token);
                    Verify(stamp);
                    return preview;
                }
                if (TextExtensions.Contains(extension))
                {
                    using var input = File.OpenRead(path);
                    var buffer = new byte[Math.Min(input.Length, 32_768)];
                    var count = await input.ReadAsync(buffer, token);
                    using var textStream = new MemoryStream(buffer, 0, count);
                    using var reader = new StreamReader(textStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    var text = await reader.ReadToEndAsync(token);
                    if (text.Contains('\0')) return new PreviewResult(PreviewKind.Unsupported, Message: "此文件没有可显示的文本预览。");
                    return new PreviewResult(PreviewKind.Text, Text: text, Message: input.Length > count ? "仅预览文件开头" : null);
                }
                var isDesign = IsDesignPreview(extension);
                var kind = extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? PreviewKind.Pdf :
                    FfmpegEngine.Extensions.Contains(extension) ? PreviewKind.Video :
                    (ConversionCapabilities.IsImage(path) || isDesign) ? PreviewKind.Image : PreviewKind.Unsupported;
                if (kind == PreviewKind.Unsupported) return new PreviewResult(kind, Message: "暂不支持此格式的内容预览。");
                var key = System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{stamp.Path}|{stamp.Length}|{stamp.ModifiedUtcTicks}|{maximumEdge}|preview-v1")));
                var cache = Path.Combine(paths.CacheDirectory, key + ".png");
                byte[]? rendered = null;
                if (!File.Exists(cache))
                {
                    var stripe = previewKeys[key[0] & 15];
                    await stripe.WaitAsync(token);
                    try
                    {
                        if (!File.Exists(cache))
                        {
                            await previewGate.WaitAsync(token);
                            try
                            {
                                Directory.CreateDirectory(paths.CacheDirectory);
                                var temporary = Path.Combine(paths.CacheDirectory, Guid.NewGuid().ToString("N") + ".png");
                                try
                                {
                                    if (kind == PreviewKind.Video)
                                        await new FfmpegEngine(paths.FfmpegExecutable).PreviewAsync(path, temporary, maximumEdge, token);
                                    else
                                    {
                                        byte[] png;
                                        if (kind == PreviewKind.Pdf)
                                        {
                                            using var image = PdfiumEngine.Render(path, 0, 150, maximumEdge, token);
                                            png = image.ToByteArray(MagickFormat.Png);
                                        }
                                        else if (extension.Equals(".ai", StringComparison.OrdinalIgnoreCase))
                                        {
                                            png = RenderIllustratorPreview(path, maximumEdge, token);
                                        }
                                        else png = MagickImageEngine.Preview(path, maximumEdge, token);
                                        token.ThrowIfCancellationRequested();
                                        await File.WriteAllBytesAsync(temporary, png, token);
                                        rendered = png;
                                    }
                                    Verify(stamp); token.ThrowIfCancellationRequested();
                                    File.Move(temporary, cache, overwrite: true);
                                    AccountPreview(cache, rendered?.Length);
                                }
                                finally { DeleteTemporary(temporary); }
                            }
                            finally { previewGate.Release(); }
                        }
                    }
                    finally { stripe.Release(); }
                }
                token.ThrowIfCancellationRequested();
                Verify(stamp);
                var previewMessage = kind switch
                {
                    PreviewKind.Video => "视频首帧",
                    PreviewKind.Pdf => "PDF 首页",
                    _ when extension.Equals(".psd", StringComparison.OrdinalIgnoreCase) => "PSD 合成层",
                    _ when extension.Equals(".psb", StringComparison.OrdinalIgnoreCase) => "PSB 合成层",
                    _ when extension.Equals(".ai", StringComparison.OrdinalIgnoreCase) => "AI 预览",
                    _ => null
                };
                return new PreviewResult(kind, Png: rendered ?? await File.ReadAllBytesAsync(cache, token), Message: previewMessage);
            }, token);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        { throw Friendly(error); }
    }

    private static PreviewResult ReadWordPreview(string path, CancellationToken token)
    {
        const int maxChars = 16_384;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        var body = archive.GetEntry(OfficeXmlText.WordBody);
        if (body is null) return new(PreviewKind.Unsupported, Message: "未找到 Word 文档正文。");
        using var xml = body.Open();
        var text = new StringBuilder(2048);
        OfficeXmlText.AppendRuns(xml, text, maxChars + 1, token, preserveBreaks: true);
        if (text.Length == 0) return new(PreviewKind.Unsupported, Message: "此 Word 文档没有可提取的文字。");
        bool shortened = text.Length > maxChars;
        if (shortened) text.Length = char.IsHighSurrogate(text[maxChars - 1]) ? maxChars - 1 : maxChars;
        return new(PreviewKind.Text, Text: text.ToString().TrimEnd(),
            Message: shortened ? "Word 正文速览 · 仅显示开头" : "Word 正文速览");
    }

    public async Task ClearPreviewCacheAsync(CancellationToken token)
    {
        // Serialize clear requests before acquiring all render permits. Otherwise
        // two concurrent clears could each hold one permit and wait forever.
        await clearGate.WaitAsync(token).ConfigureAwait(false);
        var acquired = 0;
        try
        {
            for (; acquired < PreviewConcurrency; acquired++)
                await previewGate.WaitAsync(token).ConfigureAwait(false);
            await Task.Run(() =>
            {
                lock (cacheBudget) cacheCount = -1;
                CopyFileSystem.CheckPath(paths.CacheDirectory);
                if (!Directory.Exists(paths.CacheDirectory)) return;
                foreach (var image in new DirectoryInfo(paths.CacheDirectory).EnumerateFiles("*.png", SearchOption.TopDirectoryOnly))
                {
                    token.ThrowIfCancellationRequested();
                    if ((image.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    CopyFileSystem.CheckPath(image.FullName);
                    image.Delete();
                }
            }, token).ConfigureAwait(false);
        }
        finally
        {
            if (acquired > 0) previewGate.Release(acquired);
            clearGate.Release();
        }
    }

    public Task<ConversionPlan> CreatePlanAsync(ConversionRequest request, CancellationToken token)
        => Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            request.Options.Validate();
            var media = new FfmpegConverter(paths.FfmpegExecutable, paths.FfprobeExecutable);
            var office = paths.OfficeExecutable;
            var sources = new List<ProcessingSource>();
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var supplied in request.Paths)
            {
                token.ThrowIfCancellationRequested();
                var path = supplied;
                try
                {
                    path = LocalPath(path);
                    if (!known.Add(path)) continue;
                    if (Directory.Exists(path)) { sources.Add(new(path, 0, 0, Error: "当前转换不接受文件夹。")); continue; }
                    var source = Stamp(path);
                    if (request.Collision == ConversionCollision.Overwrite)
                    {
                        using var stream = File.OpenRead(path);
                        source = source with { Identity = WindowsCopyFile.Stamp(stream).Identity };
                    }
                    RejectMetadataFile(path);
                    if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                        source = source with { PdfPages = PdfiumEngine.PageCount(path) };
                    else if (ConversionCapabilities.IsOffice(path))
                    {
                        if (office is null || !File.Exists(office))
                            source = source with { Error = "文档引擎尚未安装，请前往设置 → 引擎管理下载 LibreOffice。" };
                        else if (ConversionCapabilities.IsSpreadsheet(path) && request.Target is ConversionTarget.Csv or ConversionTarget.Tsv)
                            source = source with { Sheets = await new LibreOfficeEngine(office).GetSheetsAsync(path, request, token) };
                    }
                    else if (ConversionCapabilities.IsAudio(path) || ConversionCapabilities.IsVideo(path))
                        source = source with { AudioTracks = await media.CheckAsync(path, request, token) };
                    else if (ConversionCapabilities.IsImage(path))
                    {
                        source = source with { Frames = MagickImageEngine.FrameCount(path) };
                        if (request.Target == ConversionTarget.Pdf && !(ConversionCapabilities.IsTiff(path) && request.Options.AllTiffPages) && request.Options.Frame > source.Frames)
                            source = source with { Error = $"帧/页不存在（共 {source.Frames} 帧/页）。" };
                    }
                    else if (!ConversionCapabilities.IsImage(path))
                        source = source with { Error = "当前尚未接入此文件格式。" };
                    sources.Add(source);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) { sources.Add(new(path, 0, 0, Error: Friendly(error).Message)); }
            }
            var destination = request.Location == OutputLocation.Fixed ? LocalPath(request.OutputDirectory) : "";
            return ConversionPlanner.Create(request with { Paths = request.Paths.ToArray(), OutputDirectory = destination },
                sources, path => File.Exists(path) || Directory.Exists(path), path => CopyFileSystem.Target(path, false, token)?.Stamp);
        }, token);

    public Task<ConversionReport> ConvertAsync(ConversionPlan plan, IProgress<ProcessingProgress>? progress, CancellationToken token)
        => Task.Run(async () =>
        {
            var results = new ConversionItemResult[plan.Items.Count];
            var sources = plan.Items.SelectMany(item => item.Sources).Select(source => source.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var plannedOutputs = plan.Items.Where(item => item.CanRun).Select(item => item.OutputPath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var media = new FfmpegConverter(paths.FfmpegExecutable, paths.FfprobeExecutable);
            var office = paths.OfficeExecutable;
            var completed = 0;
            var total = plan.ReadyCount;
            var progressGate = new object();
            var active = new Dictionary<int, string>();
            void Update()
            {
                var message = active.Count == 0 ? $"已处理 {completed:N0}/{total:N0} 项" : $"正在转换 {active.Values.First()}";
                progress?.Report(new(completed, total, message));
            }
            // The shared budget can change while these workers wait. Ordered results match the approved plan.
            var options = new ParallelOptions { MaxDegreeOfParallelism = slots is null ? 1 : 8 };
            await Parallel.ForEachAsync(Enumerable.Range(0, plan.Items.Count), options, async (index, _) =>
            {
                var item = plan.Items[index];
                if (!item.CanRun) { results[index] = new(item, null, item.Error ?? "项目不能转换。"); return; }
                try
                {
                    using var slot = await executionSlots.EnterAsync(token);
                    lock (progressGate) { active[index] = item.SourceLabel; Update(); }
                    results[index] = await ConvertItemAsync(item, plan, sources, plannedOutputs, media, office, token);
                }
                catch (OperationCanceledException) { results[index] = new(item, null, "已取消，尚未完成。"); }
                catch (Exception error) { results[index] = new(item, null, Friendly(error).Message); }
                lock (progressGate)
                {
                    completed++;
                    active.Remove(index);
                    Update();
                }
            });
            return new ConversionReport(results, token.IsCancellationRequested);
        }, CancellationToken.None);

    private async Task<ConversionItemResult> ConvertItemAsync(ConversionPlanItem item, ConversionPlan plan,
        HashSet<string> sources, HashSet<string> plannedOutputs, FfmpegConverter media, string? office, CancellationToken token)
    {
        if (item.Sources.Count == 0 || item.Sources.Any(source => !ConversionCapabilities.GetTargets(source.Path, includeSameFormat: true).Contains(plan.Request.Target)))
            throw new FileProcessingException("此文件不能转换为所选格式，请重新预览计划。");
        var directory = LocalPath(plan.Request.DirectoryFor(item.Sources[0].Path));
        var target = LocalPath(item.OutputPath!);
        if (!string.Equals(Path.GetDirectoryName(target), directory, StringComparison.OrdinalIgnoreCase) || sources.Contains(target))
            throw new FileProcessingException("输出路径不属于此转换计划，已停止此项。");
        foreach (var source in item.Sources) Verify(source);
        if (Exists(target) && item.OverwriteTarget is null)
        {
            if (plan.Request.Collision == ConversionCollision.Skip) return Skipped();
            if (plan.Request.Conflict != ConversionCollision.Number) throw new FileProcessingException("输出位置已被其他文件占用，请重新预览计划。");
        }
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, ".fileassistant-" + Guid.NewGuid().ToString("N") + ".tmp");
        ConversionItemResult result;
        try
        {
            if (ConversionCapabilities.IsOffice(item.Sources[0].Path))
            {
                if (office is null) throw new FileProcessingException("文档引擎尚未安装，请前往设置 → 引擎管理。");
                await new LibreOfficeEngine(office).ConvertAsync(item.Sources[0].Path, temporary, plan.Request, item.Sheet, token);
            }
            else if (ConversionCapabilities.IsAudioTarget(plan.Request.Target) || ConversionCapabilities.IsVideoTarget(plan.Request.Target))
                await media.ConvertAsync(item.Sources[0].Path, temporary, plan.Request, token);
            else using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (plan.Request.Target == ConversionTarget.Pdf) PdfPigEngine.Create(item.Sources, stream, token, plan.Request.Options);
                else if (plan.Request.Target == ConversionTarget.Txt) PdfPigEngine.ExtractText(item.Sources[0].Path, stream, token, plan.Request.Options.Encoding);
                else if (item.PdfPage is { } page)
                {
                    using var image = PdfiumEngine.Render(item.Sources[0].Path, page, plan.Request.PdfDpi, null, token);
                    MagickImageEngine.Resize(image, plan.Request.Options.MaximumEdge);
                    token.ThrowIfCancellationRequested();
                    MagickImageEngine.Write(image, stream, plan.Request.Target, plan.Request.Quality);
                }
                else MagickImageEngine.Convert(item.Sources[0].Path, stream, plan.Request, item.ImageFrame ?? plan.Request.Options.Frame - 1, token);
                stream.Flush(flushToDisk: true);
            }
            foreach (var source in item.Sources) Verify(source);
            token.ThrowIfCancellationRequested();
            var outputStamp = convertedOutput is null ? null : CopyFileSystem.Stamp(temporary, false, token);
            if (item.OverwriteTarget is { } expected)
            {
                if (plan.Request.Collision != ConversionCollision.Overwrite || !CopyFileSystem.Same(expected, CopyFileSystem.Stamp(target, false, token)))
                    throw new FileProcessingException("同名目标在预览后已变化，请重新预览。");
                File.Replace(temporary, target, null);
            }
            else
            {
                var original = target;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    try { File.Move(temporary, target, overwrite: false); break; }
                    catch (IOException) when (Exists(target) && plan.Request.Conflict == ConversionCollision.Number)
                    {
                        target = CopyPlanner.Number(original, false, path => Exists(path) || sources.Contains(path) || plannedOutputs.Contains(path));
                    }
                }
            }
            var info = new FileInfo(target);
            if (outputStamp is not null) convertedOutput!.Invoke(target, outputStamp);
            result = new(item with { OutputPath = target }, new(target, info.Length, info.LastWriteTimeUtc, item.Sources.Select(source => source.Path).ToArray()), "已完成");
        }
        catch (IOException) when (plan.Request.Collision == ConversionCollision.Skip && Exists(target)) { result = Skipped(); }
        catch (OperationCanceledException) { result = new(item, null, "已取消此项。"); }
        catch (Exception error) { result = new(item, null, Friendly(error).Message); }
        try { File.Delete(temporary); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { result = result with { Message = result.Message + $" 临时文件清理失败：{temporary}" }; }
        return result;

        static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
        ConversionItemResult Skipped() => new(item, null, $"已跳过同名输出：{Path.GetFileName(target)}") { Skipped = true };
    }

    private static byte[] RenderIllustratorPreview(string path, int maximumEdge, CancellationToken token)
    {
        try
        {
            using var image = PdfiumEngine.Render(path, 0, 150, maximumEdge, token);
            return image.ToByteArray(MagickFormat.Png);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            try { return MagickImageEngine.Preview(path, maximumEdge, token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                throw new FileProcessingException("此 AI 文件未包含 PDF 兼容预览流，暂无法直接预览。", error);
            }
        }
    }

    private static string LocalPath(string supplied)
    {
        if (!Path.IsPathFullyQualified(supplied) || supplied.Contains("://", StringComparison.Ordinal) || supplied.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new FileProcessingException("请选择实际文件或完整的输出文件夹路径。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(supplied));
    }
    private static void RejectMetadataFile(string path)
    {
        using var input = File.OpenRead(path);
        Span<byte> header = stackalloc byte[4];
        // AppleDouble's magic identifies metadata even when renamed; names alone are not reliable.
        if (input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length &&
            BinaryPrimitives.ReadUInt32BigEndian(header) == 0x00051607)
            throw new FileProcessingException($"{Path.GetFileName(path)} 是 macOS 附带的元数据文件，无法预览或转换。请添加对应原文件（通常在 __MACOSX 文件夹外，文件名不带“._”前缀）。");
    }
    private static ProcessingSource Stamp(string path)
    {
        var file = new FileInfo(path);
        return new(path, file.Length, file.LastWriteTimeUtc.Ticks);
    }
    private static void Verify(ProcessingSource source)
    {
        var actual = Stamp(source.Path);
        if (actual.Length != source.Length || actual.ModifiedUtcTicks != source.ModifiedUtcTicks)
            throw new FileProcessingException("输入文件已变化，请重新预览转换计划。");
    }
    private static FileProcessingException Friendly(Exception error) => error switch
    {
        FileProcessingException processing => processing,
        MagickException magick => new("无法读取图片内容，请确认文件未损坏且实际格式与扩展名一致，再重新添加。", magick),
        FileNotFoundException or DirectoryNotFoundException => new("文件或目录已移动、删除，请重新添加。", error),
        UnauthorizedAccessException => new("没有访问此文件或输出位置的权限。", error),
        DllNotFoundException or BadImageFormatException => new("本地引擎组件不可用，请检查安装或引擎管理。", error),
        IOException => new("无法读写文件，请检查占用、磁盘空间或输出位置后重试。", error),
        _ => new("无法处理此文件，文件可能损坏或格式不支持。", error)
    };
    private static void DeleteTemporary(string path)
    { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    private void AccountPreview(string cache, int? length)
    {
        const int maxCount = 200;
        const long maxBytes = 256L * 1024 * 1024;
        lock (cacheBudget)
        {
            try
            {
                cacheBytes += length ?? new FileInfo(cache).Length;
                // Amortize the directory sort. Leave headroom after eviction, and
                // periodically take other processes' inserts/deletes into account.
                if (cacheCount >= 0 && ++cacheCount <= maxCount && cacheBytes <= maxBytes &&
                    Environment.TickCount64 - cacheCheckedAt < 60_000) return;
                cacheCount = 0;
                cacheBytes = 0;
                cacheCheckedAt = Environment.TickCount64;
                foreach (var file in new DirectoryInfo(paths.CacheDirectory).EnumerateFiles("*.png")
                    .Where(file => file.Name.Length == 68 && file.Name.AsSpan(0, 64).IndexOfAnyExcept("0123456789ABCDEF") < 0 &&
                        (file.Attributes & FileAttributes.ReparsePoint) == 0)
                    .OrderByDescending(file => file.LastWriteTimeUtc))
                {
                    if (cacheCount >= 176 || cacheBytes + file.Length > maxBytes * 7 / 8)
                        DeleteTemporary(file.FullName);
                    else { cacheBytes += file.Length; cacheCount++; }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { cacheCount = -1; }
        }
    }
}
