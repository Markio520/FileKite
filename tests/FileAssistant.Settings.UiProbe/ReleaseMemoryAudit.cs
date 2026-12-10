using System.Diagnostics;
using System.Runtime.CompilerServices;
using FileAssistant.App.Features.Preview;
using FileAssistant.Core.Features.Search;
using FileAssistant.Indexing;
using FileAssistant.Indexing.Windows;
using FileAssistant.Infrastructure.Engines.Pdf;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using MainApp = FileAssistant.App.App;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private async Task CheckReleaseMemoryAsync(SharedIndexEngine index, string fixture)
    {
        LocalSearchFiles.PdfTextExtractor = PdfSearchTextExtractor.Extract;
        var app = typeof(MainApp);
        app.GetMethod("InstallDesktopShell", InstancePrivate)!.Invoke(this, null);
        await index.SynchronizeAsync();
        await Task.Delay(1000);
        await SampleReleaseMemory("ready");
        uint readyGdi = GetGuiResources(-1, 0);
        if (Environment.GetEnvironmentVariable("FILEKITE_NATIVE_RESOURCE_CHECK") == "1")
        {
            await CheckPreviewNativeResources(fixture);
            return;
        }

        var windows = new List<WeakReference>();
        Window? shell = CreateReusablePreview();
        foreach (var name in Enumerable.Repeat(new[] { "picture.png", "picture.psd", "picture.psb", "drawing.ai", "code.cs", "doc-00.docx" }, 3).SelectMany(names => names))
            windows.Add(await PreviewInWindow(Path.Join(fixture, name), shell));
        windows.Add(await PreviewInWindow(Path.Join(fixture, "picture.png"), shell, closeImmediately: true));
        await SampleReleaseMemory("preview-cycles");
        if (shell is not null)
            Require(GetGuiResources(-1, 0) <= readyGdi + 300, "Repeated preview creation exhausted the GDI object budget.");

        var request = new SearchRequest { Text = "content:releaseauditterm", ContentLimitMB = 50, PageSize = 50 };
        long before = GC.GetTotalAllocatedBytes(precise: true);
        var timer = Stopwatch.StartNew();
        for (int run = 0; run < 6; run++)
        {
            var page = await index.SearchAsync(request, [], null, default);
            Require(page.Total == 24, $"The fixed document search returned {page.Total} results.");
        }
        evidence.Add(new { contentSearches = 6, matchesPerSearch = 24, allocatedBytes = GC.GetTotalAllocatedBytes(true) - before,
            elapsedMs = timer.ElapsedMilliseconds });
        var root = (FrameworkElement)Window.Content;
        foreach (var name in new[] { "doc-00.docx", "pdf-00.pdf", "doc-00.docx", "pdf-00.pdf" })
        {
            var preview = new FilePreviewView { Width = 430, ContentQuery = ContentPreviewQuery.FromRequest(request),
                File = FileAt(Path.Join(fixture, name)) };
            var popup = new Popup { XamlRoot = root.XamlRoot, Child = preview, IsOpen = true };
            await Until(() => ((RichTextBlock)preview.FindName("TextPreview")).TextHighlighters.Count > 0,
                "The document result did not open with a highlight.");
            popup.IsOpen = false;
            popup.Child = null;
        }
        await SampleReleaseMemory("content-cycles");

        app.GetMethod("HideMainWindowToTray", InstancePrivate)!.Invoke(this, null);
        await Task.Delay(4000);
        await SampleReleaseMemory("tray-4s");
        await Task.Delay(5000);
        await SampleReleaseMemory("tray-9s");
        CheckPreviewFilesReleased(fixture);

        // Diagnostic GC is deliberately after the normal memory samples.
        if (shell is not null)
        {
            shell.GetType().GetMethod("Release")!.Invoke(shell, null);
            shell = null;
            windows = [windows[0]];
        }
        for (int i = 0; i < 3; i++)
        {
            await Task.Run(() => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); });
            await Task.Delay(250);
        }
        var retained = windows.Count(window => window.IsAlive);
        evidence.Add(new { closedPreviewWindows = windows.Count, retainedAfterDiagnosticGc = retained });
        await SampleReleaseMemory("diagnostic-gc");
        if (Environment.GetEnvironmentVariable("FILEKITE_ASSERT_PREVIEW_GC") == "1")
            Require(retained == 0, $"{retained} closed preview windows remain alive.");
    }

    private static async Task CheckPreviewNativeResources(string fixture)
    {
        var shell = CreateReusablePreview();
        foreach (var mode in new[] { "plain", "window-extend", "quick-close", "preview-image", "preview", "preview-repeat" })
        {
            for (int run = 0; run < 8; run++)
            {
                if (mode == "quick-close" || mode.StartsWith("preview", StringComparison.Ordinal))
                {
                    await PreviewInWindow(Path.Join(fixture, mode == "preview-image" ? "picture.png" : "code.cs"), shell, mode == "quick-close");
                }
                else
                {
                    var window = new Window { Content = new TextBlock { Text = "Window resource control" } };
                    if (mode == "window-extend") window.ExtendsContentIntoTitleBar = true;
                    window.Activate();
                    await Task.Delay(100);
                    window.Close();
                }
            }
            await Task.Run(() => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); });
            await Task.Delay(500);
            await SampleReleaseMemory(mode);
        }
        shell?.GetType().GetMethod("Release")!.Invoke(shell, null);
        CheckPreviewFilesReleased(fixture);
    }

    private static void CheckPreviewFilesReleased(string fixture)
    {
        foreach (var name in new[] { "picture.png", "picture.psd", "picture.psb", "drawing.ai", "code.cs", "doc-00.docx", "pdf-00.pdf" })
        {
            using var stream = System.IO.File.Open(Path.Join(fixture, name), FileMode.Open, FileAccess.Read, FileShare.None);
        }
    }

    private static Type GlobalPreviewType => typeof(MainApp).Assembly.GetType("FileAssistant.App.Features.Preview.GlobalQuickLookWindow", throwOnError: true)!;

    private static Window? CreateReusablePreview() => (Window?)GlobalPreviewType.GetConstructor(Type.EmptyTypes)?.Invoke(null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> PreviewInWindow(string path, Window? shell, bool closeImmediately = false)
    {
        var type = GlobalPreviewType;
        var files = new SearchFile[] { FileAt(path) };
        var preview = shell ?? (Window)Activator.CreateInstance(type, files, 0)!;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(preview);
        var weak = new WeakReference(preview);
        bool released = false;
        if (shell is null)
        {
            preview.Closed += (_, _) => released = true;
            preview.Activate();
        }
        else type.GetMethod("ShowPreview")!.Invoke(preview, [files, 0]);
        try
        {
            if (!closeImmediately)
            {
                var content = (FrameworkElement)preview.Content;
                await Until(() => Elements(content).OfType<Image>().Any(image => image.Source is not null) ||
                    Elements(content).OfType<RichTextBlock>().Any(text => text.Blocks.Count > 0),
                    $"Preview did not load: {Path.GetFileName(path)}.");
            }
        }
        finally
        {
            if (shell is not null && closeImmediately)
                SendWaveMessage(hwnd, 0x0010, 0, 0); // WM_CLOSE, the caption's close path.
            else type.GetMethod("ClosePreview")!.Invoke(preview, null);
        }
        if (shell is null)
        {
            await Until(() => released, "Preview window was not released.");
            await Until(() => !IsWindow(hwnd), "Preview HWND was not destroyed.");
        }
        else
        {
            var content = (FrameworkElement)preview.Content;
            Require(!preview.AppWindow.IsVisible &&
                Elements(content).OfType<Image>().All(image => image.Source is null) &&
                Elements(content).OfType<RichTextBlock>().All(text => text.Blocks.Count == 0), "Hidden preview still holds the last file.");
        }
        return weak;
    }

    private static SearchFile FileAt(string path) => new(path, false, new FileInfo(path).Length, File.GetLastWriteTimeUtc(path));

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hwnd);

    private static async Task SampleReleaseMemory(string state)
    {
        using var process = Process.GetCurrentProcess();
        for (int sample = 0; sample < 3; sample++)
        {
            process.Refresh();
            var info = new MemoryCounters { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryCounters>() };
            Require(GetProcessMemoryInfo(process.Handle, ref info, info.Size) && info.PrivateWorking > 0, "Private working set unavailable.");
            evidence.Add(new { state, sample, privateWorkingBytes = (ulong)info.PrivateWorking, privateCommitBytes = (ulong)info.Committed,
                managedBytes = GC.GetTotalMemory(false), handles = process.HandleCount, userObjects = GetGuiResources(process.Handle, 1),
                gdiObjects = GetGuiResources(process.Handle, 0) });
            await Task.Delay(250);
        }
    }
}
