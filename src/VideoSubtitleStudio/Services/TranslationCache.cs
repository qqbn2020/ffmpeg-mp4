using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

/// <summary>
/// SQLite 翻译缓存：按 (provider, model, prompt 指纹, 原文) 缓存译文。
/// 已翻译条目的结果逐条落库，进程异常退出后重跑同一视频即可自动断点续翻，不重复计费。
/// </summary>
public sealed class TranslationCache : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _sync = new();

    public static string DatabasePath => Path.Combine(AppSettings.SettingsDirectory, "cache", "translations.sqlite");

    public TranslationCache()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connection = new SqliteConnection($"Data Source={DatabasePath}");
        _connection.Open();
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS translations (
                    cache_key TEXT PRIMARY KEY,
                    provider TEXT NOT NULL,
                    model TEXT NOT NULL,
                    source_text TEXT NOT NULL,
                    translated_text TEXT NOT NULL,
                    created_at TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public string? Get(string key)
    {
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT translated_text FROM translations WHERE cache_key = $key";
            cmd.Parameters.AddWithValue("$key", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void Set(string key, string provider, string model, string sourceText, string translatedText)
    {
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO translations (cache_key, provider, model, source_text, translated_text, created_at)
                VALUES ($key, $provider, $model, $source, $translated, $now)
                ON CONFLICT(cache_key) DO UPDATE SET translated_text = excluded.translated_text, created_at = excluded.created_at
                """;
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$provider", provider);
            cmd.Parameters.AddWithValue("$model", model);
            cmd.Parameters.AddWithValue("$source", sourceText);
            cmd.Parameters.AddWithValue("$translated", translatedText);
            cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void SetMany(IEnumerable<(string Key, string Provider, string Model, string Source, string Translated)> items)
    {
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction();
            foreach (var item in items)
            {
                using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO translations (cache_key, provider, model, source_text, translated_text, created_at)
                    VALUES ($key, $provider, $model, $source, $translated, $now)
                    ON CONFLICT(cache_key) DO UPDATE SET translated_text = excluded.translated_text, created_at = excluded.created_at
                    """;
                cmd.Parameters.AddWithValue("$key", item.Key);
                cmd.Parameters.AddWithValue("$provider", item.Provider);
                cmd.Parameters.AddWithValue("$model", item.Model);
                cmd.Parameters.AddWithValue("$source", item.Source);
                cmd.Parameters.AddWithValue("$translated", item.Translated);
                cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public int Count()
    {
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM translations";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM translations";
            cmd.ExecuteNonQuery();
        }
    }

    public static string MakeKey(TranslationProviderConfig provider, TranslationOptions options, string sourceText)
    {
        var promptFingerprint = string.Join("|",
            options.SourceLanguage, options.TargetLanguage, options.Glossary.Trim(), options.StylePrompt.Trim());
        var raw = $"{provider.Type}|{provider.BaseUrl.TrimEnd('/')}|{provider.Model}|{promptFingerprint}|{sourceText}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash);
    }

    public void Dispose()
    {
        lock (_sync) _connection.Dispose();
    }
}
