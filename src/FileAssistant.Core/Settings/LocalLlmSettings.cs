namespace FileAssistant.Core.Settings;

public enum LocalLlmProvider
{
    Ollama,
    OpenAiCompatible
}

public sealed record LocalLlmSettings
{
    public const string DefaultOllamaUrl = "http://127.0.0.1:11434";
    public const string DefaultOpenAiUrl = "http://127.0.0.1:1234";
    public const int DefaultTimeoutSeconds = 90;

    public bool Enabled { get; init; }
    public LocalLlmProvider Provider { get; init; } = LocalLlmProvider.Ollama;
    public string BaseUrl { get; init; } = DefaultOllamaUrl;
    public string Model { get; init; } = "";
    public string ApiKey { get; init; } = "";
    public int TimeoutSeconds { get; init; } = DefaultTimeoutSeconds;

    public LocalLlmSettings Normalize()
    {
        var provider = Enum.IsDefined(Provider) ? Provider : LocalLlmProvider.Ollama;
        var defaultUrl = provider == LocalLlmProvider.Ollama ? DefaultOllamaUrl : DefaultOpenAiUrl;
        var url = NormalizeBaseUrl(BaseUrl, defaultUrl);
        var model = (Model ?? "").Trim();
        var apiKey = (ApiKey ?? "").Trim();
        var timeout = Math.Clamp(TimeoutSeconds <= 0 ? DefaultTimeoutSeconds : TimeoutSeconds, 10, 600);
        return this with
        {
            Provider = provider,
            BaseUrl = url,
            Model = model,
            ApiKey = apiKey,
            TimeoutSeconds = timeout
        };
    }

    public static string NormalizeBaseUrl(string? raw, string fallback = DefaultOllamaUrl)
    {
        var trimmed = (raw ?? "").Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(trimmed)) return fallback;
        if (!trimmed.Contains("://", StringComparison.Ordinal))
            trimmed = "http://" + trimmed;
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
               uri.Scheme is "http" or "https" &&
               !string.IsNullOrWhiteSpace(uri.Host)
            ? uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath.TrimEnd('/')
            : fallback;
    }

    public static bool IsLoopbackUrl(string? raw)
    {
        var normalized = NormalizeBaseUrl(raw, "");
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri) && uri.IsLoopback;
    }
}
