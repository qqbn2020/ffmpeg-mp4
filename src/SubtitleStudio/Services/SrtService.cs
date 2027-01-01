using System.Text;
using System.Text.RegularExpressions;
using SubtitleStudio.Models;

namespace SubtitleStudio.Services;

public sealed class SrtEntry
{
    public int Index { get; set; }
    public TimeSpan Start { get; set; }
    public TimeSpan End { get; set; }
    public List<string> Lines { get; } = new();
}

/// <summary>烧录字幕的外观样式（来自全局设置或单条任务覆盖）。</summary>
public sealed record AssStyle(string Font, int FontSize, string Primary, string Secondary, string Outline, int OutlineWidth, int MarginV)
{
    public static AssStyle From(JobItem job) => new(
        string.IsNullOrWhiteSpace(job.SubFont) ? "KaiTi" : job.SubFont.Trim(),
        Math.Clamp(job.SubFontSize, 8, 200),
        job.SubPrimaryColor, job.SubSecondaryColor, job.SubOutlineColor,
        Math.Clamp(job.SubOutlineWidth, 0, 10), Math.Max(0, job.SubMarginV));
}

/// <summary>字幕提取 / SRT 解析 / 清洗 / 断行 / 时间偏移 / OpenCC 繁转简。</summary>
public sealed class SrtService
{
    private readonly ToolPaths _tools;

    public SrtService(ToolPaths tools) => _tools = tools;

    // ---------------- 提取 ----------------

    /// <summary>把视频里的每条字幕轨导出成独立 srt，文件名沿用 {index}_{lang}_{title}.srt 便于识别。</summary>
    public async Task<List<string>> ExtractAsync(string video, string outDir, IEnumerable<SubtitleTrack> tracks, CancellationToken ct)
    {
        var files = new List<string>();
        if (!_tools.HasFfmpeg) return files;
        Directory.CreateDirectory(outDir);

        foreach (var t in tracks)
        {
            var name = $"{t.Index}_{Sanitize(t.Language)}";
            if (!string.IsNullOrWhiteSpace(t.Title)) name += "_" + Sanitize(t.Title);
            var file = Path.Combine(outDir, name + ".srt");

            if (File.Exists(file) && new FileInfo(file).Length > 0)
            {
                files.Add(file);
                continue;
            }

            var code = await ProcessEx.CaptureAsync(_tools.Ffmpeg, new[]
            {
                "-y", "-hide_banner", "-loglevel", "error", "-nostdin", "-i", video,
                "-map", "0:" + t.Index, file,
            }, ct).ConfigureAwait(false);

            if (code.Code == 0 && File.Exists(file) && new FileInfo(file).Length > 0)
            {
                Logger.Ok($"已导出字幕：{Path.GetFileName(file)}");
                files.Add(file);
            }
            else
            {
                Logger.Warn($"字幕轨 {t.Index} 提取失败（{t.Codec}），跳过");
                try { if (File.Exists(file)) File.Delete(file); } catch { }
            }
        }
        return files;
    }

    /// <summary>按「简体 > 繁体 > 英文(非SDH) > 其他最大文件」挑源，和脚本里的优先级一致。</summary>
    /// <summary>探测阶段的预览：按 简体 → 繁体 → 英文(非SDH) → 其他 估计会选哪条轨。</summary>
    public static SubtitleTrack? Predict(List<SubtitleTrack> tracks)
    {
        if (tracks.Count == 0) return null;
        bool Sdh(SubtitleTrack t) => (t.Title ?? "").Contains("sdh", StringComparison.OrdinalIgnoreCase)
                                     || (t.Title ?? "").Contains(" burned", StringComparison.OrdinalIgnoreCase);
        return tracks.FirstOrDefault(t => t.Kind == "zh-s" && !Sdh(t))
               ?? tracks.FirstOrDefault(t => t.Kind == "zh-t")
               ?? tracks.FirstOrDefault(t => t.Kind == "en" && !Sdh(t))
               ?? tracks.FirstOrDefault(t => t.Kind == "en")
               ?? tracks[0];
    }

    public (SubtitleTrack? track, string file, string kind) PickSource(
        List<SubtitleTrack> tracks, List<string> files, int manualIndex)
    {
        if (manualIndex >= 0)
        {
            var m = tracks.FirstOrDefault(t => t.Index == manualIndex);
            if (m != null)
            {
                var f = files.FirstOrDefault(x => Path.GetFileName(x).StartsWith(manualIndex + "_"));
                if (f != null) return (m, f, m.Kind);
            }
        }

        var pairs = tracks
            .Select(t => (t, f: files.FirstOrDefault(x => Path.GetFileName(x).StartsWith(t.Index + "_"))))
            .Where(x => x.f != null)
            .ToList();
        if (pairs.Count == 0) return (null, "", "none");

        var zhS = pairs.FirstOrDefault(p => p.t.Kind == "zh-s" && !p.f!.Contains("SDH", StringComparison.OrdinalIgnoreCase));
        if (zhS.t != null) return (zhS.t, zhS.f!, "zh-s");

        var zhT = pairs.FirstOrDefault(p => p.t.Kind == "zh-t");
        if (zhT.t != null) return (zhT.t, zhT.f!, "zh-t");

        var en = pairs.FirstOrDefault(p => p.t.Kind == "en" && !p.f!.Contains("SDH", StringComparison.OrdinalIgnoreCase));
        if (en.t != null) return (en.t, en.f!, "en");

        var enSdh = pairs.FirstOrDefault(p => p.t.Kind == "en");
        if (enSdh.t != null) return (enSdh.t, enSdh.f!, "en");

        var any = pairs.OrderByDescending(p => SafeSize(p.f!)).First();
        return (any.t, any.f!, "other");
    }

    private static long SafeSize(string f)
    {
        try { return new FileInfo(f).Length; } catch { return 0; }
    }

    // ---------------- 外部字幕文件 ----------------

    private static readonly string[] HansTokens = { "zh-hans", "zh-s", "zh-cn", "zh_cn", "chs", "sc", "gb", "gb2312", "simplified", "简体", "简中" };
    private static readonly string[] HantTokens = { "zh-hant", "zh-t", "zh-tw", "zh-tw", "cht", "tc", "big5", "traditional", "繁體", "繁体", "繁中" };

    /// <summary>本地字幕文件的语言：先看文件名里的语言标记（.chs / .en / .ja…），再看内容文字系统；都判不出返回空串。</summary>
    public static string DetectLanguageFromFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        var tokens = Regex.Split(name, @"[^a-z0-9\u4e00-\u9fff]+").Where(t => t.Length > 0).ToList();
        var joined = name.Replace('_', '-');

        foreach (var t in HantTokens)
            if (joined.Contains(t, StringComparison.Ordinal) || tokens.Contains(t)) return "zh-Hant";
        foreach (var t in HansTokens)
            if (joined.Contains(t, StringComparison.Ordinal) || tokens.Contains(t)) return "zh-Hans";

        foreach (var t in new[] { "english", "eng", "en" })
            if (tokens.Contains(t)) return "en";
        foreach (var t in new[] { "japanese", "jpn", "jp", "ja", "日语", "日文" })
            if (tokens.Contains(t)) return "ja";
        foreach (var t in new[] { "korean", "kor", "ko", "韩语", "韩文" })
            if (tokens.Contains(t)) return "ko";
        foreach (var t in new[] { "spa", "es" })
            if (tokens.Contains(t)) return "es";
        foreach (var t in new[] { "fre", "fra", "fr" })
            if (tokens.Contains(t)) return "fr";
        foreach (var t in new[] { "ger", "deu", "de" })
            if (tokens.Contains(t)) return "de";
        foreach (var t in new[] { "rus", "ru" })
            if (tokens.Contains(t)) return "ru";
        foreach (var t in new[] { "por", "pt" })
            if (tokens.Contains(t)) return "pt";
        foreach (var t in new[] { "ita", "it" })
            if (tokens.Contains(t)) return "it";
        foreach (var t in new[] { "ara", "ar" })
            if (tokens.Contains(t)) return "ar";
        foreach (var t in new[] { "tha", "th" })
            if (tokens.Contains(t)) return "th";
        foreach (var t in new[] { "vie", "vi" })
            if (tokens.Contains(t)) return "vi";
        foreach (var t in new[] { "tur", "tr" })
            if (tokens.Contains(t)) return "tr";

        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            return DetectLanguageFromText(text);
        }
        catch { return ""; }
    }

    /// <summary>按文字系统推断语言：假名→日语、谚文→韩语、西里尔→俄语、汉字→简/繁、纯拉丁→英语。</summary>
    public static string DetectLanguageFromText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sample = text.Length > 40000 ? text[..40000] : text;
        int kana = 0, hangul = 0, cjk = 0, cyr = 0, arab = 0, thai = 0, latin = 0, trad = 0;
        const string tradOnly = "這個們說時會來對開關還讓給過現點發現實經樣區間變動問題與為認識覺書電話語讀寫看見氣車愛買賣錢師學習體華東門馬鳥魚國圖畫歸為與專業團結轉帳陽陰雲風飛飯館";
        foreach (var ch in sample)
        {
            if (ch >= '\u3040' && ch <= '\u30ff') kana++;
            else if (ch >= '\uac00' && ch <= '\ud7af') hangul++;
            else if (ch >= '\u4e00' && ch <= '\u9fff') { cjk++; if (tradOnly.Contains(ch)) trad++; }
            else if (ch >= '\u0400' && ch <= '\u04ff') cyr++;
            else if (ch >= '\u0600' && ch <= '\u06ff') arab++;
            else if (ch >= '\u0e00' && ch <= '\u0e7f') thai++;
            else if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')) latin++;
        }
        if (kana >= 4 && kana * 6 >= cjk) return "ja";
        if (hangul >= 4) return "ko";
        if (cyr >= 6) return "ru";
        if (arab >= 6) return "ar";
        if (thai >= 6) return "th";
        if (cjk >= 6)
            return trad > 0 && trad * 12 >= cjk ? "zh-Hant" : "zh-Hans";
        if (latin >= 12) return "en";
        return "";
    }

    /// <summary>把外部字幕统一成 SRT：.srt 原样返回；.ass/.ssa/.vtt 用 ffmpeg 转换到临时目录。</summary>
    public async Task<string?> EnsureSrtAsync(string source, string tempDir, CancellationToken ct)
    {
        if (!File.Exists(source)) return null;
        var ext = Path.GetExtension(source).ToLowerInvariant();
        if (ext == ".srt") return source;
        if (!_tools.HasFfmpeg) return null;

        Directory.CreateDirectory(tempDir);
        var dst = Path.Combine(tempDir, "external.srt");
        var r = await ProcessEx.CaptureAsync(_tools.Ffmpeg, new[]
        {
            "-y", "-hide_banner", "-loglevel", "error", "-nostdin", "-i", source, dst,
        }, ct).ConfigureAwait(false);
        return r.Code == 0 && File.Exists(dst) && new FileInfo(dst).Length > 0 ? dst : null;
    }

    // ---------------- OpenCC ----------------

    public async Task<bool> OpenccAsync(string input, string output, CancellationToken ct)
    {
        if (!_tools.HasOpencc) return false;
        var r = await ProcessEx.CaptureAsync(_tools.Opencc, new[]
        {
            "-i", input, "-o", output, "-c", _tools.OpenccConfig,
        }, ct).ConfigureAwait(false);
        return r.Code == 0 && File.Exists(output) && new FileInfo(output).Length > 0;
    }

    // ---------------- SRT 解析 / 写出 ----------------

    public static List<SrtEntry> Parse(string file)
    {
        var list = new List<SrtEntry>();
        if (!File.Exists(file)) return list;

        var text = File.ReadAllText(file, Encoding.UTF8);
        text = text.Replace("\ufeff", "").Replace("\r\n", "\n").Replace('\r', '\n');

        SrtEntry? cur = null;
        bool afterTime = false;

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Replace("\ufeff", "");
            line = Regex.Replace(line, @"\s+", " ").Trim();
            if (line.Length == 0) { afterTime = false; continue; }

            var m = TimeRegex.Match(line);
            if (m.Success)
            {
                // 时间行一定在文本之前，直接开新条目，不依赖空行是否规范
                cur = new SrtEntry
                {
                    Index = list.Count + 1,
                    Start = Ts(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value),
                    End = Ts(m.Groups[5].Value, m.Groups[6].Value, m.Groups[7].Value, m.Groups[8].Value),
                };
                list.Add(cur);
                afterTime = true;
                continue;
            }

            if (cur == null || !afterTime) continue;   // 序号行、文件头部说明都走这里丢掉

            var clean = Clean(line);
            if (clean.Length == 0) continue;

            // 对话行前置 "-" 时换行处理，保持与原脚本一致
            if (line.StartsWith('-') && cur.Lines.Count > 0) cur.Lines.Add(clean);
            else if (cur.Lines.Count == 0) cur.Lines.Add(clean);
            else cur.Lines[cur.Lines.Count - 1] += " " + clean;
        }

        list.RemoveAll(e => e.Lines.Count == 0);
        for (int i = 0; i < list.Count; i++) list[i].Index = i + 1;
        return list;
    }

    private static readonly Regex TimeRegex = new(
        @"^(\d{1,3}):(\d{2}):(\d{2})[,.](\d{1,3})\s*-->\s*(\d{1,3}):(\d{2}):(\d{2})[,.](\d{1,3})",
        RegexOptions.Compiled);

    private static TimeSpan Ts(string h, string m, string s, string ms)
        => new TimeSpan(0, int.Parse(h), int.Parse(m), int.Parse(s),
                        int.Parse(ms.PadRight(3, '0')[..3]));

    public static void Write(string file, List<SrtEntry> entries)
    {
        var sb = new StringBuilder();
        int i = 1;
        foreach (var e in entries)
        {
            sb.Append(i++).Append('\n');
            sb.Append(Fmt(e.Start)).Append(" --> ").Append(Fmt(e.End)).Append('\n');
            foreach (var l in e.Lines) sb.Append(l).Append('\n');
            sb.Append('\n');
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
    }

    private static string Fmt(TimeSpan t)
        => $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}";

    /// <summary>一条要写进 ASS 的字幕：Top 为上面那部分，Bottom 为双语时的下面那部分。</summary>
    public sealed class AssLine
    {
        public TimeSpan Start { get; init; }
        public TimeSpan End { get; init; }
        public List<string> Top { get; init; } = new();
        public List<string> Bottom { get; init; } = new();
    }

    /// <summary>
    /// 写出 ASS：字体/字号/颜色/描边/底部边距全部来自任务参数。
    /// PlayRes 用 512×288（比照 SRT 默认比例），所以字号 20 在 1080p 上仍是大家熟悉的大小；
    /// 双语时副行用内联 \fs / \c 改成更小字号与第二种颜色。
    /// </summary>
    public static void WriteAss(string file, List<AssLine> lines, AssStyle st, bool bilingual)
    {
        var sb = new StringBuilder();
        sb.Append("[Script Info]\nScriptType: v4.00+\nPlayResX: 512\nPlayResY: 288\nWrapStyle: 2\nScaledBorderAndShadow: yes\n\n");
        sb.Append("[V4+ Styles]\n");
        sb.Append("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n");
        sb.Append($"Style: Default,{st.Font},{st.FontSize},{ToAss(st.Primary)},{ToAss(st.Primary)},{ToAss(st.Outline)},&H80000000,0,0,0,0,100,100,0,0,1,{st.OutlineWidth},0,2,20,20,{st.MarginV},1\n");
        sb.Append("\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n");

        int secSize = Math.Max(10, st.FontSize - 3);
        string secTag = $"{{\\fs{secSize}\\c{ToAssRaw(st.Secondary)}}}";

        foreach (var e in lines)
        {
            var top = e.Top.Where(x => x.Length > 0).ToList();
            var bottom = e.Bottom.Where(x => x.Length > 0).ToList();
            if (top.Count == 0 && bottom.Count == 0) continue;

            var body = string.Join("\\N", top.Select(EscapeAss));
            if (bilingual && bottom.Count > 0)
            {
                var tail = string.Join("\\N", bottom.Select(EscapeAss));
                body = body.Length > 0 ? body + "\\N" + secTag + tail : secTag + tail;
            }

            sb.Append($"Dialogue: 0,{FmtAss(e.Start)},{FmtAss(e.End)},Default,,0,0,0,,{body}\n");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
    }

    private static string FmtAss(TimeSpan t)
        => $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds / 10:00}";

    private static string EscapeAss(string s)
        => s.Replace("\\", "＼").Replace("{", "（").Replace("}", "）").Replace("\r", "").Replace("\n", " ");

    private static string ToAss(string? hex) => "&H00" + ToAssRaw(hex);

    /// <summary>#RRGGBB → BBGGRR（ASS 的 &amp;H 颜色字节序）。</summary>
    private static string ToAssRaw(string? hex)
    {
        var h = (hex ?? "").Trim().TrimStart('#');
        if (h.Length == 3) h = string.Concat(h[0], h[0], h[1], h[1], h[2], h[2]);
        if (h.Length != 6 || !int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var v))
            return "FFFFFF";
        int r = (v >> 16) & 0xFF, g = (v >> 8) & 0xFF, b = v & 0xFF;
        return $"{b:X2}{g:X2}{r:X2}";
    }

    public static void Shift(List<SrtEntry> entries, double seconds)
    {
        if (Math.Abs(seconds) < 0.001) return;
        var d = TimeSpan.FromSeconds(seconds);
        foreach (var e in entries)
        {
            e.Start = Max0(e.Start + d);
            e.End = Max0(e.End + d);
            if (e.End <= e.Start) e.End = e.Start + TimeSpan.FromMilliseconds(400);
        }
    }

    private static TimeSpan Max0(TimeSpan t) => t < TimeSpan.Zero ? TimeSpan.Zero : t;

    /// <summary>去标签、去 ♪ # * 与 [] {} () 说明性内容。</summary>
    public static string Clean(string line)
    {
        var s = Regex.Replace(line, "<[^>]*>", "");
        s = s.Replace("♪", "").Replace("#", "").Replace("*", "");
        s = Regex.Replace(s, @"\[[^\]]*\]", "");
        s = Regex.Replace(s, @"\{[^}]*\}", "");
        s = Regex.Replace(s, @"\([^)]*\)", "");
        s = s.Trim();
        if (s == "-" || s.Length == 0) return "";
        s = Regex.Replace(s, @"^-\s*", "");
        if (Regex.IsMatch(s, @"^\[.*\]$")) return "";
        return s.Trim();
    }

    // ---------------- 断行（按显示宽度，中文算 2） ----------------

    public static int Width(string s)
    {
        int w = 0;
        foreach (var ch in s)
        {
            w += (ch >= '\u4e00' && ch <= '\u9fff') || (ch >= '\u3000' && ch <= '\u303f') || (ch >= '\uff00' && ch <= '\uffef') ? 2 : 1;
        }
        return w;
    }

    public static List<string> Wrap(string line, int maxWidth)
    {
        line = line.Trim();
        if (line.Length == 0 || Width(line) <= maxWidth) return new List<string> { line };

        var outLines = new List<string>();
        var cur = new StringBuilder();
        int curW = 0, lastBreak = -1;

        foreach (var ch in line)
        {
            int cw = (ch >= '\u4e00' && ch <= '\u9fff') || (ch >= '\u3000' && ch <= '\u303f') || (ch >= '\uff00' && ch <= '\uffef') ? 2 : 1;

            if (curW + cw > maxWidth && cur.Length > 0)
            {
                if (lastBreak > 0)
                {
                    var text = cur.ToString();
                    outLines.Add(text[..(lastBreak + 1)].TrimEnd());
                    cur.Clear();
                    cur.Append(text[(lastBreak + 1)..].TrimStart()).Append(ch);
                }
                else
                {
                    outLines.Add(cur.ToString());
                    cur.Clear();
                    cur.Append(ch);
                }
                curW = Width(cur.ToString());
                lastBreak = -1;
            }
            else
            {
                cur.Append(ch);
                curW += cw;
            }

            if (ch is ' ' or '，' or '。' or '！' or '？' or '、' or '；' or '：' or ',' or '.' or '!' or '?' or ';' or ':' or '-')
                lastBreak = cur.Length - 1;
        }

        if (cur.Length > 0) outLines.Add(cur.ToString());
        return outLines;
    }

    public static string Sanitize(string s)
    {
        var t = Regex.Replace(s ?? "", @"[^\p{L}\p{N}_-]+", "_").Trim('_');
        return t.Length == 0 ? "und" : t;
    }

    public static void DeleteTree(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    private static void Try(Action a) { try { a(); } catch { } }
}
