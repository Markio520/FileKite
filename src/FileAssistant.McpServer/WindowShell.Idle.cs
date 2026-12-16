using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace FileAssistant.McpServer;

internal sealed partial class WindowShell
{
    // All WebView calls stay on this window's STA. A snapshot never crosses a
    // session or even a second open request from the same client.
    internal static bool CanResume(JsonElement initial, JsonElement snapshot)
    {
        if (snapshot.ValueKind != JsonValueKind.Object ||
            !snapshot.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.Object ||
            initial.TryGetProperty("review", out var review) && review.ValueKind == JsonValueKind.Object ||
            initial.TryGetProperty("waitForSelection", out var wait) && wait.ValueKind == JsonValueKind.True)
            return false;
        return Matches("sessionId") && Matches("viewId");

        bool Matches(string key) => initial.TryGetProperty(key, out var owner) && owner.ValueKind == JsonValueKind.String &&
            !string.IsNullOrEmpty(owner.GetString()) && state.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.String && value.GetString() == owner.GetString();
    }

    private void SetMinimized(bool minimized)
    {
        if (controller == null)
        {
            if (!minimized && initialized && !closing)
            {
                restoringRenderer = true;
                Native.InvalidateRect(hwnd, 0, true);
                Initialize();
            }
            return;
        }
        if (minimized)
        {
            controller.IsVisible = false;
            if (!connected || hidden != null) return;
            hidden = new();
            SuspendAsync(controller.CoreWebView2, hidden.Token);
            return;
        }
        if (hidden != null)
        {
            hidden.Cancel();
            hidden.Dispose();
            hidden = null;
            Resume(controller.CoreWebView2);
        }
        if (publishOnRestore && connected)
        {
            publishOnRestore = false;
            Publish();
        }
        if (!restoringRenderer && !controller.IsVisible) controller.IsVisible = true;
    }

    private static void Resume(CoreWebView2 web)
    {
        try { web.Resume(); }
        catch (Exception e) when (e is COMException or InvalidOperationException or NotImplementedException) { }
    }

    private async void SuspendAsync(CoreWebView2 web, CancellationToken token)
    {
        try
        {
            await Task.Delay(600, token);
            if (!Current()) return;
            await web.TrySuspendAsync();
            if (!Current()) return;
            await Task.Delay(TimeSpan.FromSeconds(45), token);
            if (!Current()) return;
            web.Resume();
            string json = await web.ExecuteScriptAsync("window.fileKiteIdleView?.() ?? null");
            if (!Current()) return;
            if (json.Length <= 512 * 1024)
            {
                using var doc = JsonDocument.Parse(json);
                lock (dataGate)
                    if (CanResume(latest, doc.RootElement)) idleView = doc.RootElement.Clone();
                if (idleView.HasValue)
                {
                    CloseRenderer();
                    return;
                }
            }
            await web.TrySuspendAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) when (e is COMException or InvalidOperationException or NotImplementedException or JsonException)
        {
            // Older runtimes can lack suspension. Leave the hidden controller intact.
        }
        finally
        {
            if (!closing && controller?.CoreWebView2 == web && hidden == null) Resume(web);
        }

        bool Current() => !token.IsCancellationRequested && !closing && Native.IsIconic(hwnd) &&
            controller?.CoreWebView2 == web;
    }

    private void CloseRenderer()
    {
        hidden?.Cancel();
        hidden?.Dispose();
        hidden = null;
        connected = false;
        var old = controller;
        controller = null;
        if (old == null) return;
        try { old.CoreWebView2.WebMessageReceived -= OnMessage; }
        catch (Exception e) when (e is COMException or InvalidOperationException) { }
        old.Close();
    }
}
