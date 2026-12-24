using System.Text;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

/// <summary>
/// 译文字幕排版：按视觉宽度自动断行，并按语速上限（字/秒）给出超长告警。
/// 中日韩字符按 1 个宽度计，ASCII 字母数字按 0.55 计，尽量让中英混排的每行观感接近。
/// </summary>
public static class SubtitleLineBreaker
{
    private const string BreakAfterChars = "，。、；：！？,.;:!?…—～·)）】」』》〉\"”’";

    public static double CharWidth(char ch)
    {
        if (ch <= 0x7F) return char.IsLetterOrDigit(ch) ? 0.55 : 0.5;
        return 1.0;
    }

    public static double Measure(string text)
    {
        var width = 0.0;
        foreach (var ch in text) width += CharWidth(ch);
        return width;
    }

    /// <summary>按每行最大视觉宽度断行，最多保留 maxLines 行（超出部分合并进最后一行，不丢字）。</summary>
    public static string Wrap(string text, int maxCharsPerLine, int maxLines)
    {
        if (string.IsNullOrWhiteSpace(text)) return text ?? string.Empty;
        maxCharsPerLine = Math.Clamp(maxCharsPerLine, 0, 200);
        maxLines = Math.Clamp(maxLines, 1, 10);
        if (maxCharsPerLine <= 0) return text;

        var lines = new List<string>();
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            lines.AddRange(WrapSingle(line, maxCharsPerLine));
        }
        if (lines.Count == 0) return text;
        if (lines.Count > maxLines)
        {
            // 行数超限时优先保证「不丢字也不超宽」：只有在合并后宽度仍可接受时才合并
            while (lines.Count > maxLines && lines.Count >= 2)
            {
                var merged = lines[^2] + lines[^1];
                if (Measure(merged) > maxCharsPerLine * 1.35) break;
                lines.RemoveAt(lines.Count - 1);
                lines[^1] = merged;
            }
        }
        return string.Join("\n", lines);
    }

    private static List<string> WrapSingle(string text, int max)
    {
        var lines = new List<string>();
        var rest = text;
        while (Measure(rest) > max && rest.Length > 1)
        {
            var cut = FindCut(rest, max);
            if (cut <= 0 || cut >= rest.Length)
            {
                lines.Add(rest);
                return lines;
            }
            lines.Add(rest[..cut].TrimEnd());
            rest = rest[cut..].TrimStart();
        }
        if (rest.Length > 0) lines.Add(rest);
        return lines;
    }

    private static int FindCut(string s, int max)
    {
        var width = 0.0;
        var limit = 0;
        for (var i = 0; i < s.Length; i++)
        {
            width += CharWidth(s[i]);
            if (width <= max) limit = i + 1;
            else break;
        }
        if (limit <= 0) limit = 1;

        var minBack = Math.Max(0, limit - Math.Max(4, max / 2));
        for (var i = limit - 1; i >= minBack; i--)
        {
            if (BreakAfterChars.IndexOf(s[i]) >= 0) return i + 1;
        }

        var lastSpace = s.LastIndexOf(' ', Math.Max(0, limit - 1));
        if (lastSpace >= Math.Max(1, limit / 2)) return lastSpace + 1;
        return limit;
    }

    /// <summary>对译文逐条断行，并按语速上限统计超长条目数。返回超长条目数。</summary>
    public static int ApplyToResult(TranslationResult result, TranslationOptions options)
    {
        var overflows = 0;
        for (var i = 0; i < result.Translated.Count; i++)
        {
            var cue = result.Translated[i];
            var sourceDuration = i < result.Original.Count
                ? (result.Original[i].End - result.Original[i].Start).TotalSeconds
                : (cue.End - cue.Start).TotalSeconds;
            var (formatted, overflow) = Format(cue.Text, sourceDuration, options);
            cue.Text = formatted;
            if (overflow) overflows++;
        }
        return overflows;
    }

    /// <summary>按配置断行并判断是否超出语速上限。</summary>
    public static (string Text, bool Overflow) Format(string text, double durationSeconds, TranslationOptions options)
    {
        var maxLines = Math.Clamp(options.MaxLinesPerCue, 1, 6);
        var lineLimit = options.MaxCharsPerLine;
        var formatted = lineLimit > 0 ? Wrap(text, lineLimit, maxLines) : text;
        if (options.MaxCps <= 0 || durationSeconds <= 0.2) return (formatted, false);

        var units = formatted.Replace("\n", "").Length;
        var allowed = options.MaxCps * durationSeconds;
        return (formatted, units > allowed + 0.5);
    }
}
