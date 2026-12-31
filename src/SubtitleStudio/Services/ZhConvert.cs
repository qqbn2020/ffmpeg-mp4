using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace SubtitleStudio.Services;

/// <summary>
/// 内置繁体转简体：词典数据来自 OpenCC 官方表（源表 TSCharacters 3512 条 + TSPhrases 477 条，
/// 去掉自映射与多字条目后实际生效 3156 单字 + 351 词组；Apache-2.0，见仓库根 NOTICE-OpenCC-Data.txt），
/// 构建期 Brotli 压缩后嵌进 exe。
/// 纯内存查表：不需要用户装任何东西，毫秒级完成，且绝不改动字幕行数、不会漏行。
/// 词组表用来解决一对多歧义（頭<b>髮</b>→头<b>发</b>、<b>乾</b>坤不变、<b>乾</b>紅→<b>干</b>紅）。
/// </summary>
public static class ZhConvert
{
    private const string Resource = "Assets.zht2s.bin";

    private static readonly object Lock = new();
    private static Dictionary<char, string>? _chars;
    private static Dictionary<string, string>? _phrases;
    private static int _maxPhrase;
    private static bool _loaded;

    /// <summary>词典是否可用（瘦身版没嵌数据时为 false）。</summary>
    public static bool Available
    {
        get
        {
            if (!_loaded) Load();
            return _chars is { Count: > 0 };
        }
    }

    public static int CharCount { get { if (!_loaded) Load(); return _chars?.Count ?? 0; } }
    public static int PhraseCount { get { if (!_loaded) Load(); return _phrases?.Count ?? 0; } }

    private static void Load()
    {
        lock (Lock)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                var stream = typeof(ZhConvert).Assembly.GetManifestResourceStream(Resource);
                if (stream == null) return;

                string text;
                using (stream)
                using (var br = new BrotliStream(stream, CompressionMode.Decompress))
                using (var sr = new StreamReader(br, Encoding.UTF8))
                    text = sr.ReadToEnd();

                var lines = text.Split('\n');
                if (lines.Length < 3) return;

                _chars = new Dictionary<char, string>(4096);
                foreach (var e in lines[1].Split('|', StringSplitOptions.RemoveEmptyEntries))
                {
                    var sp = e.IndexOf(' ');
                    if (sp <= 0) continue;
                    var key = e.Substring(0, sp);
                    if (key.Length != 1) continue;              // 只做单字映射
                    _chars[key[0]] = e.Substring(sp + 1).Trim();
                }

                _phrases = new Dictionary<string, string>(1024, StringComparer.Ordinal);
                foreach (var e in lines[2].Split('|', StringSplitOptions.RemoveEmptyEntries))
                {
                    var sp = e.IndexOf(' ');
                    if (sp <= 0) continue;
                    var key = e.Substring(0, sp);
                    var val = e.Substring(sp + 1).Trim();
                    if (key.Length < 2 || key == val) continue;
                    _phrases[key] = val;
                    if (key.Length > _maxPhrase) _maxPhrase = key.Length;
                }
            }
            catch { _chars = null; _phrases = null; }
        }
    }

    /// <summary>整段繁→简；词典不可用时原样返回（调用方自行决定回退到 OpenCC 或大模型）。</summary>
    public static string ToSimple(string text)
    {
        if (string.IsNullOrEmpty(text) || !Available) return text;
        var chars = _chars!;
        var phrases = _phrases;

        // 先快速扫一遍，没命中繁体字就直接返回原串（大量英文/数字字幕走这条路）
        bool hit = false;
        for (int i = 0; i < text.Length; i++)
            if (chars.ContainsKey(text[i])) { hit = true; break; }
        if (!hit) return text;

        var sb = new StringBuilder(text.Length + 8);
        for (int i = 0; i < text.Length;)
        {
            // 词组优先：从最长 possible 往下找（最多比较 _maxPhrase-1 次哈希）
            bool matched = false;
            if (phrases != null && phrases.Count > 0)
            {
                int max = Math.Min(_maxPhrase, text.Length - i);
                for (int len = max; len >= 2; len--)
                {
                    if (phrases.TryGetValue(text.Substring(i, len), out var rep))
                    {
                        sb.Append(rep);
                        i += len;
                        matched = true;
                        break;
                    }
                }
            }
            if (matched) continue;

            if (chars.TryGetValue(text[i], out var s)) sb.Append(s);
            else sb.Append(text[i]);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>整行文本里有多少个字符被转换过（用于日志确认真的生效）。</summary>
    public static int DiffCount(string before, string after)
    {
        int n = 0;
        int len = Math.Min(before.Length, after.Length);
        for (int i = 0; i < len; i++) if (before[i] != after[i]) n++;
        return n + Math.Abs(before.Length - after.Length);
    }
}
