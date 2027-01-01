using System.Globalization;
using System.Text.RegularExpressions;
using SubtitleStudio.Models;

namespace SubtitleStudio.Services;

public readonly record struct EncodeProgress(double Ratio, double Fps, string Speed);

/// <summary>把 lambda 适配成 IProgress&lt;T&gt;。</summary>
internal sealed class ProgressAction<T>(Action<T> act) : IProgress<T>
{
    public void Report(T value) => act(value);
}

/// <summary>按单条任务的参数拼 ffmpeg 命令、跑两遍编码、解析实时进度。</summary>
public sealed class EncodeService
{
    private readonly ToolPaths _tools;

    public EncodeService(ToolPaths tools) => _tools = tools;

    public string BuildOutputPath(JobItem job, AppSettings cfg)
    {
        var ext = string.IsNullOrWhiteSpace(job.TargetFormat) ? "mp4" : job.TargetFormat.Trim().TrimStart('.').ToLowerInvariant();

        string dir;
        if (!string.IsNullOrWhiteSpace(job.OutputOverride))
        {
            dir = job.OutputOverride;
        }
        else if (!string.IsNullOrWhiteSpace(cfg.OutputDir))
        {
            dir = cfg.OutputDir;
            var rel = job.RelDir;
            if (cfg.IncludeSubDirs && rel.Length > 0) dir = Path.Combine(dir, rel);
        }
        else
        {
            dir = job.SourceDir;
        }

        var name = Path.GetFileNameWithoutExtension(job.FileName) + "." + ext;
        var full = Path.Combine(dir, name);

        // 输出与源文件同路径同后缀时，避免自我覆盖
        if (string.Equals(Path.GetFullPath(full), Path.GetFullPath(job.FilePath), StringComparison.OrdinalIgnoreCase))
            full = Path.Combine(job.SourceDir, "已转换", name);

        return full;
    }

    public async Task<int> RunAsync(JobItem job, MediaInfo media, string? srtFile, string output,
        IProgress<EncodeProgress>? progress, CancellationToken ct)
    {
        if (!_tools.HasFfmpeg) throw new InvalidOperationException("未找到 ffmpeg.exe");

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);

        var baseArgs = BuildCommon(job, media, srtFile, out var videoArgs, out var audioArgs, out var muxArgs);
        double encodeDuration = EffectiveDuration(job, media.DurationSec);
        int targetK = TargetBitrate(job, encodeDuration);
        var progressParser = new EncodeProgressParser(encodeDuration, progress);

        // ---------- 两遍编码（限体积） ----------
        if (targetK > 0 && job.TwoPassEnabled && job.VideoCodec != "copy")
        {
            var passLog = Path.Combine(Path.GetTempPath(), "vss-pass-" + Guid.NewGuid().ToString("N")[..8]);
            Logger.Info($"目标体积 {job.TargetSize} MB，启用两遍编码（视频码率 {targetK} kbps）");

            var pass1 = new List<string>(baseArgs);
            pass1.AddRange(WithoutCrf(videoArgs));
            pass1.AddRange(new[] { "-b:v", targetK + "k", "-pass", "1", "-passlogfile", passLog });
            pass1.AddRange(new[] { "-an", "-f", "null", "NUL" });

            Logger.Cmd("ffmpeg pass1 " + Redact(pass1));
            var c1 = await ProcessEx.StreamAsync(_tools.Ffmpeg, pass1, _ => { }, ct).ConfigureAwait(false);
            if (c1 != 0) { CleanPass(passLog); Logger.Err("第一遍编码失败"); return c1; }

            var pass2 = new List<string>(baseArgs);
            pass2.AddRange(WithoutCrf(videoArgs));
            pass2.AddRange(new[] { "-b:v", targetK + "k", "-pass", "2", "-passlogfile", passLog });
            pass2.AddRange(audioArgs);
            pass2.AddRange(muxArgs);
            pass2.Add(output);

            Logger.Cmd("ffmpeg pass2 " + Redact(pass2));
            var c2 = await ProcessEx.StreamAsync(_tools.Ffmpeg, pass2, progressParser.Parse, ct).ConfigureAwait(false);
            CleanPass(passLog);
            return c2;
        }

        // ---------- 单遍 ----------
        var args = new List<string>(baseArgs);
        args.AddRange(videoArgs);
        args.AddRange(audioArgs);
        args.AddRange(muxArgs);
        args.Add(output);

        Logger.Cmd("ffmpeg " + Redact(args));
        return await ProcessEx.StreamAsync(_tools.Ffmpeg, args, progressParser.Parse, ct).ConfigureAwait(false);
    }

    /// <summary>公共段：日志、裁剪、输入、映射。</summary>
    private List<string> BuildCommon(JobItem job, MediaInfo media, string? srtFile,
        out List<string> videoArgs, out List<string> audioArgs, out List<string> muxArgs)
    {
        var head = new List<string> { "-y", "-hide_banner", "-loglevel", "info", "-nostdin", "-progress", "pipe:1" };

        if (!string.IsNullOrWhiteSpace(job.ClipStart)) { head.Add("-ss"); head.Add(job.ClipStart.Trim()); }
        if (!string.IsNullOrWhiteSpace(job.ClipDuration)) { head.Add("-t"); head.Add(job.ClipDuration.Trim()); }

        head.Add("-i");
        head.Add(job.FilePath);

        int vIdx = job.VideoTrackIndex >= 0 ? job.VideoTrackIndex : media.VideoIndex;
        head.Add("-map");
        head.Add("0:" + vIdx);

        if (job.AudioTrackIndex >= 0)
        {
            head.Add("-map");
            head.Add("0:" + job.AudioTrackIndex);
        }
        else if (media.Audios.Count > 0)
        {
            // 一旦显式 -map 了视频，ffmpeg 就不再自动挑选音频。
            // 所以单音轨也必须显式映射，否则输出会只剩画面。
            head.Add("-map");
            head.Add("0:a:0");
        }

        // ---------- 视频 ----------
        videoArgs = new List<string>();
        bool burn = !string.IsNullOrEmpty(srtFile) && job.BurnSubtitle;
        bool copyV = job.VideoCodec == "copy" && !burn;

        if (copyV)
        {
            videoArgs.AddRange(new[] { "-c:v", "copy" });
        }
        else
        {
            var codec = job.VideoCodec == "copy" ? "libx264" : job.VideoCodec;
            videoArgs.AddRange(new[] { "-c:v", codec });

            bool nvenc = codec.Contains("nvenc");
            videoArgs.AddRange(new[] { "-preset", nvenc ? (MapNvPreset(job.Preset)) : job.Preset });

            if (job.VideoCodec != "copy")
                videoArgs.AddRange(new[] { "-crf", job.Crf.ToString(CultureInfo.InvariantCulture) });

            if (codec == "libx265" || codec == "hevc_nvenc") videoArgs.AddRange(new[] { "-tag:v", "hvc1" });
            if (job.Threads > 0) videoArgs.AddRange(new[] { "-threads", job.Threads.ToString() });
        }

        if (!copyV)
        {
            var vf = BuildVideoFilter(job, burn, srtFile);
            if (vf.Length > 0) videoArgs.AddRange(new[] { "-vf", vf });
        }
        else if (job.EffResolution().W > 0)
        {
            Logger.Warn("视频编码为复制：已自动忽略分辨率限制和像素格式滤镜（流复制不能与滤镜同时使用）");
        }

        // ---------- 音频 ----------
        audioArgs = new List<string>();
        switch (job.AudioMode.ToLowerInvariant())
        {
            case "copy":
                audioArgs.AddRange(new[] { "-c:a", "copy" });
                break;
            case "none":
                audioArgs.AddRange(new[] { "-an" });
                break;
            case "mp3":
                audioArgs.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", job.AudioBitrateK + "k" });
                break;
            case "ac3":
                audioArgs.AddRange(new[] { "-c:a", "ac3", "-b:a", job.AudioBitrateK + "k" });
                break;
            default:
                audioArgs.AddRange(new[] { "-c:a", "aac", "-b:a", job.AudioBitrateK + "k", "-ar", "48000" });
                break;
        }

        // ---------- 容器 ----------
        muxArgs = new List<string>();
        var ext = BuildExt(job).ToLowerInvariant();
        if ((ext == ".mp4" || ext == ".m4v" || ext == ".mov") && job.FaststartEnabled)
            muxArgs.AddRange(new[] { "-movflags", "+faststart" });
        muxArgs.AddRange(new[] { "-map_metadata", job.KeepMetadata ? "0" : "-1" });
        muxArgs.AddRange(new[] { "-map_chapters", job.KeepChapters ? "0" : "-1" });

        foreach (var a in SplitExtra(job.ExtraArgs)) muxArgs.Add(a);

        return head;
    }

    private static string BuildExt(JobItem job) => "." + (string.IsNullOrWhiteSpace(job.TargetFormat) ? "mp4" : job.TargetFormat.Trim().TrimStart('.'));

    private string BuildVideoFilter(JobItem job, bool burn, string? srtFile)
    {
        var parts = new List<string>();

        var (w, h) = job.EffResolution();
        if (w > 0 && h > 0)
        {
            parts.Add($"scale='min({w},iw)':'min({h},ih)':force_original_aspect_ratio=decrease:flags=lanczos");
            parts.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2");
        }

        parts.Add("format=yuv420p");

        if (burn && srtFile != null)
        {
            var p = srtFile.Replace('\\', '/');
            var esc = p.Replace("\\", "\\\\").Replace("'", "\\'").Replace(":", "\\:")
                        .Replace(" ", "\\ ").Replace(",", "\\,").Replace("[", "\\[").Replace("]", "\\]");
            parts.Add($"ass='{esc}'");
        }

        return string.Join(",", parts);
    }

    private static int FirstStreamIndex(string file, MediaInfo media, string kind) => media.VideoIndex;

    /// <summary>两遍编码用码率控制，需要把单遍的 -crf 连同取值一起去掉。</summary>
    private static List<string> WithoutCrf(List<string> videoArgs)
    {
        var list = new List<string>();
        for (int i = 0; i < videoArgs.Count; i++)
        {
            if (videoArgs[i] == "-crf") { i++; continue; }
            list.Add(videoArgs[i]);
        }
        return list;
    }

    private static string MapNvPreset(string preset) => preset switch
    {
        "ultrafast" or "superfast" or "veryfast" => "p1",
        "faster" or "fast" => "p2",
        "medium" => "p4",
        "slow" or "slower" => "p5",
        "veryslow" or "placebo" => "p6",
        _ => "p4",
    };

    private static double EffectiveDuration(JobItem job, double fallback)
    {
        if (TimeSpan.TryParse(job.ClipDuration, CultureInfo.InvariantCulture, out var ts) && ts.TotalSeconds > 0)
            return ts.TotalSeconds;
        if (double.TryParse(job.ClipDuration, NumberStyles.Float, CultureInfo.InvariantCulture, out var sec) && sec > 0)
            return sec;
        return fallback;
    }

    private static int TargetBitrate(JobItem job, double sec)
    {
        if (!int.TryParse(job.TargetSize?.Trim(), out var mb) || mb <= 0) return 0;
        if (sec <= 0) return 0;
        double totalKbps = mb * 8.0 * 1024.0 * 1024.0 / sec / 1000.0;
        int audioK = job.AudioMode == "none" ? 0 : job.AudioBitrateK;
        return (int)Math.Max(150, totalKbps - audioK);
    }

    /// <summary>每个 ffmpeg 进程独立持有速度状态，避免并发任务互相串速度/进度。</summary>
    private sealed class EncodeProgressParser
    {
        private readonly double _durationSec;
        private readonly IProgress<EncodeProgress>? _progress;
        private string _lastSpeed = "";

        public EncodeProgressParser(double durationSec, IProgress<EncodeProgress>? progress)
        {
            _durationSec = durationSec;
            _progress = progress;
        }

        public void Parse(string line)
        {
            if (line.StartsWith("out_time=", StringComparison.Ordinal))
            {
                var v = line["out_time=".Length..].Trim();
                if (TrySec(v, out var sec) && _durationSec > 0)
                {
                    var ratio = Math.Clamp(sec / _durationSec, 0, 1);
                    _progress?.Report(new EncodeProgress(ratio, 0, _lastSpeed));
                }
                return;
            }
            if (line.StartsWith("speed=", StringComparison.Ordinal))
            {
                _lastSpeed = line["speed=".Length..].Trim();
                return;
            }
            if (line.StartsWith("frame=", StringComparison.Ordinal) || line.StartsWith("bitrate=", StringComparison.Ordinal)) return;

            if (line.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Conversion failed", StringComparison.OrdinalIgnoreCase))
                Logger.Warn("ffmpeg: " + line.Trim());
        }
    }

    private static bool TrySec(string hhmmss, out double sec)
    {
        sec = 0;
        var m = Regex.Match(hhmmss, @"^(\d+):(\d{2}):(\d{2})\.(\d+)$");
        if (!m.Success) return false;
        sec = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60
              + int.Parse(m.Groups[3].Value) + int.Parse(m.Groups[4].Value) / Math.Pow(10, m.Groups[4].Value.Length);
        return true;
    }

    /// <summary>
    /// 额外参数按命令行规则切分，支持单/双引号以及 title="a b" 这种粘连写法。
    /// ProcessStartInfo.ArgumentList 会负责最终转义，这里不能保留引号或把值拆成两个参数。
    /// </summary>
    public static List<string> SplitExtra(string s)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(s)) return list;

        var cur = new System.Text.StringBuilder();
        char quote = '\0';
        bool started = false;
        foreach (var ch in s)
        {
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                else cur.Append(ch);
                started = true;
                continue;
            }
            if (ch is '"' or '\'')
            {
                quote = ch;
                started = true;
            }
            else if (char.IsWhiteSpace(ch))
            {
                if (started)
                {
                    list.Add(cur.ToString());
                    cur.Clear();
                    started = false;
                }
            }
            else
            {
                cur.Append(ch);
                started = true;
            }
        }
        if (started) list.Add(cur.ToString());
        return list;
    }

    private static string Redact(List<string> args) => string.Join(' ', args.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));

    private static void CleanPass(string log)
    {
        try
        {
            foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(log) + "*")) File.Delete(f);
        }
        catch { }
    }
}
