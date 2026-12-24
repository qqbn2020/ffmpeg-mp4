using System.Globalization;
using System.Text;

namespace VideoSubtitleStudio.Models;

public enum SubtitleMode
{
    None,
    EmbeddedBurn,
    ExternalBurn,
    ExternalSoft,
    ExtractEmbedded
}

public sealed class SubtitleStyle
{
    public string FontName { get; set; } = "Microsoft YaHei";
    public int FontSize { get; set; } = 24;
    public string PrimaryColor { get; set; } = "#FFFFFF";
    public string OutlineColor { get; set; } = "#000000";
    public int Outline { get; set; } = 2;
    public int Shadow { get; set; } = 1;
    public int Alignment { get; set; } = 2;
    public int MarginV { get; set; } = 20;
    public bool Bold { get; set; }

    public string ToAssColor(string hex) => ToAssColor(hex, 0);

    public static string ToAssColor(string hex, int alpha)
    {
        var value = (hex ?? "").Trim().TrimStart('#');
        if (value.Length == 6 && int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            var r = (rgb >> 16) & 0xFF;
            var g = (rgb >> 8) & 0xFF;
            var b = rgb & 0xFF;
            return $"&H{alpha:X2}{b:X2}{g:X2}{r:X2}";
        }
        return $"&H{alpha:X2}000000";
    }

    public string ToAssStyleLine(int playResX, int playResY)
    {
        var font = string.IsNullOrWhiteSpace(FontName) ? "Microsoft YaHei" : FontName.Trim();
        var size = Math.Clamp(FontSize, 8, 120);
        var alignment = Alignment is >= 1 and <= 9 ? Alignment : 2;
        return "Style: Default," + font + "," + size + "," +
               ToAssColor(PrimaryColor) + "," + ToAssColor(PrimaryColor) + "," +
               ToAssColor(OutlineColor) + "," + ToAssColor(OutlineColor, 128) + "," +
               (Bold ? "-1" : "0") + ",0,0,0,100,100,0,0,1," +
               Math.Clamp(Outline, 0, 10) + "," + Math.Clamp(Shadow, 0, 10) + "," +
               alignment + ",20,20," + Math.Clamp(MarginV, 0, 200) + ",1";
    }

    public string ToForceStyleString()
    {
        var font = string.IsNullOrWhiteSpace(FontName) ? "Microsoft YaHei" : FontName.Trim();
        return $"FontName={font},FontSize={Math.Clamp(FontSize, 8, 120)}," +
               $"PrimaryColour={ToAssColor(PrimaryColor)},OutlineColour={ToAssColor(OutlineColor)}," +
               $"Outline={Math.Clamp(Outline, 0, 10)},Shadow={Math.Clamp(Shadow, 0, 10)}," +
               $"Alignment={(Alignment is >= 1 and <= 9 ? Alignment : 2)}," +
               $"MarginV={Math.Clamp(MarginV, 0, 200)},Bold={(Bold ? -1 : 0)}";
    }

    public SubtitleStyle Clone() => (SubtitleStyle)MemberwiseClone();
}

public sealed class SubtitleOptions
{
    public SubtitleMode Mode { get; set; } = SubtitleMode.None;
    public int EmbeddedTrackIndex { get; set; }
    public string ExternalPath { get; set; } = string.Empty;
    public string TranslatedPath { get; set; } = string.Empty;
    public string ExtractFormat { get; set; } = "srt";
    public string LanguageTag { get; set; } = "chi";
    public SubtitleStyle Style { get; set; } = new();
    /// <summary>字幕时间轴整体偏移（秒）：正数延后，负数提前</summary>
    public double OffsetSeconds { get; set; }

    public override string ToString() => Mode switch
    {
        SubtitleMode.None => "默认（不处理字幕）",
        SubtitleMode.EmbeddedBurn => "内嵌字幕直压",
        SubtitleMode.ExternalBurn => "外挂字幕硬压",
        SubtitleMode.ExternalSoft => "外挂字幕软封装",
        SubtitleMode.ExtractEmbedded => "仅提取字幕",
        _ => "默认"
    };

    public SubtitleOptions Clone() => new()
    {
        Mode = Mode,
        EmbeddedTrackIndex = EmbeddedTrackIndex,
        ExternalPath = ExternalPath,
        TranslatedPath = TranslatedPath,
        ExtractFormat = ExtractFormat,
        LanguageTag = LanguageTag,
        OffsetSeconds = OffsetSeconds,
        Style = Style.Clone()
    };
}

public sealed class SubtitleCue
{
    public int Index { get; set; }
    public TimeSpan Start { get; set; }
    public TimeSpan End { get; set; }
    public string Text { get; set; } = string.Empty;
}

public sealed class SubtitleDocument
{
    public int PlayResX { get; set; } = 1920;
    public int PlayResY { get; set; } = 1080;
    public List<SubtitleCue> Cues { get; set; } = new();

    /// <summary>整体平移时间轴（秒）。移出片头（end ≤ 0）的条目会被丢弃，并重新编号保证 id 连续。</summary>
    public void Shift(double seconds)
    {
        if (Math.Abs(seconds) < 0.001 || Cues.Count == 0) return;
        var delta = TimeSpan.FromSeconds(seconds);
        var kept = new List<SubtitleCue>(Cues.Count);
        foreach (var cue in Cues)
        {
            var start = cue.Start + delta;
            var end = cue.End + delta;
            if (end <= TimeSpan.Zero) continue;
            cue.Start = start < TimeSpan.Zero ? TimeSpan.Zero : start;
            cue.End = end;
            kept.Add(cue);
        }
        Cues = kept;
        for (var i = 0; i < Cues.Count; i++) Cues[i].Index = i + 1;
    }

    public string ToAss(SubtitleStyle style)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[Script Info]");
        sb.AppendLine("Title: VideoSubtitleStudio");
        sb.AppendLine("ScriptType: v4.00+");
        sb.AppendLine("WrapStyle: 0");
        sb.AppendLine("ScaledBorderAndShadow: yes");
        sb.AppendLine($"PlayResX: {PlayResX}");
        sb.AppendLine($"PlayResY: {PlayResY}");
        sb.AppendLine();
        sb.AppendLine("[V4+ Styles]");
        sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
        sb.AppendLine(style.ToAssStyleLine(PlayResX, PlayResY));
        sb.AppendLine();
        sb.AppendLine("[Events]");
        sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
        foreach (var cue in Cues)
        {
            var text = cue.Text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\\N");
            sb.AppendLine($"Dialogue: 0,{FormatAssTime(cue.Start)},{FormatAssTime(cue.End)},Default,,0,0,0,,{text}");
        }
        return sb.ToString();
    }

    public string ToSrt()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < Cues.Count; i++)
        {
            var cue = Cues[i];
            sb.AppendLine((i + 1).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine($"{FormatSrtTime(cue.Start)} --> {FormatSrtTime(cue.End)}");
            sb.AppendLine(cue.Text.Replace("\r\n", "\n").Replace('\r', '\n'));
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string FormatAssTime(TimeSpan t) =>
        $"{(int)t.TotalHours}:{t.Minutes:D2}:{t.Seconds:D2}.{t.Milliseconds / 10:D2}";

    private static string FormatSrtTime(TimeSpan t) =>
        $"{(int)t.TotalHours:D2}:{t.Minutes:D2}:{t.Seconds:D2},{t.Milliseconds:D3}";
}
