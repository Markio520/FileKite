using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileAssistant.Core.Settings;

namespace FileAssistant.Infrastructure.Mcp;

public sealed record LocalLlmModelInfo(string Name, long? SizeBytes = null, string? ParameterSize = null, string? Family = null);

public enum LocalLlmProbeError
{
    None,
    ConnectionRefused,
    Timeout,
    HostNotFound,
    Other
}

public sealed record LocalLlmProbeResult(
    bool Success,
    string? ServerVersion,
    IReadOnlyList<LocalLlmModelInfo> Models,
    long ElapsedMs,
    string? Error = null,
    LocalLlmProbeError ErrorKind = LocalLlmProbeError.None);

public sealed record LocalLlmToolDefinition(string Name, string Description, JsonElement Parameters);

public sealed record LocalLlmToolCall(string Id, string Name, JsonElement Arguments);

public sealed record LocalLlmMessage(
    string Role,
    string? Content = null,
    IReadOnlyList<LocalLlmToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    string? ToolName = null);

public sealed record LocalLlmChatResponse(
    string Content,
    IReadOnlyList<LocalLlmToolCall> ToolCalls,
    string? FinishReason = null);

public sealed class LocalLlmClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly HttpClient loopbackHttp;
    private readonly HttpClient remoteHttp;
    private readonly bool ownsClients;

    public LocalLlmClient(HttpMessageHandler? handler = null)
    {
        if (handler != null)
        {
            loopbackHttp = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            remoteHttp = loopbackHttp;
            ownsClients = false;
        }
        else
        {
            // Bypass Windows system proxy for 127.0.0.1 / localhost so local Ollama is never hijacked by VPN/proxy rules.
            loopbackHttp = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
            remoteHttp = new HttpClient(new SocketsHttpHandler { UseProxy = true, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
            ownsClients = true;
        }
    }

    public async Task<LocalLlmProbeResult> ProbeAsync(LocalLlmSettings rawSettings, CancellationToken cancellationToken = default)
    {
        var settings = (rawSettings ?? new()).Normalize();
        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Min(settings.TimeoutSeconds, 15)));
        try
        {
            string? version = null;
            if (settings.Provider == LocalLlmProvider.Ollama)
                version = await TryReadOllamaVersionAsync(settings, cts.Token).ConfigureAwait(false);
            var models = await ListModelsAsync(settings, cts.Token).ConfigureAwait(false);
            return new LocalLlmProbeResult(true, version, models, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new LocalLlmProbeResult(false, null, [], sw.ElapsedMilliseconds, "连接超时，请确认本地模型服务已启动。", LocalLlmProbeError.Timeout);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException)
        {
            var (kind, message) = ClassifyProbeError(settings, ex);
            return new LocalLlmProbeResult(false, null, [], sw.ElapsedMilliseconds, message, kind);
        }
    }

    internal static (LocalLlmProbeError Kind, string Message) ClassifyProbeError(LocalLlmSettings settings, Exception ex)
    {
        var authority = Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var uri) ? uri.Authority : settings.BaseUrl;
        if (ex is HttpRequestException hre)
        {
            var socketError = (hre.InnerException as System.Net.Sockets.SocketException)?.SocketErrorCode;
            if (socketError == System.Net.Sockets.SocketError.ConnectionRefused ||
                hre.HttpRequestError == HttpRequestError.ConnectionError && socketError is null &&
                hre.StatusCode is null && hre.InnerException is null)
            {
                var msg = settings.Provider == LocalLlmProvider.Ollama
                    ? $"未检测到本机 Ollama 服务（{authority}）。请先安装并启动 Ollama 后再试。"
                    : $"无法连接到本地模型服务（{authority}）。请确认 LM Studio / llama.cpp 等服务已启动且地址正确。";
                return (LocalLlmProbeError.ConnectionRefused, msg);
            }
            if (socketError == System.Net.Sockets.SocketError.HostNotFound ||
                hre.HttpRequestError == HttpRequestError.NameResolutionError)
            {
                return (LocalLlmProbeError.HostNotFound, $"无法解析服务地址（{authority}），请检查 URL 拼写。");
            }
        }
        return (LocalLlmProbeError.Other, ex.Message);
    }

    public async Task<IReadOnlyList<LocalLlmModelInfo>> ListModelsAsync(LocalLlmSettings rawSettings, CancellationToken cancellationToken = default)
    {
        var settings = (rawSettings ?? new()).Normalize();
        var endpoint = settings.Provider == LocalLlmProvider.Ollama
            ? $"{settings.BaseUrl}/api/tags"
            : $"{TrimV1(settings.BaseUrl)}/v1/models";

        using var request = CreateRequest(HttpMethod.Get, endpoint, settings);
        using var response = await GetClient(settings).SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}: {ExtractError(body, response.ReasonPhrase)}");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var list = new List<LocalLlmModelInfo>();

        if (settings.Provider == LocalLlmProvider.Ollama &&
            root.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in models.EnumerateArray())
            {
                var name = ReadString(item, "name") ?? ReadString(item, "model");
                if (string.IsNullOrWhiteSpace(name)) continue;
                long? size = item.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : null;
                string? paramSize = null;
                string? family = null;
                if (item.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object)
                {
                    paramSize = ReadString(details, "parameter_size");
                    family = ReadString(details, "family");
                }
                list.Add(new LocalLlmModelInfo(name, size, paramSize, family));
            }
        }
        else if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                var id = ReadString(item, "id");
                if (!string.IsNullOrWhiteSpace(id)) list.Add(new LocalLlmModelInfo(id));
            }
        }

        return list;
    }

    public async Task<LocalLlmChatResponse> ChatAsync(
        LocalLlmSettings rawSettings,
        string model,
        IReadOnlyList<LocalLlmMessage> messages,
        IReadOnlyList<LocalLlmToolDefinition> tools,
        CancellationToken cancellationToken = default)
    {
        var settings = (rawSettings ?? new()).Normalize();
        var effectiveModel = string.IsNullOrWhiteSpace(model) ? settings.Model : model.Trim();
        if (string.IsNullOrWhiteSpace(effectiveModel))
            throw new InvalidOperationException("请先在设置或工作台顶部选择一个本地模型。");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));

        return settings.Provider == LocalLlmProvider.Ollama
            ? await ChatOllamaAsync(settings, effectiveModel, messages, tools, cts.Token).ConfigureAwait(false)
            : await ChatOpenAiAsync(settings, effectiveModel, messages, tools, cts.Token).ConfigureAwait(false);
    }

    private async Task<LocalLlmChatResponse> ChatOllamaAsync(
        LocalLlmSettings settings,
        string model,
        IReadOnlyList<LocalLlmMessage> messages,
        IReadOnlyList<LocalLlmToolDefinition> tools,
        CancellationToken cancellationToken)
    {
        var payload = new JsonObject
        {
            ["model"] = model,
            ["stream"] = false,
            ["messages"] = BuildOllamaMessages(messages),
            ["options"] = new JsonObject { ["temperature"] = 0.2 }
        };
        if (tools.Count > 0) payload["tools"] = BuildToolSchemaArray(tools);

        using var request = CreateRequest(HttpMethod.Post, $"{settings.BaseUrl}/api/chat", settings);
        request.Content = new StringContent(payload.ToJsonString(Json), Encoding.UTF8, "application/json");
        using var response = await GetClient(settings).SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Ollama HTTP {(int)response.StatusCode}: {ExtractError(body, response.ReasonPhrase)}");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
            return new LocalLlmChatResponse("", [], ReadString(root, "done_reason"));

        var content = ReadString(msg, "content") ?? "";
        var calls = ParseToolCalls(msg);
        return new LocalLlmChatResponse(content, calls, ReadString(root, "done_reason"));
    }

    private async Task<LocalLlmChatResponse> ChatOpenAiAsync(
        LocalLlmSettings settings,
        string model,
        IReadOnlyList<LocalLlmMessage> messages,
        IReadOnlyList<LocalLlmToolDefinition> tools,
        CancellationToken cancellationToken)
    {
        var payload = new JsonObject
        {
            ["model"] = model,
            ["stream"] = false,
            ["temperature"] = 0.2,
            ["messages"] = BuildOpenAiMessages(messages)
        };
        if (tools.Count > 0)
        {
            payload["tools"] = BuildToolSchemaArray(tools);
            payload["tool_choice"] = "auto";
        }

        using var request = CreateRequest(HttpMethod.Post, $"{TrimV1(settings.BaseUrl)}/v1/chat/completions", settings);
        request.Content = new StringContent(payload.ToJsonString(Json), Encoding.UTF8, "application/json");
        using var response = await GetClient(settings).SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}: {ExtractError(body, response.ReasonPhrase)}");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            return new LocalLlmChatResponse("", []);

        var first = choices[0];
        var finish = ReadString(first, "finish_reason");
        if (!first.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
            return new LocalLlmChatResponse("", [], finish);

        var content = ReadString(msg, "content") ?? "";
        var calls = ParseToolCalls(msg);
        return new LocalLlmChatResponse(content, calls, finish);
    }

    private async Task<string?> TryReadOllamaVersionAsync(LocalLlmSettings settings, CancellationToken cancellationToken)
    {
        try
        {
            using var request = CreateRequest(HttpMethod.Get, $"{settings.BaseUrl}/api/version", settings);
            using var response = await GetClient(settings).SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return ReadString(doc.RootElement, "version");
        }
        catch { return null; }
    }

    private static JsonArray BuildToolSchemaArray(IReadOnlyList<LocalLlmToolDefinition> tools)
    {
        var array = new JsonArray();
        foreach (var tool in tools)
        {
            array.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = JsonNode.Parse(tool.Parameters.GetRawText())
                }
            });
        }
        return array;
    }

    private static JsonArray BuildOllamaMessages(IReadOnlyList<LocalLlmMessage> messages)
    {
        var array = new JsonArray();
        foreach (var m in messages)
        {
            var obj = new JsonObject
            {
                ["role"] = m.Role,
                ["content"] = m.Content ?? ""
            };
            if (!string.IsNullOrWhiteSpace(m.ToolName) && m.Role == "tool")
                obj["tool_name"] = m.ToolName;
            if (m.ToolCalls is { Count: > 0 })
            {
                var calls = new JsonArray();
                foreach (var c in m.ToolCalls)
                {
                    calls.Add(new JsonObject
                    {
                        ["function"] = new JsonObject
                        {
                            ["name"] = c.Name,
                            ["arguments"] = ParseArgumentsNode(c.Arguments)
                        }
                    });
                }
                obj["tool_calls"] = calls;
            }
            array.Add(obj);
        }
        return array;
    }

    private static JsonArray BuildOpenAiMessages(IReadOnlyList<LocalLlmMessage> messages)
    {
        var array = new JsonArray();
        foreach (var m in messages)
        {
            var obj = new JsonObject
            {
                ["role"] = m.Role,
                ["content"] = m.Content ?? ""
            };
            if (!string.IsNullOrWhiteSpace(m.ToolCallId) && m.Role == "tool")
                obj["tool_call_id"] = m.ToolCallId;
            if (!string.IsNullOrWhiteSpace(m.ToolName) && m.Role == "tool")
                obj["name"] = m.ToolName;
            if (m.ToolCalls is { Count: > 0 })
            {
                var calls = new JsonArray();
                foreach (var c in m.ToolCalls)
                {
                    calls.Add(new JsonObject
                    {
                        ["id"] = c.Id,
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = c.Name,
                            ["arguments"] = c.Arguments.ValueKind == JsonValueKind.String
                                ? c.Arguments.GetString()
                                : c.Arguments.GetRawText()
                        }
                    });
                }
                obj["tool_calls"] = calls;
            }
            array.Add(obj);
        }
        return array;
    }

    private static List<LocalLlmToolCall> ParseToolCalls(JsonElement message)
    {
        var result = new List<LocalLlmToolCall>();
        if (!message.TryGetProperty("tool_calls", out var calls) || calls.ValueKind != JsonValueKind.Array)
            return result;
        int index = 0;
        foreach (var call in calls.EnumerateArray())
        {
            index++;
            if (!call.TryGetProperty("function", out var fn) || fn.ValueKind != JsonValueKind.Object) continue;
            var name = ReadString(fn, "name");
            if (string.IsNullOrWhiteSpace(name)) continue;
            var id = ReadString(call, "id") ?? $"call_{index}";
            JsonElement args = ParseArgumentsElement(fn);
            result.Add(new LocalLlmToolCall(id, name, args));
        }
        return result;
    }

    private static JsonElement ParseArgumentsElement(JsonElement fn)
    {
        if (!fn.TryGetProperty("arguments", out var raw))
            return JsonSerializer.SerializeToElement(new { });
        if (raw.ValueKind == JsonValueKind.Object)
            return raw.Clone();
        if (raw.ValueKind == JsonValueKind.String)
        {
            var text = raw.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object) return doc.RootElement.Clone();
                }
                catch (JsonException) { }
            }
        }
        return JsonSerializer.SerializeToElement(new { });
    }

    private static JsonNode ParseArgumentsNode(JsonElement args)
    {
        if (args.ValueKind == JsonValueKind.Object)
            return JsonNode.Parse(args.GetRawText()) ?? new JsonObject();
        return new JsonObject();
    }

    private HttpClient GetClient(LocalLlmSettings settings) =>
        LocalLlmSettings.IsLoopbackUrl(settings.BaseUrl) ? loopbackHttp : remoteHttp;

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, LocalLlmSettings settings)
    {
        var req = new HttpRequestMessage(method, url);
        if (!string.IsNullOrWhiteSpace(settings.ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        return req;
    }

    private static string TrimV1(string baseUrl) =>
        baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? baseUrl[..^3] : baseUrl;

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static string ExtractError(string body, string? fallback)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(err.GetString()))
                    return err.GetString()!;
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                    return msg.GetString()!;
            }
        }
        catch { }
        return string.IsNullOrWhiteSpace(body) ? (fallback ?? "Request failed") : body.Trim()[..Math.Min(body.Trim().Length, 240)];
    }

    public void Dispose()
    {
        if (!ownsClients) return;
        loopbackHttp.Dispose();
        remoteHttp.Dispose();
    }
}
