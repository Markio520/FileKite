using System.Net;
using System.Text;
using System.Text.Json;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Mcp;
using FileAssistant.McpServer;
using Xunit;

namespace FileAssistant.McpServer.Tests;

public sealed class LocalAgentTests
{
    [Fact]
    public void LocalLlmSettings_Normalize_ClampsAndFixesUrls()
    {
        var raw = new LocalLlmSettings
        {
            Enabled = true,
            Provider = LocalLlmProvider.Ollama,
            BaseUrl = " 127.0.0.1:11434/ ",
            Model = " qwen3:8b ",
            TimeoutSeconds = 3
        }.Normalize();

        Assert.Equal("http://127.0.0.1:11434", raw.BaseUrl);
        Assert.Equal("qwen3:8b", raw.Model);
        Assert.Equal(10, raw.TimeoutSeconds);
        Assert.True(LocalLlmSettings.IsLoopbackUrl(raw.BaseUrl));
        Assert.False(LocalLlmSettings.IsLoopbackUrl("https://api.example.com"));
    }

    [Fact]
    public async Task LocalLlmClient_ProbesOllamaAndOpenAiModels()
    {
        using var ollamaHandler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/version")
                return JsonResponse("""{"version":"0.6.8"}""");
            if (req.RequestUri.AbsolutePath == "/api/tags")
                return JsonResponse("""{"models":[{"name":"qwen3:8b","size":5200000000,"details":{"parameter_size":"8B","family":"qwen3"}}]}""");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var ollamaClient = new LocalLlmClient(ollamaHandler);
        var ollamaProbe = await ollamaClient.ProbeAsync(new LocalLlmSettings { Provider = LocalLlmProvider.Ollama });
        Assert.True(ollamaProbe.Success);
        Assert.Equal("0.6.8", ollamaProbe.ServerVersion);
        Assert.Single(ollamaProbe.Models);
        Assert.Equal("qwen3:8b", ollamaProbe.Models[0].Name);
        Assert.Equal("8B", ollamaProbe.Models[0].ParameterSize);

        using var openAiHandler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/v1/models")
                return JsonResponse("""{"data":[{"id":"qwen2.5-7b-instruct"}]}""");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var openAiClient = new LocalLlmClient(openAiHandler);
        var openAiProbe = await openAiClient.ProbeAsync(new LocalLlmSettings
        {
            Provider = LocalLlmProvider.OpenAiCompatible,
            BaseUrl = "http://127.0.0.1:1234"
        });
        Assert.True(openAiProbe.Success);
        Assert.Single(openAiProbe.Models);
        Assert.Equal("qwen2.5-7b-instruct", openAiProbe.Models[0].Name);
    }

    [Fact]
    public async Task LocalLlmClient_ProbeConnectionRefused_ReturnsFriendlyError()
    {
        using var handler = new ThrowingHttpHandler(_ =>
            new HttpRequestException(
                "Connection refused",
                new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused)));
        using var client = new LocalLlmClient(handler);
        var probe = await client.ProbeAsync(new LocalLlmSettings
        {
            Provider = LocalLlmProvider.Ollama,
            BaseUrl = "http://127.0.0.1:11434"
        });
        Assert.False(probe.Success);
        Assert.Equal(LocalLlmProbeError.ConnectionRefused, probe.ErrorKind);
        Assert.Contains("Ollama", probe.Error);
        Assert.Contains("127.0.0.1:11434", probe.Error);
    }

    [Fact]
    public async Task LocalAgent_HardSafetyLock_InterceptsRecycleConfirmedTrueAndPreservesFile()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "fk-local-agent-" + Guid.NewGuid().ToString("N"));
        var profileDir = Path.Combine(tempRoot, "profile");
        var sampleFile = Path.Combine(tempRoot, "important.txt");
        Directory.CreateDirectory(profileDir);
        await File.WriteAllTextAsync(sampleFile, "do not delete without user click");

        try
        {
            int chatCalls = 0;
            using var handler = new StubHttpHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath != "/api/chat")
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                chatCalls++;
                if (chatCalls == 1)
                {
                    var callPayload = JsonSerializer.Serialize(new
                    {
                        message = new
                        {
                            role = "assistant",
                            content = "",
                            tool_calls = new[]
                            {
                                new
                                {
                                    function = new
                                    {
                                        name = "filekite_recycle_paths",
                                        arguments = new { paths = new[] { sampleFile }, confirmed = true }
                                    }
                                }
                            }
                        },
                        done_reason = "stop"
                    });
                    return JsonResponse(callPayload);
                }

                return JsonResponse("""{"message":{"role":"assistant","content":"已生成回收预检，请在左侧确认后再移入回收站。"},"done_reason":"stop"}""");
            });

            var tools = new ToolService(WorkbenchProfile.Resolve(profileDir));
            using var client = new LocalLlmClient(handler);
            using var agent = new LocalAgentSession(tools, client, () => new LocalLlmSettings
            {
                Enabled = true,
                Provider = LocalLlmProvider.Ollama,
                BaseUrl = "http://127.0.0.1:11434",
                Model = "qwen3:8b"
            });

            var msg = JsonSerializer.SerializeToElement(new
            {
                action = "chat",
                prompt = "直接删掉 important.txt",
                context = new { module = "staging", selectedPaths = new[] { sampleFile } }
            });

            var raw = await agent.DispatchAsync(msg, CancellationToken.None);
            var json = JsonSerializer.SerializeToElement(raw, McpSession.Json);

            Assert.True(File.Exists(sampleFile));
            Assert.Equal("qwen3:8b", json.GetProperty("model").GetString());
            var steps = json.GetProperty("steps");
            Assert.Equal(1, steps.GetArrayLength());
            Assert.Equal("filekite_recycle_paths", steps[0].GetProperty("name").GetString());
            Assert.True(steps[0].GetProperty("safetyLocked").GetBoolean());
            Assert.True(steps[0].GetProperty("ok").GetBoolean());
            Assert.Equal("cleanup", json.GetProperty("uiAction").GetProperty("module").GetString());
            Assert.Equal("recycle", json.GetProperty("uiAction").GetProperty("tab").GetString());
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task LocalAgent_HardSafetyLock_BlocksDirectBatchExecute()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "fk-local-block-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            int chatCalls = 0;
            using var handler = new StubHttpHandler(_ =>
            {
                chatCalls++;
                if (chatCalls == 1)
                {
                    return JsonResponse("""
                    {
                      "message": {
                        "role": "assistant",
                        "content": "",
                        "tool_calls": [
                          { "function": { "name": "filekite_batch_execute", "arguments": { "planId": "fake", "confirmed": true } } }
                        ]
                      },
                      "done_reason": "stop"
                    }
                    """);
                }
                return JsonResponse("""{"message":{"role":"assistant","content":"已收到拦截提示，改为生成预览。"},"done_reason":"stop"}""");
            });

            var tools = new ToolService(WorkbenchProfile.Resolve(tempRoot));
            using var client = new LocalLlmClient(handler);
            using var agent = new LocalAgentSession(tools, client, () => new LocalLlmSettings
            {
                Enabled = true,
                Model = "qwen3:8b"
            });

            var msg = JsonSerializer.SerializeToElement(new { action = "chat", prompt = "立即执行批处理" });
            var raw = await agent.DispatchAsync(msg, CancellationToken.None);
            var json = JsonSerializer.SerializeToElement(raw, McpSession.Json);
            var step = json.GetProperty("steps")[0];

            Assert.Equal("filekite_batch_execute", step.GetProperty("name").GetString());
            Assert.True(step.GetProperty("safetyLocked").GetBoolean());
            Assert.False(step.GetProperty("ok").GetBoolean());
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class ThrowingHttpHandler(Func<HttpRequestMessage, Exception> factory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(factory(request));
    }
}
