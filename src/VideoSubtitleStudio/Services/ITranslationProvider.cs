using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

public interface ITranslationProvider : IDisposable
{
    Task<string> TranslateBatchAsync(string systemPrompt, string userPrompt, CancellationToken ct);
    Task<List<string>> ListModelsAsync(CancellationToken ct);
    Task<string> TestConnectionAsync(CancellationToken ct);
}

public sealed class TranslationHttpException : Exception
{
    public int StatusCode { get; }
    public TranslationHttpException(int statusCode, string body)
        : base($"HTTP {statusCode}：{body}") => StatusCode = statusCode;
}

public static class TranslationProviderFactory
{
    public static ITranslationProvider Create(TranslationProviderConfig config) => config.Type switch
    {
        TranslationProviderType.Ollama => new OllamaTranslationProvider(config),
        _ => new OpenAICompatibleTranslationProvider(config)
    };
}

public abstract class HttpTranslationProvider : ITranslationProvider, IDisposable
{
    protected readonly TranslationProviderConfig Config;
    protected readonly HttpClient Client;

    protected HttpTranslationProvider(TranslationProviderConfig config)
    {
        Config = config;
        Client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(config.TimeoutSeconds, 15, 600))
        };
        var baseUrl = config.BaseUrl.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(baseUrl) && Uri.TryCreate(baseUrl + "/", UriKind.Absolute, out var uri))
            Client.BaseAddress = uri;
        if (!string.IsNullOrWhiteSpace(config.ApiKey))
            Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
    }

    public abstract Task<string> TranslateBatchAsync(string systemPrompt, string userPrompt, CancellationToken ct);
    public abstract Task<List<string>> ListModelsAsync(CancellationToken ct);

    public virtual async Task<string> TestConnectionAsync(CancellationToken ct)
    {
        var models = await ListModelsAsync(ct);
        return models.Count > 0
            ? $"连接成功，可用模型：{string.Join("、", models.Take(8))}{(models.Count > 8 ? $" 等 {models.Count} 个" : "")}"
            : "服务已连通，但未检测到模型列表，请确认已下载模型";
    }

    protected async Task<string> PostJsonAsync(string relativeUrl, object payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await Client.PostAsync(relativeUrl, content, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new TranslationHttpException((int)response.StatusCode, TrimError(body));
        return body;
    }

    protected async Task<string> GetStringAsync(string relativeUrl, CancellationToken ct)
    {
        using var response = await Client.GetAsync(relativeUrl, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new TranslationHttpException((int)response.StatusCode, TrimError(body));
        return body;
    }

    private static string TrimError(string body)
    {
        var text = body.Trim();
        if (text.Length > 300) text = text[..300] + "...";
        return text;
    }

    public void Dispose() => Client.Dispose();
}

public sealed class OllamaTranslationProvider : HttpTranslationProvider
{
    public OllamaTranslationProvider(TranslationProviderConfig config) : base(config) { }

    public override async Task<List<string>> ListModelsAsync(CancellationToken ct)
    {
        var body = await GetStringAsync("api/tags", ct);
        using var doc = JsonDocument.Parse(body);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("models", out var models))
            foreach (var m in models.EnumerateArray())
                if (m.TryGetProperty("name", out var name) && !string.IsNullOrWhiteSpace(name.GetString()))
                    list.Add(name.GetString()!);
        return list;
    }

    public override async Task<string> TranslateBatchAsync(string systemPrompt, string userPrompt, CancellationToken ct)
    {
        var body = await PostJsonAsync("api/chat", new
        {
            model = Config.Model,
            stream = false,
            format = "json",
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt }
            },
            options = new { temperature = 0.2 }
        }, ct);

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("message", out var msg) &&
            msg.TryGetProperty("content", out var content))
            return content.GetString() ?? string.Empty;
        throw new InvalidOperationException("Ollama 响应中未找到 message.content");
    }
}

public sealed class OpenAICompatibleTranslationProvider : HttpTranslationProvider
{
    public OpenAICompatibleTranslationProvider(TranslationProviderConfig config) : base(config) { }

    public override async Task<List<string>> ListModelsAsync(CancellationToken ct)
    {
        var body = await GetStringAsync("models", ct);
        using var doc = JsonDocument.Parse(body);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("data", out var data))
            foreach (var m in data.EnumerateArray())
                if (m.TryGetProperty("id", out var id) && !string.IsNullOrWhiteSpace(id.GetString()))
                    list.Add(id.GetString()!);
        return list;
    }

    public override async Task<string> TranslateBatchAsync(string systemPrompt, string userPrompt, CancellationToken ct)
    {
        object Payload(bool withJsonFormat) => new
        {
            model = Config.Model,
            temperature = 0.2,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt }
            },
            response_format = withJsonFormat ? new { type = "json_object" } : null
        };

        // 部分中转/自部署端点不支持 response_format，收到 400 时自动去掉重试
        string body;
        try
        {
            body = await PostJsonAsync("chat/completions", Payload(true), ct);
        }
        catch (TranslationHttpException ex) when (ex.StatusCode is 400 or 404 or 422)
        {
            body = await PostJsonAsync("chat/completions", Payload(false), ct);
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("choices", out var choices) &&
            choices.GetArrayLength() > 0 &&
            choices[0].TryGetProperty("message", out var msg) &&
            msg.TryGetProperty("content", out var content))
            return content.GetString() ?? string.Empty;
        throw new InvalidOperationException("接口响应中未找到 choices[0].message.content");
    }
}
