using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace VideoSubtitleStudio.Models;

public enum TranslationProviderType
{
    Ollama,
    OpenAICompatible
}

public sealed class TranslationProviderConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Ollama 本地";
    public TranslationProviderType Type { get; set; } = TranslationProviderType.Ollama;
    public string BaseUrl { get; set; } = "http://localhost:11434";
    public string Model { get; set; } = "qwen2.5:7b";

    [JsonIgnore]
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>DPAPI 加密后的 API Key，仅落盘使用，不直接出现在明文配置中</summary>
    public string ApiKeyProtected { get; set; } = string.Empty;

    public int Concurrency { get; set; } = 1;
    public int TimeoutSeconds { get; set; } = 120;
    public bool Enabled { get; set; } = true;

    public TranslationProviderConfig Clone() => (TranslationProviderConfig)MemberwiseClone();
}

public sealed class TranslationOptions
{
    public bool Enabled { get; set; }
    public string ProviderId { get; set; } = string.Empty;
    public string SourceLanguage { get; set; } = "auto";
    public string TargetLanguage { get; set; } = "zh-Hans";
    public bool Bilingual { get; set; }
    public bool TranslationFirst { get; set; }
    public string Glossary { get; set; } = string.Empty;
    public string StylePrompt { get; set; } = "自然流畅、简洁口语化，保留专有名词与数字";
    public int BatchSize { get; set; } = 25;
    public int ContextCues { get; set; } = 2;
    public int RetryCount { get; set; } = 2;
    public bool CacheEnabled { get; set; } = true;

    /// <summary>译文每行最大字数（视觉宽度，0 表示不断行）</summary>
    public int MaxCharsPerLine { get; set; } = 18;

    /// <summary>单条字幕最多显示行数</summary>
    public int MaxLinesPerCue { get; set; } = 2;

    /// <summary>语速上限（字/秒），超出只做告警不影响压制</summary>
    public double MaxCps { get; set; } = 15;

    /// <summary>主引擎失败时自动按顺序回退到其它已启用引擎</summary>
    public bool AutoFallback { get; set; } = true;

    public TranslationOptions Clone() => (TranslationOptions)MemberwiseClone();
}

public sealed class TranslationSettings
{
    public TranslationOptions Default { get; set; } = new();
    public List<TranslationProviderConfig> Providers { get; set; } = new()
    {
        new()
        {
            Name = "Ollama 本地",
            Type = TranslationProviderType.Ollama,
            BaseUrl = "http://localhost:11434",
            Model = "qwen2.5:7b",
            Concurrency = 1
        },
        new()
        {
            Name = "OpenAI 兼容云端",
            Type = TranslationProviderType.OpenAICompatible,
            BaseUrl = "https://api.deepseek.com/v1",
            Model = "deepseek-chat",
            Concurrency = 3,
            Enabled = false
        }
    };

    public void ProtectKeys()
    {
        foreach (var p in Providers)
            p.ApiKeyProtected = SecretStore.Encrypt(p.ApiKey);
    }

    public void UnprotectKeys()
    {
        foreach (var p in Providers)
            p.ApiKey = SecretStore.Decrypt(p.ApiKeyProtected);
    }

    public TranslationProviderConfig? FindProvider(string id) =>
        Providers.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public TranslationSettings Clone() => new()
    {
        Default = Default.Clone(),
        Providers = Providers.Select(p => p.Clone()).ToList()
    };
}

public sealed class TranslationResult
{
    public List<SubtitleCue> Original { get; set; } = new();
    public List<SubtitleCue> Translated { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public int CacheHits { get; set; }
    public int ApiCalls { get; set; }
    public string ProviderName { get; set; } = string.Empty;
}

public static class SecretStore
{
    public static string Encrypt(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return string.Empty;
        try
        {
            return Convert.ToBase64String(
                ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));
        }
        catch { return string.Empty; }
    }

    public static string Decrypt(string cipher)
    {
        if (string.IsNullOrEmpty(cipher)) return string.Empty;
        try
        {
            return Encoding.UTF8.GetString(
                ProtectedData.Unprotect(Convert.FromBase64String(cipher), null, DataProtectionScope.CurrentUser));
        }
        catch { return string.Empty; }
    }
}
