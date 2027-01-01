using System.Text.Json.Serialization;

namespace SubtitleStudio.Models;

public sealed class SubtitleTrack
{
    public int Index { get; set; }
    public string Language { get; set; } = "unknown";
    public string Title { get; set; } = "";
    public string Codec { get; set; } = "";

    /// <summary>zh-s / zh-t / en / other —— 决定走 OpenCC 还是 AI 翻译</summary>
    [JsonIgnore]
    public string Kind => Detect(Language, Title);

    [JsonIgnore]
    public string Display
    {
        get
        {
            var t = string.IsNullOrWhiteSpace(Title) ? "" : " · " + Title;
            return $"[{Index}] {LanguageName(Language)}{t}";
        }
    }

    public static string Detect(string lang, string title)
    {
        var l = (lang ?? "").Trim().ToLowerInvariant();
        var t = (title ?? "").Trim().ToLowerInvariant();
        bool trad = l.Contains("cht") || l.Contains("hant") || t.Contains("traditional")
                    || t.Contains("cht") || t.Contains("hant") || t.Contains("hong")
                    || t.Contains("繁") || t.Contains("粤");

        // 语言代码按完整代码匹配，不能用 Contains("zh"/"en") 扫标题：
        // 否则 French 会命中 en，machine 会命中 zh，造成选错翻译链路。
        bool zh = l is "zh" or "zho" or "chi" or "chs" or "cht"
                  || l.StartsWith("zh-", StringComparison.Ordinal)
                  || l.StartsWith("zh_", StringComparison.Ordinal)
                  || l.Contains("中文") || l.Contains("中文字幕")
                  || ((l.Length == 0 || l is "und" or "unknown") &&
                      (t.Contains("chinese") || t.Contains("中文")));
        if (zh) return trad ? "zh-t" : "zh-s";

        bool en = l is "en" or "eng" or "english"
                  || l.StartsWith("en-", StringComparison.Ordinal)
                  || l.StartsWith("en_", StringComparison.Ordinal)
                  || ((l.Length == 0 || l is "und" or "unknown") && t.Contains("english"));
        return en ? "en" : "other";
    }

    public static string LanguageName(string code) => code.ToLowerInvariant() switch
    {
        "chi" or "zho" or "zh" => "中文",
        "eng" or "en" => "英文",
        "jpn" or "ja" => "日文",
        "kor" or "ko" => "韩文",
        "fra" or "fr" => "法文",
        "deu" or "de" => "德文",
        "spa" or "es" => "西文",
        "rus" or "ru" => "俄文",
        "" or "unknown" => "未标注",
        _ => code,
    };
}

public sealed class AudioTrack
{
    public int Index { get; set; }
    public string Language { get; set; } = "";
    public string Codec { get; set; } = "";
    public int Channels { get; set; }

    [JsonIgnore]
    public string Display => $"[{Index}] {SubtitleTrack.LanguageName(Language)} · {Codec.ToUpperInvariant()}{(Channels > 0 ? " · " + Channels + "ch" : "")}";
}

/// <summary>ffprobe 解析结果。</summary>
public sealed class MediaInfo
{
    public double DurationSec { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string VideoCodec { get; set; } = "";
    public int VideoIndex { get; set; }
    public List<SubtitleTrack> Subtitles { get; set; } = new();
    public List<AudioTrack> Audios { get; set; } = new();
    public bool Ok { get; set; }
    public string Error { get; set; } = "";

    [JsonIgnore]
    public string Resolution => Width > 0 ? $"{Width}×{Height}" : "—";

    public static string FormatDuration(double sec)
    {
        if (sec <= 0) return "--:--:--";
        var t = TimeSpan.FromSeconds(sec);
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "—";
        double v = bytes;
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {u[i]}";
    }
}

internal sealed class ProbeJson
{
    public sealed class Stream
    {
        public int index { get; set; }
        public string? codec_type { get; set; }
        public string? codec_name { get; set; }
        public int? width { get; set; }
        public int? height { get; set; }
        public int? channels { get; set; }
        public Dictionary<string, string>? tags { get; set; }
    }

    public sealed class Format
    {
        public string? duration { get; set; }
        public string? size { get; set; }
    }

    public List<Stream> streams { get; set; } = new();
    public Format? format { get; set; }
}
