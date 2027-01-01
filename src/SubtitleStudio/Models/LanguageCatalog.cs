namespace SubtitleStudio.Models;

/// <summary>下拉框里的一个语言选项。</summary>
public sealed class LanguageOption
{
    public string Code { get; init; } = "";
    public string Display { get; init; } = "";
    public string English { get; init; } = "";
    public string Prompt { get; init; } = "";
    public override string ToString() => Display;
}

/// <summary>通用「值 + 显示名」下拉项。</summary>
public sealed class Choice
{
    public string Code { get; init; } = "";
    public string Label { get; init; } = "";
    public override string ToString() => Label;
}

/// <summary>
/// 字幕目标语言目录：统一语言代码、显示名与给大模型的提示词名称，
/// 并提供「源字幕语言是否已经是目标语言」的判断，用来跳过不必要的翻译。
/// </summary>
public static class LanguageCatalog
{
    public static readonly IReadOnlyList<LanguageOption> All = new List<LanguageOption>
    {
        new() { Code = "zh-Hans", Display = "简体中文", English = "Simplified Chinese", Prompt = "简体中文（Simplified Chinese）" },
        new() { Code = "zh-Hant", Display = "繁體中文", English = "Traditional Chinese", Prompt = "繁体中文（Traditional Chinese）" },
        new() { Code = "en", Display = "English", English = "English", Prompt = "英语（English）" },
        new() { Code = "ja", Display = "日本語", English = "Japanese", Prompt = "日语（Japanese）" },
        new() { Code = "ko", Display = "한국어", English = "Korean", Prompt = "韩语（Korean）" },
        new() { Code = "es", Display = "Español", English = "Spanish", Prompt = "西班牙语（Spanish）" },
        new() { Code = "fr", Display = "Français", English = "French", Prompt = "法语（French）" },
        new() { Code = "de", Display = "Deutsch", English = "German", Prompt = "德语（German）" },
        new() { Code = "ru", Display = "Русский", English = "Russian", Prompt = "俄语（Russian）" },
        new() { Code = "pt", Display = "Português", English = "Portuguese", Prompt = "葡萄牙语（Portuguese）" },
        new() { Code = "it", Display = "Italiano", English = "Italian", Prompt = "意大利语（Italian）" },
        new() { Code = "ar", Display = "العربية", English = "Arabic", Prompt = "阿拉伯语（Arabic）" },
        new() { Code = "th", Display = "ไทย", English = "Thai", Prompt = "泰语（Thai）" },
        new() { Code = "vi", Display = "Tiếng Việt", English = "Vietnamese", Prompt = "越南语（Vietnamese）" },
        new() { Code = "tr", Display = "Türkçe", English = "Turkish", Prompt = "土耳其语（Turkish）" },
    };

    /// <summary>双语字幕的上下顺序：primary = 目标语言在上，secondary = 原文在上。</summary>
    public static readonly IReadOnlyList<Choice> BilingualTops = new List<Choice>
    {
        new() { Code = "primary", Label = "目标语言在上" },
        new() { Code = "secondary", Label = "原文在上" },
    };

    public const string Default = "zh-Hans";

    /// <summary>把 ffprobe 的各种语言码（eng / chi / zh-CN / jpn…）统一成目录里的代码，无法识别返回空串。</summary>
    public static string Normalize(string? code)
    {
        var c = (code ?? "").Trim().Replace('_', '-').ToLowerInvariant();
        if (c.Length == 0) return "";

        switch (c)
        {
            case "zh" or "zho" or "chi" or "chs" or "zh-s" or "zh-cn" or "zh-sg" or "zh-hans" or "zh-hans-cn" or "cn": return "zh-Hans";
            case "cht" or "zh-t" or "zh-tw" or "zh-hk" or "zh-mo" or "zh-hant" or "zh-hant-tw" or "zh-hant-hk" or "tw" or "hk": return "zh-Hant";
            case "en" or "eng": return "en";
            case "ja" or "jpn" or "jp": return "ja";
            case "ko" or "kor" or "kr": return "ko";
            case "es" or "spa": return "es";
            case "fr" or "fra" or "fre": return "fr";
            case "de" or "deu" or "ger": return "de";
            case "ru" or "rus": return "ru";
            case "pt" or "por" or "pt-br": return "pt";
            case "it" or "ita": return "it";
            case "ar" or "ara": return "ar";
            case "th" or "tha": return "th";
            case "vi" or "vie": return "vi";
            case "tr" or "tur": return "tr";
        }

        var parts = c.Split('-', StringSplitOptions.RemoveEmptyEntries);
        var main = parts.Length > 0 ? parts[0] : c;
        if (main == "zh")
            return c.Contains("hant") || c.Contains("tw") || c.Contains("hk") || c.Contains("mo") ? "zh-Hant" : "zh-Hans";

        foreach (var l in All)
            if (string.Equals(l.Code, main, StringComparison.OrdinalIgnoreCase)) return l.Code;

        return "";
    }

    public static string Display(string? code)
    {
        var c = Normalize(code);
        foreach (var l in All)
            if (l.Code == c) return l.Display;
        return string.IsNullOrEmpty(code) ? "简体中文" : code!;
    }

    public static string PromptName(string? code)
    {
        var c = Normalize(code);
        foreach (var l in All)
            if (l.Code == c) return l.Prompt;
        return All[0].Prompt;
    }

    /// <summary>英文语言名（混元 hy-mt 官方英文提示词模板要求 "Simplified Chinese"/"Japanese"…）。</summary>
    public static string EnglishName(string? code)
    {
        var c = Normalize(code);
        foreach (var l in All)
            if (l.Code == c) return l.English;
        return All[0].English;
    }


    /// <summary>语言完全相同（简体与繁体视为不同语言，需要转换或翻译）。</summary>
    public static bool Same(string? a, string? b)
    {
        var na = Normalize(a);
        var nb = Normalize(b);
        return na.Length > 0 && na == nb;
    }

    public static bool IsZhHans(string? code) => Normalize(code) == "zh-Hans";
    public static bool IsZhHant(string? code) => Normalize(code) == "zh-Hant";

    /// <summary>内封字幕轨的规范语言码。</summary>
    public static string FromTrack(SubtitleTrack t)
    {
        if (t.Kind == "zh-s") return "zh-Hans";
        if (t.Kind == "zh-t") return "zh-Hant";
        if (t.Kind == "en") return "en";
        var n = Normalize(t.Language);
        if (n.Length == 0) n = Normalize(t.Title);
        return n;
    }
}

/// <summary>输出分辨率预设：默认 1080p，可选原画 / 4K / 2K / 720p / 480p。</summary>
public static class ResolutionPresets
{
    public const string Default = "1080";

    public static readonly IReadOnlyList<Choice> All = new List<Choice>
    {
        new() { Code = "source", Label = "原视频分辨率（不缩放）" },
        new() { Code = "2160", Label = "4K · 2160p" },
        new() { Code = "1440", Label = "2K · 1440p" },
        new() { Code = "1080", Label = "1080p（推荐）" },
        new() { Code = "720", Label = "720p" },
        new() { Code = "480", Label = "480p" },
    };

    public static string Normalize(string? code)
    {
        var c = (code ?? "").Trim().ToLowerInvariant().Replace("p", "");
        return c switch
        {
            "source" or "orig" or "original" or "keep" or "原画" or "原视频" or "原视频分辨率" or "same" => "source",
            "2160" or "4k" => "2160",
            "1440" or "2k" => "1440",
            "1080" or "full" => "1080",
            "720" => "720",
            "480" => "480",
            _ => "",
        };
    }

    public static (int W, int H) Size(string? code) => Normalize(code) switch
    {
        "2160" => (3840, 2160),
        "1440" => (2560, 1440),
        "1080" => (1920, 1080),
        "720" => (1280, 720),
        "480" => (854, 480),
        _ => (0, 0),
    };

    public static string Label(string? code)
    {
        var c = Normalize(code);
        foreach (var x in All)
            if (x.Code == c) return x.Label;
        return "1080p（推荐）";
    }
}
