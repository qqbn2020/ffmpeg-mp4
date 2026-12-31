using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SubtitleStudio.Services;

/// <summary>
/// 翻译结果缓存：key = sha256(model|target|原文)，带 TTL 与容量上限，
/// 命中直接跳过模型请求，重跑同一批视频几乎不耗时。
/// </summary>
public sealed class TranslationCache
{
    // 注意：System.Text.Json 默认不序列化字段，这里必须用属性，否则缓存写进去全是空对象
    private sealed class Entry
    {
        [JsonPropertyName("v")] public string V { get; set; } = "";
        [JsonPropertyName("t")] public long T { get; set; }
    }

    private readonly string _file;
    private readonly Dictionary<string, Entry> _map = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private int _dirty;

    public int Count { get { lock (_gate) return _map.Count; } }
    public int Hits { get; private set; }

    public TranslationCache()
    {
        _file = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SubtitleStudio", "translate-cache.json");
        Load();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_file)) return;
            var loaded = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(_file));
            if (loaded == null) return;
            int bad = 0;
            foreach (var kv in loaded)
            {
                if (string.IsNullOrEmpty(kv.Value?.V)) { bad++; continue; }   // 旧版本写坏的空条目直接丢
                _map[kv.Key] = kv.Value;
            }
            Logger.Info($"翻译缓存已加载 {_map.Count} 条" + (bad > 0 ? $"（丢弃 {bad} 条无效旧数据）" : ""));
        }
        catch (Exception ex)
        {
            Logger.Warn("翻译缓存读取失败，将重建：" + ex.Message);
        }
    }

    public static string Key(string model, string target, string text, string salt = "")
    {
        var raw = model + "\u0001" + target + "\u0001" + text + "\u0001" + salt;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash);
    }

    public string? Get(string key, int ttlDays)
    {
        lock (_gate)
        {
            if (!_map.TryGetValue(key, out var e)) return null;
            if (ttlDays > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() - e.T > ttlDays * 86400L)
            {
                _map.Remove(key);
                Interlocked.Increment(ref _dirty);
                return null;
            }
            e.T = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Hits++;
            return e.V;
        }
    }

    public void Put(string key, string value)
    {
        lock (_gate)
        {
            _map[key] = new Entry { V = value, T = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            Interlocked.Increment(ref _dirty);
        }
    }

    /// <summary>容量超限时按最久未用清理（等价 SQLite 版里的 VACUUM 语义）。</summary>
    public void Flush(int maxEntries = 200_000, int force = 0)
    {
        lock (_gate)
        {
            if (_dirty == 0 && force == 0) return;

            if (_map.Count > maxEntries)
            {
                var drop = _map.Count - maxEntries;
                foreach (var k in _map.OrderBy(kv => kv.Value.T).Take(drop).Select(kv => kv.Key).ToList())
                    _map.Remove(k);
                Logger.Info($"翻译缓存超出上限，已清理最旧 {drop} 条");
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                File.WriteAllText(_file, JsonSerializer.Serialize(_map));
                _dirty = 0;
            }
            catch (Exception ex)
            {
                Logger.Warn("翻译缓存写入失败：" + ex.Message);
            }
        }
    }
}
