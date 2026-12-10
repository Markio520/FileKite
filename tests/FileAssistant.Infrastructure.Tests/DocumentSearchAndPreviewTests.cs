using System.IO.Compression;
using FileAssistant.Core.Engines;
using FileAssistant.Infrastructure.Engines;
using FileAssistant.Infrastructure.Engines.Pdf;
using ImageMagick;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace FileAssistant.Infrastructure.Tests;

public sealed class DocumentSearchAndPreviewTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "FileAssistant-doc-preview-" + Guid.NewGuid().ToString("N"));
    private readonly LocalFileProcessingService processing;

    public DocumentSearchAndPreviewTests()
    {
        Directory.CreateDirectory(root);
        processing = new LocalFileProcessingService(new EnginePaths("ffmpeg.exe", Path.Combine(root, "cache")));
    }

    [Fact]
    public void PdfSearchTextExtractor_ExtractsTextFromGeneratedPdf()
    {
        var pdfPath = CreatePdf("invoice.pdf", "FileKite PDF FullText Verification 2026");

        var text = PdfSearchTextExtractor.Extract(pdfPath, 10_000, CancellationToken.None);
        Assert.NotNull(text);
        Assert.Contains("FileKite", text);
        Assert.Contains("FullText Verification 2026", text);
    }

    [Fact]
    public void PdfSearchTextExtractor_CollapsesCjkGlyphSpacesAndReadsPdfWhileHeldOpen()
    {
        var pdfPath = CreatePdf("locked.pdf", "Alpha   Beta   2026");

        // Simulate Edge / WPS / Acrobat holding the PDF open for ReadWrite while FileKite searches it.
        using var openReaderWriter = new FileStream(pdfPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        var text = PdfSearchTextExtractor.Extract(pdfPath, 10_000, CancellationToken.None);
        Assert.NotNull(text);
        Assert.Contains("Alpha Beta 2026", text);

        var sb = new System.Text.StringBuilder();
        PdfSearchTextExtractor.AppendNormalized(sb, "纸  鸢 \t 采 购 合 同 2026   \uFB01nance  Alpha  Beta", 10_000);
        Assert.Equal("纸鸢采购合同 2026 finance Alpha Beta", sb.ToString());
    }

    [Fact]
    public async Task PreviewAsync_RendersPsdCompositeAndPdfCompatibleAi()
    {
        var psdPath = Path.Combine(root, "poster.psd");
        using (var img = new MagickImage(MagickColors.CornflowerBlue, 160, 120))
        {
            img.Write(psdPath, MagickFormat.Psd);
        }

        var psdPreview = await processing.PreviewAsync(psdPath, 400, CancellationToken.None);
        Assert.Equal(PreviewKind.Image, psdPreview.Kind);
        Assert.NotNull(psdPreview.Png);
        Assert.True(psdPreview.Png!.Length > 64);
        Assert.Equal("PSD 合成层", psdPreview.Message);

        // Modern Adobe Illustrator .ai files embed a PDF-compatible stream.
        var aiPath = CreatePdf("logo.ai", "Illustrator Vector Artboard");
        var aiPreview = await processing.PreviewAsync(aiPath, 400, CancellationToken.None);
        Assert.Equal(PreviewKind.Image, aiPreview.Kind);
        Assert.NotNull(aiPreview.Png);
        Assert.True(aiPreview.Png!.Length > 64);
        Assert.Equal("AI 预览", aiPreview.Message);
    }

    [Fact]
    public async Task DocxPreviewReadsParagraphsAndStopsAtItsTextLimitWithoutAnOfficeEngine()
    {
        var path = Path.Combine(root, "验收.DOCX");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
        {
            writer.Write("""
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
                <w:p><w:r><w:t>纸鸢</w:t></w:r><w:r><w:t>合同</w:t></w:r></w:p>
                <w:p><w:r><w:t>第二段</w:t><w:tab/><w:t>表格</w:t></w:r></w:p><w:p><w:r><w:t>
                """);
            writer.Write(new string('字', 70_000));
            writer.Write("不应出现在预览末尾</w:t></w:r></w:p></w:body></w:document>");
        }
        var preview = await processing.PreviewAsync(path, 640, default);
        Assert.Equal(PreviewKind.Text, preview.Kind);
        Assert.StartsWith("纸鸢合同\n第二段\t表格\n", preview.Text);
        Assert.Equal(16_384, preview.Text!.Length);
        Assert.DoesNotContain("不应出现在预览末尾", preview.Text);
        Assert.Contains("仅显示开头", preview.Message);
        Assert.Null(preview.Png);
    }

    private string CreatePdf(string fileName, string text)
    {
        var path = Path.Combine(root, fileName);
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(PageSize.A4);
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        page.AddText(text, 14, new PdfPoint(40, 760), font);
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    public void Dispose()
    {
        try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
    }
}
