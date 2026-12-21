using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Mcp;

namespace FileAssistant.McpServer;

internal sealed record LocalAgentStep(string Name, string Summary, bool Ok, bool SafetyLocked, string Detail);

internal sealed record LocalAgentUiAction(string Module, string? Tab, string? Path, string? Query, object? Review);

internal sealed class LocalAgentSession : IDisposable
{
    private const int MaxToolRounds = 6;
    private const int MaxToolResultChars = 18_000;
    private const int MaxHistoryMessages = 24;

    private static readonly HashSet<string> BlockedDirectTools = new(StringComparer.Ordinal)
    {
        "filekite_batch_execute",
        "filekite_batch_undo"
    };

    private static readonly HashSet<string> PreviewOnlyTools = new(StringComparer.Ordinal)
    {
        "filekite_recycle_paths",
        "filekite_shred_paths",
        "filekite_clean_residue",
        "filekite_folder_migrate",
        "filekite_unlock"
    };

    private static readonly Lazy<IReadOnlyList<LocalLlmToolDefinition>> LocalTools = new(BuildLocalTools);

    private readonly ToolService tools;
    private readonly LocalLlmClient llm;
    private readonly Func<LocalLlmSettings> readSettings;
    private readonly bool ownsClient;
    private readonly object historyGate = new();
    private readonly List<LocalLlmMessage> history = [];
    private CancellationTokenSource? activeTurn;

    public LocalAgentSession(ToolService tools, LocalLlmClient? client = null, Func<LocalLlmSettings>? settingsReader = null)
    {
        this.tools = tools;
        llm = client ?? new LocalLlmClient();
        ownsClient = client is null;
        readSettings = settingsReader ?? (() => tools.Profile.ReadLocalLlm());
    }

    internal static (bool Blocked, bool SafetyLocked, JsonElement SanitizedArgs, string? Reason) ApplySafetyLock(string toolName, JsonElement args)
    {
        if (BlockedDirectTools.Contains(toolName))
        {
            return (true, true, args,
                "Hard safety lock: local models cannot execute or undo disk mutations directly. Generate a preview with filekite_batch_preview and let the user click Confirm or Undo in the workbench UI.");
        }

        if (!PreviewOnlyTools.Contains(toolName))
            return (false, false, args, null);

        var obj = args.ValueKind == JsonValueKind.Object
            ? JsonNode.Parse(args.GetRawText()) as JsonObject ?? new JsonObject()
            : new JsonObject();

        bool locked = false;
        if (obj.TryGetPropertyValue("confirmed", out var conf) && conf is JsonValue v && v.TryGetValue<bool>(out var flag) && flag)
        {
            locked = true;
        }
        if (obj.Remove("previewId")) locked = true;
        obj["confirmed"] = false;

        using var doc = JsonDocument.Parse(obj.ToJsonString());
        return (false, locked, doc.RootElement.Clone(),
            locked ? "Hard safety lock: forced confirmed=false (preview only). Ask the user to confirm in the workbench UI." : null);
    }

    public async Task<object> DispatchAsync(JsonElement message, CancellationToken cancellationToken)
    {
        var action = McpSession.RequiredString(message, "action");
        return action switch
        {
            "status" => await StatusAsync(probe: false, cancellationToken).ConfigureAwait(false),
            "models" => await StatusAsync(probe: true, cancellationToken).ConfigureAwait(false),
            "reset" => Reset(),
            "cancel" => Cancel(),
            "chat" => await ChatAsync(message, cancellationToken).ConfigureAwait(false),
            _ => throw new ArgumentException($"Unknown local LLM action: {action}")
        };
    }

    private async Task<object> StatusAsync(bool probe, CancellationToken cancellationToken)
    {
        var settings = readSettings().Normalize();
        LocalLlmProbeResult? result = null;
        if (probe || settings.Enabled)
            result = await llm.ProbeAsync(settings, cancellationToken).ConfigureAwait(false);

        var models = result?.Models.Select(m => new
        {
            name = m.Name,
            sizeBytes = m.SizeBytes,
            parameterSize = m.ParameterSize,
            family = m.Family
        }).ToArray() ?? [];

        var activeModel = !string.IsNullOrWhiteSpace(settings.Model)
            ? settings.Model
            : (result?.Models.FirstOrDefault()?.Name ?? "");

        return new
        {
            enabled = settings.Enabled,
            provider = settings.Provider.ToString(),
            baseUrl = settings.BaseUrl,
            model = activeModel,
            online = result?.Success ?? false,
            serverVersion = result?.ServerVersion,
            elapsedMs = result?.ElapsedMs ?? 0,
            error = result?.Error,
            models
        };
    }

    private object Reset()
    {
        Cancel();
        lock (historyGate) history.Clear();
        return new { reset = true };
    }

    private object Cancel()
    {
        CancellationTokenSource? cts;
        lock (historyGate)
        {
            cts = activeTurn;
            activeTurn = null;
        }
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        return new { cancelled = true };
    }

    private async Task<object> ChatAsync(JsonElement message, CancellationToken outerToken)
    {
        var prompt = McpSession.RequiredString(message, "prompt").Trim();
        var requestedModel = message.TryGetProperty("model", out var mEl) && mEl.ValueKind == JsonValueKind.String
            ? mEl.GetString()?.Trim() : null;

        var settings = readSettings().Normalize();
        var model = !string.IsNullOrWhiteSpace(requestedModel) ? requestedModel! : settings.Model;
        if (string.IsNullOrWhiteSpace(model))
        {
            var probe = await llm.ProbeAsync(settings, outerToken).ConfigureAwait(false);
            if (!probe.Success)
                throw new InvalidOperationException(probe.Error ?? "无法连接本地模型服务，请先启动 Ollama 并在设置中检查地址。");
            model = probe.Models.FirstOrDefault()?.Name
                ?? throw new InvalidOperationException("本地模型服务已连接，但未检测到已下载模型。请先运行 ollama pull 下载模型。");
        }

        using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(outerToken);
        lock (historyGate)
        {
            try { activeTurn?.Cancel(); } catch (ObjectDisposedException) { }
            activeTurn = turnCts;
        }
        var token = turnCts.Token;

        var userContent = BuildUserMessageWithContext(prompt, message);
        var conversation = new List<LocalLlmMessage> { new("system", BuildSystemPrompt()) };
        lock (historyGate)
        {
            foreach (var item in history) conversation.Add(item);
        }
        var userMsg = new LocalLlmMessage("user", userContent);
        conversation.Add(userMsg);

        var steps = new List<LocalAgentStep>();
        LocalAgentUiAction? uiAction = null;
        string finalReply = "";

        try
        {
            for (int round = 0; round < MaxToolRounds; round++)
            {
                var response = await llm.ChatAsync(settings, model, conversation, LocalTools.Value, token).ConfigureAwait(false);
                if (response.ToolCalls.Count == 0)
                {
                    finalReply = response.Content.Trim();
                    conversation.Add(new LocalLlmMessage("assistant", finalReply));
                    break;
                }

                conversation.Add(new LocalLlmMessage("assistant", response.Content, response.ToolCalls));

                foreach (var call in response.ToolCalls)
                {
                    var (blocked, safetyLocked, sanitizedArgs, reason) = ApplySafetyLock(call.Name, call.Arguments);
                    string toolJson;
                    bool ok;
                    string summary;

                    if (blocked)
                    {
                        ok = false;
                        summary = "已拦截直接执行，请通过预检在界面确认";
                        toolJson = JsonSerializer.Serialize(new { isError = true, safetyLocked = true, error = reason }, McpSession.Json);
                    }
                    else
                    {
                        try
                        {
                            var rawResult = await tools.CallLocalAsync(call.Name, sanitizedArgs, token).ConfigureAwait(false);
                            var envelope = JsonSerializer.SerializeToElement(rawResult, McpSession.Json);
                            ok = !(envelope.TryGetProperty("isError", out var isErr) && isErr.ValueKind == JsonValueKind.True);
                            var structured = envelope.TryGetProperty("structuredContent", out var sc) ? sc : envelope;
                            toolJson = Truncate(structured.GetRawText(), MaxToolResultChars);
                            summary = SummarizeToolResult(call.Name, structured, ok, safetyLocked);

                            if (ok)
                            {
                                var nextAction = BuildUiAction(call.Name, sanitizedArgs, structured);
                                if (nextAction != null) uiAction = nextAction;
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            ok = false;
                            summary = ex.Message;
                            toolJson = JsonSerializer.Serialize(new { isError = true, error = ex.Message }, McpSession.Json);
                        }
                    }

                    var detail = sanitizedArgs.GetRawText();
                    if (detail.Length > 260) detail = detail[..260] + "…";
                    steps.Add(new LocalAgentStep(call.Name, summary, ok, safetyLocked, detail));

                    var toolContent = safetyLocked && !blocked
                        ? $"{toolJson}\n[SAFETY_LOCK]: {reason}"
                        : toolJson;
                    conversation.Add(new LocalLlmMessage("tool", toolContent, ToolCallId: call.Id, ToolName: call.Name));
                }
            }

            if (string.IsNullOrWhiteSpace(finalReply))
                finalReply = steps.Count > 0 ? "已完成工具调用，请在左侧工作台核对结果。" : "模型未返回内容，请重试。";

            lock (historyGate)
            {
                history.Add(userMsg);
                history.Add(new LocalLlmMessage("assistant", finalReply));
                if (history.Count > MaxHistoryMessages)
                    history.RemoveRange(0, history.Count - MaxHistoryMessages);
            }

            return new
            {
                reply = finalReply,
                model,
                steps = steps.Select(s => new
                {
                    name = s.Name,
                    summary = s.Summary,
                    ok = s.Ok,
                    safetyLocked = s.SafetyLocked,
                    detail = s.Detail
                }).ToArray(),
                uiAction
            };
        }
        finally
        {
            lock (historyGate)
            {
                if (ReferenceEquals(activeTurn, turnCts)) activeTurn = null;
            }
        }
    }

    private static string BuildSystemPrompt() =>
        """
        你是「纸鸢 · FileKite」内置的本地离线文件操作助手。
        规则：
        1. 只围绕本地文件查找、空间分析、暂存、批量改名/创建/转换/整理、查重与安全清理回答，简洁明确，默认使用用户提问的语言。
        2. 严禁编造文件路径或磁盘结果；需要查文件或目录时优先调用工具。
        3. 写操作与删除操作（批量改名/创建/转换/整理、回收站、粉碎、搬家、清理残留、解锁）一律只能生成预检方案（confirmed=false），绝不尝试跳过人工确认；生成预检后引导用户在左侧工作台核对并点击「确认」。
        4. 搜索支持 ext:、size:、dm:、content: 语法；若用户给的是自然语言条件，请转换成精准 query 后调用 filekite_search。
        """;

    private static string BuildUserMessageWithContext(string prompt, JsonElement message)
    {
        if (!message.TryGetProperty("context", out var ctx) || ctx.ValueKind != JsonValueKind.Object)
            return prompt;

        var sb = new StringBuilder();
        sb.Append(prompt);
        var lines = new List<string>();
        if (ctx.TryGetProperty("module", out var mod) && mod.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(mod.GetString()))
            lines.Add($"当前模块: {mod.GetString()}");
        if (ctx.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(path.GetString()))
            lines.Add($"当前目录: {path.GetString()}");
        if (ctx.TryGetProperty("selectedPaths", out var sel) && sel.ValueKind == JsonValueKind.Array)
        {
            var paths = sel.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString()))
                .Select(e => e.GetString()!)
                .Take(20)
                .ToArray();
            if (paths.Length > 0)
            {
                lines.Add($"当前选中路径 ({paths.Length} 项):");
                foreach (var p in paths) lines.Add("  - " + p);
            }
        }
        if (lines.Count > 0)
        {
            sb.Append("\n\n[工作台上下文]\n");
            sb.Append(string.Join("\n", lines));
        }
        return sb.ToString();
    }

    private static LocalAgentUiAction? BuildUiAction(string name, JsonElement args, JsonElement structured) => name switch
    {
        "filekite_search" => new LocalAgentUiAction("search", "search",
            ToolService.OptionalString(args, "path"), ToolService.OptionalString(args, "query"), null),
        "filekite_space_browse" => new LocalAgentUiAction("space",
            ToolService.Flag(args, "large") ? "large" : "tree",
            ToolService.OptionalString(args, "path"), "", null),
        "filekite_batch_preview" => new LocalAgentUiAction("batch",
            ToolService.OptionalString(args, "kind") ?? "rename", null, "",
            new { kind = "batch", data = structured }),
        "filekite_cleanup_scan" => new LocalAgentUiAction("cleanup",
            ToolService.OptionalString(args, "kind") ?? "duplicates", null, "",
            new { kind = "cleanup", data = structured }),
        "filekite_recycle_paths" => new LocalAgentUiAction("cleanup", "recycle", null, "",
            new { kind = "recycle", data = structured }),
        "filekite_shred_paths" => new LocalAgentUiAction("cleanup", "shred", null, "",
            new { kind = "shred", data = structured }),
        _ => null
    };

    private static string SummarizeToolResult(string name, JsonElement data, bool ok, bool safetyLocked)
    {
        if (!ok) return "调用失败";
        if (safetyLocked) return "硬安全锁已拦截确认，仅生成预检";
        return name switch
        {
            "filekite_search" when data.TryGetProperty("total", out var total) && total.TryGetInt32(out var n) => $"命中 {n} 项",
            "filekite_batch_preview" when data.TryGetProperty("planId", out var pid) => $"已生成预检票据 {pid.GetString()}",
            "filekite_recycle_paths" when data.TryGetProperty("previewId", out var rid) => $"已生成回收预检 {rid.GetString()}",
            "filekite_shred_paths" when data.TryGetProperty("previewId", out var sid) => $"已生成粉碎预检 {sid.GetString()}",
            "filekite_list_volumes" => "已读取卷信息",
            "filekite_space_browse" => "已读取目录占用",
            "filekite_inspect_path" => "已核对路径证据",
            "filekite_staging" => "已更新暂存区",
            _ => "已完成"
        };
    }

    private static IReadOnlyList<LocalLlmToolDefinition> BuildLocalTools()
    {
        var list = new List<LocalLlmToolDefinition>();
        var serialized = JsonSerializer.SerializeToElement(ToolCatalog.All, McpSession.Json);
        foreach (var item in serialized.EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            if (name is "open_filekite_sidebar" or "filekite_get_pending_selection" or "filekite_batch_execute" or "filekite_batch_undo")
                continue;
            var description = item.GetProperty("description").GetString() ?? "";
            var schema = item.GetProperty("inputSchema").Clone();
            list.Add(new LocalLlmToolDefinition(name, description, schema));
        }
        return list;
    }

    private static string Truncate(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..maxChars] + "\n...[truncated]";

    public void Dispose()
    {
        Cancel();
        if (ownsClient) llm.Dispose();
    }
}
