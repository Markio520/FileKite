using System.IO.Compression;
using System.Text;
using FileAssistant.Core.Features.Search;
using FileAssistant.Indexing;

namespace FileAssistant.Indexing.Tests;

public sealed class OfficeDocumentSearchTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "FileAssistant-office-search-" + Guid.NewGuid().ToString("N"));

    public OfficeDocumentSearchTests()
    {
        Directory.CreateDirectory(root);
        LocalSearchFiles.ClearDocumentTextCache();
    }

    [Fact]
    public void ContentMatcher_SearchesDocxXlsxPptxOdtAndExtractsSnippet()
    {
        var docx = CreateZipDocument("contract.docx", ("word/document.xml",
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>纸鸢季度采购合同 2026 预算审批通过</w:t></w:r></w:p></w:body></w:document>"));
        var xlsx = CreateZipDocument("budget.xlsx", ("xl/sharedStrings.xml",
            "<sst><si><t>华东区营收汇总</t></si><si><t>ALPHA-9921</t></si></sst>"));
        var pptx = CreateZipDocument("deck.pptx", ("ppt/slides/slide1.xml",
            "<p:sld xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:t>路线图里程碑发布</a:t></p:sld>"));
        var odt = CreateZipDocument("memo.odt", ("content.xml",
            "<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\"><text:p>OpenDocument 全文检索验证</text:p></office:document-content>"));

        var matcher = LocalSearchFiles.ContentMatcher(new SearchRequest { ContentLimitMB = 50 }, CancellationToken.None);
        static SearchFile Item(string p) => new(p, false, new FileInfo(p).Length, File.GetLastWriteTimeUtc(p));

        Assert.True(LocalSearchFiles.SupportsContentSearch(docx));
        Assert.True(matcher(Item(docx), "预算审批"));
        Assert.False(matcher(Item(docx), "不存在的关键词"));

        var snippet = LocalSearchFiles.TryExtractSnippet(docx, "预算审批", 50, CancellationToken.None);
        Assert.NotNull(snippet);
        Assert.Contains("预算审批", snippet);

        Assert.True(matcher(Item(xlsx), "alpha-9921"));
        Assert.True(matcher(Item(pptx), "里程碑发布"));
        Assert.True(matcher(Item(odt), "全文检索验证"));

        // Verify LRU cache invalidates automatically when file content & timestamp change.
        File.SetLastWriteTimeUtc(docx, DateTime.UtcNow.AddSeconds(-10));
        CreateZipDocument("contract.docx", ("word/document.xml",
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>已更新为新版补充协议</w:t></w:r></w:p></w:body></w:document>"));
        Assert.True(matcher(Item(docx), "补充协议"));
        Assert.False(matcher(Item(docx), "预算审批"));
    }

    [Fact]
    public void ContentMatcher_RejoinsFormattingRunsWithoutJoiningSeparateParagraphs()
    {
        var docx = CreateZipDocument("runs.docx", ("word/document.xml", """
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
            <w:body><w:p><w:r><w:t>采购</w:t></w:r><w:r><w:t>协议</w:t></w:r>
            <w:r><w:t xml:space="preserve"> </w:t></w:r><w:r><w:t>通过</w:t><w:tab/><w:t>验证</w:t></w:r></w:p>
            <w:p><w:r><w:t>结束</w:t></w:r></w:p></w:body></w:document>
            """));
        var pptx = CreateZipDocument("runs.pptx", ("ppt/slides/slide1.xml", """
            <p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
            <a:p><a:r><a:t>重大</a:t></a:r><a:r><a:t>进展</a:t></a:r></a:p>
            </p:sld>
            """));
        var matcher = LocalSearchFiles.ContentMatcher(new SearchRequest { ContentLimitMB = 50 }, CancellationToken.None);
        var word = new SearchFile(docx, false, null, null);
        Assert.True(matcher(word, "采购协议 通过 验证"));
        Assert.False(matcher(word, "验证结束"));
        Assert.True(matcher(new SearchFile(pptx, false, null, null), "重大进展"));
    }

    [Fact]
    public void ContentPreviewFindsTheFirstMatchBeyondTheFileHeadAndAcrossReadBlocks()
    {
        var path = Path.Combine(root, "large.txt");
        string before = string.Concat(Enumerable.Repeat("ordinary text\n", 8192));
        string boundary = new('x', 8184);
        File.WriteAllText(path, before + boundary + "firstMATCH here\nsecond FIRSTMATCH\n");
        var query = ContentPreviewQuery.FromRequest(new SearchRequest
        {
            Text = "content:match | content:firstmatch !content:ordinary", ContentLimitMB = 1
        });
        Assert.NotNull(query);
        Assert.Equal(new[] { "match", "firstmatch" }, query.Terms);

        var text = LocalSearchFiles.ReadContentPreview(path, query, default);
        Assert.NotNull(text);
        Assert.StartsWith("…\n", text);
        Assert.Contains("firstMATCH here\nsecond FIRSTMATCH", text);
        Assert.DoesNotContain("ordinary text", text);
        Assert.True(text.Length < 12_000);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => LocalSearchFiles.ReadContentPreview(path, query, cancellation.Token));
    }

    [Fact]
    public void ContentPreviewUsesTheSearchExtractedWordTextBeyondTheOrdinaryPreviewLimit()
    {
        string paragraph = "<w:p><w:r><w:t>同一份正文的前置段落</w:t></w:r></w:p>";
        var path = CreateZipDocument("long.docx", ("word/document.xml",
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" +
            string.Concat(Enumerable.Repeat(paragraph, 1800)) +
            "<w:p><w:r><w:t>首次出现</w:t></w:r><w:r><w:t>高亮词</w:t></w:r></w:p></w:body></w:document>"));
        var query = new ContentPreviewQuery(["首次出现高亮词"], 1);

        Assert.Contains("首次出现高亮词", LocalSearchFiles.ReadContentPreview(path, query, default));
        Assert.Null(LocalSearchFiles.ReadContentPreview(path, new(["无匹配项"], 1), default));
    }

    [Fact]
    public void ContentMatcher_DelegatesPdfExtractionAndCachesByFileStamp()
    {
        var pdf = Path.Combine(root, "report.pdf");
        File.WriteAllText(pdf, "%PDF-1.4 mock");
        int calls = 0;
        var previous = LocalSearchFiles.PdfTextExtractor;
        try
        {
            LocalSearchFiles.PdfTextExtractor = (path, maxChars, ct) =>
            {
                calls++;
                return string.Concat(Enumerable.Repeat("Quarter Financial Summary 2026. ", 200));
            };

            var matcher = LocalSearchFiles.ContentMatcher(new SearchRequest { ContentLimitMB = 50 }, CancellationToken.None);
            var file = new SearchFile(pdf, false, new FileInfo(pdf).Length, File.GetLastWriteTimeUtc(pdf));

            Assert.True(LocalSearchFiles.SupportsContentSearch(pdf));
            Assert.True(matcher(file, "Financial Summary"));
            Assert.True(matcher(file, "2026"));
            Assert.Equal(1, calls); // Second search hits LRU cache!
        }
        finally
        {
            LocalSearchFiles.PdfTextExtractor = previous;
        }
    }

    [Fact]
    public void ContentPreviewArrivesBeforeAllCandidatesAndKeepsExactFinalPagination()
    {
        var source = Directory.CreateDirectory(Path.Combine(root, "preview")).FullName;
        for (int i = 0; i < 180; i++)
            File.WriteAllText(Path.Combine(source, $"{i:D3}.txt"), "project milestone");
        var cache = Path.Combine(root, "cache");
        var store = new IndexCatalog(cache).ForRoot(source);
        using var snapshot = new FileAssistant.Infrastructure.FileSystem.SpaceScanner(cache).Scan(source, null, default);
        store.ReplaceLive(snapshot.Metadata, snapshot.Entries.Count, snapshot.Entries, default, null);
        var request = new SearchRequest { Text = "content:milestone", ContentLimitMB = 50, PageSize = 12, Descending = true };
        var progress = new ContentProgress();
        var page = IndexedFileSearch.Query([store], request, default, null, null, progress);
        var first = Assert.IsType<SearchProgress>(progress.FirstPreview);
        Assert.InRange(first.Examined, 1, 179);
        Assert.Equal(12, first.ContentPreview!.Count);
        Assert.Equal(180, page.Total);
        Assert.Equal("179.txt", page.Items[0].Name);
        Assert.Equal("167.txt", IndexedFileSearch.Query([store], request with { Offset = 12 }, default).Items[0].Name);
    }

    private sealed class ContentProgress : IProgress<SearchProgress>
    {
        public SearchProgress? FirstPreview;
        public void Report(SearchProgress value)
        {
            if (value.ContentPreview is { Count: > 0 }) FirstPreview ??= value;
        }
    }

    [Fact]
    public void ContentMatcher_ExtractsXlsxWhenWorksheetPrecedesSharedStringsWithThousandsOfNumericIndices()
    {
        var sheetBuilder = new StringBuilder("<worksheet><sheetData>");
        for (int row = 1; row <= 5000; row++)
            sheetBuilder.Append($"<row r=\"{row}\"><c r=\"A{row}\" t=\"s\"><v>{row % 2}</v></c><c r=\"B{row}\"><f>SUM(C1:C10)</f><v>987654321</v></c></row>");
        sheetBuilder.Append("<row r=\"5001\"><c r=\"A5001\" t=\"inlineStr\"><is><t>内联补充说明通过</t></is></c></row>");
        sheetBuilder.Append("</sheetData></worksheet>");

        // Crucial real-world Excel ordering: xl/worksheets/sheet1.xml BEFORE xl/sharedStrings.xml!
        var xlsx = CreateZipDocument("reversed-order.xlsx",
            ("xl/worksheets/sheet1.xml", sheetBuilder.ToString()),
            ("xl/sharedStrings.xml", "<sst><si><t>年度采购决算表</t></si><si><t>华南供应链台账</t></si></sst>"));

        var matcher = LocalSearchFiles.ContentMatcher(new SearchRequest { ContentLimitMB = 50 }, CancellationToken.None);
        var item = new SearchFile(xlsx, false, new FileInfo(xlsx).Length, File.GetLastWriteTimeUtc(xlsx));

        Assert.True(matcher(item, "年度采购决算表"));
        Assert.True(matcher(item, "华南供应链台账"));
        Assert.True(matcher(item, "内联补充说明通过"));
    }

    [Fact]
    public void ContentMatcher_SearchesGbkTextRtfAndLegacyOleBinaryDocuments()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding(54936);

        var gbkTxt = Path.Combine(root, "legacy-ansi.txt");
        File.WriteAllBytes(gbkTxt, gbk.GetBytes("客户回款核销清单：华北分部 2026 年第一季度已结清"));

        var rtfPath = Path.Combine(root, "notice.rtf");
        File.WriteAllText(rtfPath, @"{\rtf1\ansi\ansicpg936 {\fonttbl{\f0 SimSun;}}\f0\fs24 \u32440?\u40482?\u39033?\u30446?\u39564?\u25910? RTF Body Ready}", Encoding.ASCII);

        var oleDoc = Path.Combine(root, "archive-2003.doc");
        using (var ms = new MemoryStream())
        {
            ms.Write([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]);
            ms.Write(new byte[504]); // OLE2 512-byte sector header
            ms.Write(Encoding.Unicode.GetBytes("历史归档立项审批书 2024 机密留存"));
            ms.Write(new byte[128]);
            File.WriteAllBytes(oleDoc, ms.ToArray());
        }

        var matcher = LocalSearchFiles.ContentMatcher(new SearchRequest { ContentLimitMB = 50 }, CancellationToken.None);
        static SearchFile Item(string p) => new(p, false, new FileInfo(p).Length, File.GetLastWriteTimeUtc(p));

        Assert.True(matcher(Item(gbkTxt), "回款核销清单"));
        Assert.Contains("华北分部", LocalSearchFiles.TryExtractSnippet(gbkTxt, "华北分部", 50, CancellationToken.None));

        Assert.True(matcher(Item(rtfPath), "纸鸢项目验收"));
        Assert.True(matcher(Item(rtfPath), "RTF Body Ready"));

        Assert.True(matcher(Item(oleDoc), "历史归档立项审批书"));
    }

    [Theory]
    [InlineData(65001)]
    [InlineData(1200)]
    [InlineData(1201)]
    [InlineData(12000)]
    [InlineData(12001)]
    public void SmallTextSearchRespectsUnicodeBom(int codePage)
    {
        var path = Path.Combine(root, "encoded.txt");
        var encoding = Encoding.GetEncoding(codePage);
        File.WriteAllBytes(path, [.. encoding.GetPreamble(), .. encoding.GetBytes("Hello 采购合同 😊")]);
        var matcher = LocalSearchFiles.ContentMatcher(new SearchRequest { ContentLimitMB = 20 }, default);
        var file = new SearchFile(path, false, null, null);
        Assert.True(matcher(file, "hELLO 采购合同"));
        Assert.True(matcher(file, "😊"));
        Assert.False(matcher(file, "预算"));
    }

    [Fact]
    public void IndexedFileSearch_SupportsSearchContentToggleAndColonSpaceSyntax()
    {
        var storeDir = Path.Combine(root, "idx");
        var dataDir = Path.Combine(root, "vol");
        Directory.CreateDirectory(dataDir);

        var docx = CreateZipDocument(Path.Combine(dataDir, "scan_001.docx"), ("word/document.xml",
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>星辰科技保密协议签署版</w:t></w:r></w:p></w:body></w:document>"));
        var namedFile = Path.Combine(dataDir, "星辰科技报价单.png");
        File.WriteAllBytes(namedFile, [0x89, 0x50, 0x4E, 0x47]);
        for (int i = 0; i < 280; i++)
            File.WriteAllText(Path.Combine(dataDir, $"noise_{i:D3}.txt"), "unrelated body");

        var catalog = new IndexCatalog(storeDir);
        var store = catalog.ForRoot(dataDir);
        using (var build = store.BeginColdBuild(default, () => { })!)
        {
            var meta = new FileAssistant.Infrastructure.FileSystem.SpaceScanner(storeDir).ScanToIndex(
                dataDir, null, default, new HashSet<string>(), (entry, parent) =>
                    build.Observe(entry.Name == Path.GetFileName(docx) ? entry with { LogicalBytes = -1 } : entry, parent),
                build.SetDirectoryTotals);
            build.Finish(meta, null, storeDir);
        }

        // 1. Space after content: prefix ("content: 保密协议")
        var withSpace = IndexedFileSearch.Query([store], new SearchRequest { Text = "content: 保密协议", ContentLimitMB = 50 }, default);
        Assert.Equal(docx, Assert.Single(withSpace.Items).FullPath);

        // 2. Fullwidth colon ("正文：保密协议")
        var fullwidth = IndexedFileSearch.Query([store], new SearchRequest { Text = "正文：保密协议", ContentLimitMB = 50 }, default);
        Assert.Equal(docx, Assert.Single(fullwidth.Items).FullPath);

        // 3. Full-text toggle (SearchContent = true) matches BOTH filename ("星辰科技报价单.png") AND document body ("scan_001.docx")!
        var combined = IndexedFileSearch.Query([store], new SearchRequest { Text = "星辰科技", SearchContent = true, ContentLimitMB = 50 }, default);
        Assert.Equal(2, combined.Total);
        Assert.Contains(combined.Items, x => x.FullPath == docx);
        Assert.Contains(combined.Items, x => x.FullPath == namedFile);
    }

    private string CreateZipDocument(string fileName, params (string Entry, string Xml)[] entries)
    {
        var path = Path.Combine(root, fileName);
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entryName, xml) in entries)
        {
            var entry = zip.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(xml);
        }
        return path;
    }

    public void Dispose()
    {
        LocalSearchFiles.ClearDocumentTextCache();
        try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
    }
}
