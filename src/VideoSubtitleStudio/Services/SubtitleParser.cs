using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

public sealed record SubtitleLoadResult(SubtitleDocument Document, string EncodingName, string FormatName);

public static class SubtitleParser
{
    static SubtitleParser() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static void EnsureCodePages() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static readonly Regex TimeLineRegex = new(
        @"^\s*(\d{1,2}:\d{2}:\d{2}[,.]\d{1,3})\s*-->\s*(\d{1,2}:\d{2}:\d{2}[,.]\d{1,3})",
        RegexOptions.Compiled);

    private static readonly Regex HtmlTagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex AssOverrideRegex = new(@"\{[^}]*\}", RegexOptions.Compiled);

    public static SubtitleLoadResult Load(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);
        var (encoding, text) = DetectAndDecode(bytes);
        var format = DetectFormat(text);
        var doc = format switch
        {
            "ASS" or "SSA" => ParseAss(text),
            "VTT" => ParseVtt(text),
            _ => ParseSrt(text)
        };
        if (doc.Cues.Count == 0)
            throw new InvalidOperationException("字幕文件解析结果为空，请检查字幕内容与格式");
        return new SubtitleLoadResult(doc, encoding, format);
    }

    private static (string Name, string Text) DetectAndDecode(byte[] bytes)
    {
        if (bytes.Length == 0) return ("UTF-8", string.Empty);

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return ("UTF-8 BOM", new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3));
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return ("UTF-16 LE", Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2));
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return ("UTF-16 BE", Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2));

        var zeroOdd = 0;
        var zeroEven = 0;
        for (var i = 0; i < Math.Min(bytes.Length, 512); i++)
        {
            if (bytes[i] == 0)
            {
                if (i % 2 == 0) zeroEven++; else zeroOdd++;
            }
        }
        if (zeroOdd > 20 && zeroOdd > zeroEven * 4)
            return ("UTF-16 LE", Encoding.Unicode.GetString(bytes));
        if (zeroEven > 20 && zeroEven > zeroOdd * 4)
            return ("UTF-16 BE", Encoding.BigEndianUnicode.GetString(bytes));

        try
        {
            var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return ("UTF-8", strict.GetString(bytes));
        }
        catch (DecoderFallbackException)
        {
            // 非 UTF-8，继续按中文/日文传统编码评分
        }

        var candidates = new (string Name, Encoding Encoding)[]
        {
            ("GB18030", SafeEncoding("GB18030")),
            ("BIG5", SafeEncoding("BIG5")),
            ("Shift_JIS", SafeEncoding("Shift_JIS"))
        };

        var bestName = "GB18030";
        var bestText = candidates[0].Encoding.GetString(bytes);
        var bestScore = double.MinValue;
        foreach (var (name, enc) in candidates)
        {
            var candidate = enc.GetString(bytes);
            var score = ScoreText(candidate);
            if (score > bestScore)
            {
                bestScore = score;
                bestName = name;
                bestText = candidate;
            }
        }
        return (bestName, bestText);
    }

    private static Encoding SafeEncoding(string name)
    {
        try { return Encoding.GetEncoding(name); }
        catch { return Encoding.UTF8; }
    }

    private static double ScoreText(string text)
    {
        var cjk = 0;
        var kana = 0;
        var ascii = 0;
        var suspicious = 0;
        foreach (var c in text)
        {
            if (c == '\uFFFD' || char.IsControl(c) && c != '\n' && c != '\r' && c != '\t') suspicious += 3;
            else if (c >= 0x4E00 && c <= 0x9FFF) cjk++;
            else if (c >= 0x3040 && c <= 0x30FF) kana++;
            else if (c < 128) ascii++;
        }
        return cjk * 1.0 + kana * 0.6 + ascii * 0.2 - suspicious * 10.0;
    }

    private static string DetectFormat(string text)
    {
        var head = text.TrimStart('\uFEFF', ' ', '\r', '\n');
        if (head.StartsWith("[Script Info]", StringComparison.OrdinalIgnoreCase)) return "ASS";
        if (head.StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase)) return "VTT";
        return "SRT";
    }

    private static SubtitleDocument ParseSrt(string text)
    {
        var doc = new SubtitleDocument();
        var blocks = text.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var block in blocks)
        {
            var lines = block.Split('\n');
            var timingIndex = -1;
            for (var i = 0; i < Math.Min(2, lines.Length); i++)
            {
                if (TimeLineRegex.IsMatch(lines[i])) { timingIndex = i; break; }
            }
            if (timingIndex < 0) continue;
            var m = TimeLineRegex.Match(lines[timingIndex]);
            var start = ParseTime(m.Groups[1].Value);
            var end = ParseTime(m.Groups[2].Value);
            var body = string.Join("\n", lines.Skip(timingIndex + 1));
            body = CleanText(body);
            if (string.IsNullOrWhiteSpace(body)) continue;
            doc.Cues.Add(new SubtitleCue { Index = doc.Cues.Count + 1, Start = start, End = end, Text = body });
        }
        return doc;
    }

    private static SubtitleDocument ParseVtt(string text)
    {
        var doc = new SubtitleDocument();
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').TrimStart('\uFEFF');
        var firstBlank = normalized.IndexOf("\n\n", StringComparison.Ordinal);
        var body = firstBlank >= 0 ? normalized[(firstBlank + 2)..] : string.Empty;
        var blocks = body.Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var block in blocks)
        {
            var lines = block.Split('\n');
            if (lines[0].TrimStart().StartsWith("NOTE", StringComparison.OrdinalIgnoreCase) ||
                lines[0].TrimStart().StartsWith("STYLE", StringComparison.OrdinalIgnoreCase) ||
                lines[0].TrimStart().StartsWith("REGION", StringComparison.OrdinalIgnoreCase)) continue;
            var timingIndex = -1;
            for (var i = 0; i < Math.Min(2, lines.Length); i++)
            {
                if (TimeLineRegex.IsMatch(lines[i])) { timingIndex = i; break; }
            }
            if (timingIndex < 0) continue;
            var m = TimeLineRegex.Match(lines[timingIndex]);
            var content = CleanText(string.Join("\n", lines.Skip(timingIndex + 1)));
            if (string.IsNullOrWhiteSpace(content)) continue;
            doc.Cues.Add(new SubtitleCue
            {
                Index = doc.Cues.Count + 1,
                Start = ParseTime(m.Groups[1].Value),
                End = ParseTime(m.Groups[2].Value),
                Text = content
            });
        }
        return doc;
    }

    private static SubtitleDocument ParseAss(string text)
    {
        var doc = new SubtitleDocument();
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').TrimStart('\uFEFF');
        var lines = normalized.Split('\n');
        var inEvents = false;
        var fieldMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Layer"] = 0, ["Start"] = 1, ["End"] = 2, ["Style"] = 3, ["Name"] = 4,
            ["MarginL"] = 5, ["MarginR"] = 6, ["MarginV"] = 7, ["Effect"] = 8, ["Text"] = 9
        };

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                inEvents = line.Equals("[Events]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (line.StartsWith("PlayResX:", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(line["PlayResX:".Length..].Trim(), out var px) && px > 0) doc.PlayResX = px;
            if (line.StartsWith("PlayResY:", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(line["PlayResY:".Length..].Trim(), out var py) && py > 0) doc.PlayResY = py;

            if (!inEvents) continue;
            if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
            {
                fieldMap.Clear();
                var names = line["Format:".Length..].Split(',');
                for (var i = 0; i < names.Length; i++) fieldMap[names[i].Trim()] = i;
                continue;
            }
            if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line["Dialogue:".Length..].Split(',', Math.Max(10, fieldMap.Count));
            var maxNeeded = Math.Max(fieldMap.GetValueOrDefault("Start", 1),
                Math.Max(fieldMap.GetValueOrDefault("End", 2), fieldMap.GetValueOrDefault("Text", 9)));
            if (parts.Length <= maxNeeded) continue;
            var start = ParseAssTime(parts[fieldMap.GetValueOrDefault("Start", 1)].Trim());
            var end = ParseAssTime(parts[fieldMap.GetValueOrDefault("End", 2)].Trim());
            var content = CleanAssText(parts[fieldMap.GetValueOrDefault("Text", 9)]);
            if (string.IsNullOrWhiteSpace(content)) continue;
            doc.Cues.Add(new SubtitleCue { Index = doc.Cues.Count + 1, Start = start, End = end, Text = content });
        }
        return doc;
    }

    private static string CleanText(string input)
    {
        var cleaned = HtmlTagRegex.Replace(input, string.Empty)
            .Replace("&nbsp;", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("&amp;", "&", StringComparison.OrdinalIgnoreCase)
            .Replace("&lt;", "<", StringComparison.OrdinalIgnoreCase)
            .Replace("&gt;", ">", StringComparison.OrdinalIgnoreCase)
            .Replace("\r\n", "\n").Replace('\r', '\n');
        return string.Join("\n", cleaned.Split('\n').Select(l => l.TrimEnd())).Trim('\n');
    }

    private static string CleanAssText(string input)
    {
        var cleaned = AssOverrideRegex.Replace(input, string.Empty)
            .Replace("\\N", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("\\n", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("\\h", " ", StringComparison.OrdinalIgnoreCase);
        return cleaned.Trim();
    }

    private static TimeSpan ParseTime(string value)
    {
        var s = value.Trim().Replace(',', '.');
        var parts = s.Split(':');
        if (parts.Length == 3 &&
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) &&
            double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var sec))
        {
            var ms = (int)Math.Round(sec * 1000);
            return new TimeSpan(0, h, m, 0, ms);
        }
        return TimeSpan.Zero;
    }

    private static TimeSpan ParseAssTime(string value)
    {
        var s = value.Trim();
        var parts = s.Split(':');
        if (parts.Length == 3 &&
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) &&
            double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var sec))
        {
            return new TimeSpan(0, h, m, 0, (int)Math.Round(sec * 1000));
        }
        return TimeSpan.Zero;
    }
}
