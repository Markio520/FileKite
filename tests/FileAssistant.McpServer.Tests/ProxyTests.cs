using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FileAssistant.McpServer;

namespace FileAssistant.McpServer.Tests;

public sealed class ProxyTests
{
    private sealed class NativeProxyFactAttribute : FactAttribute
    {
        public NativeProxyFactAttribute()
        {
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "FileKite.McpHost.exe")))
                Skip = "Build with FileKiteZig to test the native proxy.";
        }
    }

    [NativeProxyFact]
    public async Task NativeClientsShareAHostButDisconnectSeparately()
    {
        var folder = AppContext.BaseDirectory;
        var profile = Path.Combine(Path.GetTempPath(), "纸鸢 proxy " + Guid.NewGuid().ToString("N"));
        var host = ProfileTransport.RunAsync(profile);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        Process Connect(string path) => Process.Start(new ProcessStartInfo(Path.Combine(folder, "FileKite.McpServer.exe"))
        {
            ArgumentList = { "--profile", path },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        async Task<JsonElement> Request(Process process, string id, string method, object parameters)
        {
            var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
            await process.StandardInput.WriteLineAsync(line.AsMemory(), token);
            var response = await process.StandardOutput.ReadLineAsync(token);
            Assert.NotNull(response);
            using var doc = JsonDocument.Parse(response);
            Assert.Equal(id, doc.RootElement.GetProperty("id").GetString());
            return doc.RootElement.GetProperty("result").Clone();
        }

        using var first = Connect(profile);
        using var second = Connect(profile + Path.DirectorySeparatorChar);
        try
        {
            foreach (var p in new[] { first, second })
            {
                var init = await Request(p, "同一编号", "initialize", new { protocolVersion = "2025-11-25" });
                Assert.Equal(profile, init.GetProperty("_meta").GetProperty("filekiteProfile").GetProperty("profileDirectory").GetString());
                var page = await Request(p, p.Id.ToString(), "resources/read", new { uri = AppResource.Uri });
                Assert.Equal(AppResource.Html(), page.GetProperty("contents")[0].GetProperty("text").GetString());
            }
            first.StandardInput.Close();
            await first.WaitForExitAsync(token);
            Assert.Equal(0, first.ExitCode);
            Assert.False(host.IsCompleted);
            await Request(second, "alive", "ping", new { });
            second.StandardOutput.Close();
            await second.WaitForExitAsync(token);
            Assert.Equal(0, second.ExitCode);
            await host.WaitAsync(token);
        }
        finally
        {
            first.StandardInput.Dispose();
            second.StandardInput.Dispose();
        }
    }
}
