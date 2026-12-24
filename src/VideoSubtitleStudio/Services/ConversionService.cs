using System.Globalization;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

public static class ConversionService
{
    private static readonly Dictionary<QualityPreset, int> CrfMap = new()
    {
        [QualityPreset.High] = 20,
        [QualityPreset.Balanced] = 23,
        [QualityPreset.Compact] = 26
    };

    /// <summary>MP4 容器可直接复制的音频编码（其余需要转 AAC）</summary>
    private static readonly HashSet<string> Mp4CopyableAudio = new(StringComparer.OrdinalIgnoreCase)
    {
        "aac", "mp3", "mp2", "ac3", "eac3", "alac", "opus"
    };

    /// <summary>语言代码归一化：两位码 / 三位码 / 常见中文写法统一到 ISO 639-2</summary>
    private static readonly Dictionary<string, string> LanguageAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zh"] = "chi", ["zho"] = "chi", ["chi"] = "chi", ["cn"] = "chi", ["中文"] = "chi", ["汉语"] = "chi",
        ["chs"] = "chi", ["cht"] = "chi", ["cmn"] = "chi",
        ["yue"] = "yue", ["粤语"] = "yue", ["cantonese"] = "yue",
        ["en"] = "eng", ["eng"] = "eng", ["english"] = "eng", ["英文"] = "eng",
        ["ja"] = "jpn", ["jp"] = "jpn", ["jpn"] = "jpn", ["日语"] = "jpn",
        ["ko"] = "kor", ["kr"] = "kor", ["kor"] = "kor", ["韩语"] = "kor",
        ["fr"] = "fre", ["fre"] = "fre", ["fra"] = "fre", ["de"] = "ger", ["ger"] = "ger", ["deu"] = "ger",
        ["es"] = "spa", ["spa"] = "spa", ["ru"] = "rus", ["rus"] = "rus", ["th"] = "tha", ["tha"] = "tha"
    };

    public static string ResolveOutputPath(JobItem job, AppSettings settings)
    {
        var name = Path.GetFileNameWithoutExtension(job.FilePath);
        var template = string.IsNullOrWhiteSpace(settings.FileNameTemplate) ? "{name}" : settings.FileNameTemplate;
        var baseName = template.Replace("{name}", name, StringComparison.OrdinalIgnoreCase);
        var ext = settings.OutputFormat == OutputFormat.Remux
            ? Path.GetExtension(job.FilePath)
            : settings.OutputFormat is OutputFormat.MkvH264 or OutputFormat.MkvH265 ? ".mkv" : ".mp4";

        var dir = string.IsNullOrWhiteSpace(settings.OutputDirectory)
            ? Path.GetDirectoryName(job.FilePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : settings.OutputDirectory;
        Directory.CreateDirectory(dir);

        var candidate = Path.Combine(dir, baseName + ext);
        if (string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(job.FilePath), StringComparison.OrdinalIgnoreCase))
            candidate = Path.Combine(dir, baseName + "_converted" + ext);

        if (!File.Exists(candidate)) return candidate;

        return settings.Collision switch
        {
            CollisionMode.Overwrite => candidate,
            CollisionMode.Skip => string.Empty,
            _ => FindFreeName(dir, baseName, ext)
        };
    }

    private static string FindFreeName(string dir, string baseName, string ext)
    {
        for (var i = 1; i < 10000; i++)
        {
            var candidate = Path.Combine(dir, $"{baseName}_{i:D2}{ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{baseName}_{Guid.NewGuid():N}{ext}");
    }

    /// <summary>裁剪后实际要处理/输出的时长（秒）；未裁剪时等于原时长。</summary>
    public static double EffectiveDuration(JobItem job, AppSettings settings)
    {
        var total = job.MediaInfo?.DurationSeconds ?? 0;
        if (total <= 0) return 0;
        var start = Math.Max(0, settings.TrimStartSeconds);
        var end = settings.TrimEndSeconds > 0 ? Math.Min(settings.TrimEndSeconds, total) : total;
        var span = end - start;
        return span > 0.5 ? span : total;
    }

    public static List<string> GetEncoderCandidates(AppSettings settings)
    {
        var h265 = settings.OutputFormat is OutputFormat.Mp4H265 or OutputFormat.MkvH265;
        // 目标体积走两遍编码，只有软件编码器支持
        if (settings.QualityMode == QualityMode.TargetSize)
            return new List<string> { h265 ? "libx265" : "libx264" };
        return GetEncoderCandidates(settings.Hardware, h265, settings.HardwareFallback);
    }

    /// <summary>按目标体积反推视频码率（kbps）；无法计算时返回 0。</summary>
    public static int ComputeVideoBitrateKbps(AppSettings settings, JobItem job)
    {
        if (settings.QualityMode != QualityMode.TargetSize) return 0;
        var duration = EffectiveDuration(job, settings);
        if (duration <= 1) return 0;

        var totalKbps = settings.TargetSizeMb * 1024.0 * 8 / duration;
        var audioKbps = EstimateAudioKbps(settings, job) + 16; // 预留封装开销
        var videoKbps = totalKbps - audioKbps;
        return (int)Math.Clamp(videoKbps, 150, 60000);
    }

    private static int EstimateAudioKbps(AppSettings settings, JobItem job)
    {
        var tracks = SelectAudioTracks(settings, job, out _);
        if (tracks.Count == 0) return 192;
        var sum = 0;
        foreach (var t in tracks)
            sum += settings.AudioMode == AudioMode.Copy && t.BitRate > 0
                ? (int)(t.BitRate / 1000)
                : Math.Clamp(settings.AudioBitrateKbps, 64, 512);
        return Math.Max(sum, 96);
    }

    public static List<string> BuildArguments(
        JobItem job, AppSettings settings, string outputPath, Action<string> log,
        string? encoderOverride = null, TempWorkspace? workspace = null, SubtitlePlan? plan = null,
        int pass = 0, string? passLogPath = null,
        double? sampleStartSeconds = null, double? sampleDurationSeconds = null)
    {
        var input = workspace?.InputPath ?? job.FilePath;
        var args = new List<string> { "-i", input };
        var crf = CrfMap[settings.Quality];
        var isRemux = settings.OutputFormat == OutputFormat.Remux;
        var isMkv = settings.OutputFormat is OutputFormat.MkvH264 or OutputFormat.MkvH265;
        var outputExt = Path.GetExtension(outputPath);
        var isMp4 = !isMkv && (settings.OutputFormat is OutputFormat.Mp4H264 or OutputFormat.Mp4H265 ||
                     (isRemux && (outputExt.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                                  outputExt.Equals(".mov", StringComparison.OrdinalIgnoreCase))));
        var burnIn = plan is { Mode: SubtitleMode.EmbeddedBurn or SubtitleMode.ExternalBurn };
        var softMux = plan is { Mode: SubtitleMode.ExternalSoft } && !string.IsNullOrWhiteSpace(plan.ExternalInputPath);

        if (softMux)
        {
            args.Add("-i");
            args.Add(plan!.ExternalInputPath!);
        }

        if (isRemux && !softMux)
        {
            args.Add("-map");
            args.Add("0");
            args.Add("-c");
            args.Add("copy");
            AddMetadataArgs(args, settings);
            AddTrimArgs(args, settings);
            args.Add(outputPath);
            return args;
        }

        var scale = settings.Resolution switch
        {
            ResolutionMode.P1080 => "scale=-2:1080",
            ResolutionMode.P720 => "scale=-2:720",
            ResolutionMode.P480 => "scale=-2:480",
            _ => string.Empty
        };

        if (isRemux)
        {
            // 软封装外挂字幕到原容器：视频/音频无损复制，字幕按需转码
            args.Add("-map"); args.Add("0:v:0");
            args.Add("-map"); args.Add("0:a?");
            args.Add("-map"); args.Add("1:0");
            args.Add("-c"); args.Add("copy");
            args.Add("-c:s"); args.Add(isMp4 ? "mov_text" : "ass");
            AddSubtitleMetadata(args, plan);
            AddMetadataArgs(args, settings);
            AddTrimArgs(args, settings);
            args.Add(outputPath);
            return args;
        }

        var candidates = GetEncoderCandidates(settings);
        var chosen = encoderOverride ?? candidates[0];
        var audioKbps = ComputeVideoBitrateKbps(settings, job);

        var (vf, filterComplex, videoMap) = SubtitleFilterBuilder.Build(
            plan, workspace?.InputFileName ?? Path.GetFileName(job.FilePath), scale);

        // 两遍编码的第一遍：只统计码率，不烧字幕、不编音频
        if (pass == 1)
        {
            args.Add("-map"); args.Add("0:v:0");
            AddVideoCodecArgs(args, chosen, settings, crf, audioKbps);
            if (!string.IsNullOrEmpty(vf))
            {
                args.Add("-vf"); args.Add(vf);
            }
            args.Add("-an");
            args.Add("-sn");
            args.Add("-pass"); args.Add("1");
            args.Add("-passlogfile"); args.Add(passLogPath ?? "vss-pass");
            args.Add("-f"); args.Add("null");
            args.Add("NUL");
            return args;
        }

        // 走 filter_complex 时只能映射滤镜输出 [v]：若同时映射 0:v:0，输出会多出一条未烧录字幕的原始视频轨，
        // 播放器默认显示第一条，用户会以为字幕没压上。
        args.Add("-map");
        args.Add(string.IsNullOrEmpty(filterComplex) ? "0:v:0" : videoMap!);

        AddAudioArgs(args, settings, job, isMp4, log);
        AddVideoCodecArgs(args, chosen, settings, crf, audioKbps);

        if (pass == 2)
        {
            args.Add("-pass"); args.Add("2");
            args.Add("-passlogfile"); args.Add(passLogPath ?? "vss-pass");
        }

        if (!string.IsNullOrEmpty(filterComplex))
        {
            args.Add("-filter_complex"); args.Add(filterComplex);
        }
        else if (!string.IsNullOrEmpty(vf))
        {
            args.Add("-vf"); args.Add(vf);
        }

        var subtitleTracks = job.MediaInfo?.SubtitleTracks ?? new List<SubtitleTrack>();
        if (burnIn)
        {
            // 已烧录进画面，不再额外保留软字幕轨
            args.Add("-sn");
        }
        else if (softMux)
        {
            args.Add("-map"); args.Add("1:0");
            args.Add("-c:s"); args.Add(isMp4 ? "mov_text" : "ass");
            AddSubtitleMetadata(args, plan);
        }
        else if (isMkv)
        {
            args.Add("-map"); args.Add("0:s?");
            args.Add("-c:s"); args.Add("copy");
        }
        else if (subtitleTracks.Any(t => !t.IsText))
        {
            args.Add("-sn");
            log("源含位图字幕（PGS/DVD），MP4 不支持，已跳过字幕轨；如需保留请选 MKV 输出");
        }
        else
        {
            args.Add("-map"); args.Add("0:s?");
            args.Add("-c:s"); args.Add("mov_text");
        }

        AddMetadataArgs(args, settings);
        AddTrimArgs(args, settings, sampleStartSeconds, sampleDurationSeconds);
        args.Add(outputPath);
        return args;
    }

    private static void AddVideoCodecArgs(List<string> args, string encoder, AppSettings settings, int crf, int targetKbps)
    {
        args.Add("-c:v"); args.Add(encoder);
        if (targetKbps > 0)
        {
            args.Add("-b:v"); args.Add($"{targetKbps}k");
            args.Add("-maxrate"); args.Add($"{targetKbps * 5 / 4}k");
            args.Add("-bufsize"); args.Add($"{targetKbps * 2}k");
        }

        if (encoder is "libx264" or "libx265")
        {
            if (targetKbps == 0)
            {
                args.Add("-crf"); args.Add(crf.ToString(CultureInfo.InvariantCulture));
            }
            args.Add("-preset"); args.Add(settings.Preset switch
            {
                EncoderPreset.VeryFast => "veryfast",
                EncoderPreset.Fast => "fast",
                EncoderPreset.Slow => "slow",
                _ => "medium"
            });
        }
        else if (encoder.Contains("nvenc", StringComparison.OrdinalIgnoreCase))
        {
            if (targetKbps == 0)
            {
                args.Add("-rc"); args.Add("vbr");
                args.Add("-b:v"); args.Add("0");
                args.Add("-cq"); args.Add(crf.ToString(CultureInfo.InvariantCulture));
            }
            args.Add("-preset"); args.Add(settings.Preset switch
            {
                EncoderPreset.VeryFast => "p1",
                EncoderPreset.Fast => "p3",
                EncoderPreset.Slow => "p6",
                _ => "p4"
            });
        }
        else if (encoder.Contains("amf", StringComparison.OrdinalIgnoreCase))
        {
            if (targetKbps == 0)
            {
                args.Add("-qp"); args.Add(crf.ToString(CultureInfo.InvariantCulture));
            }
            args.Add("-quality"); args.Add(settings.Preset switch
            {
                EncoderPreset.VeryFast or EncoderPreset.Fast => "speed",
                EncoderPreset.Slow => "quality",
                _ => "balanced"
            });
        }
    }

    private static void AddAudioArgs(List<string> args, AppSettings settings, JobItem job, bool isMp4, Action<string> log)
    {
        var all = job.MediaInfo?.AudioTracks ?? new List<AudioTrack>();
        var selected = SelectAudioTracks(settings, job, out var filterMissed);

        if (all.Count == 0)
        {
            args.Add("-map"); args.Add("0:a?");
        }
        else
        {
            if (filterMissed)
                log($"未找到「{settings.AudioLanguages}」音轨，已改用默认音轨 {selected.FirstOrDefault()?.Summary ?? "(无)"}");
            foreach (var track in selected)
            {
                args.Add("-map");
                args.Add($"0:{track.Index}");
            }
        }

        var effective = selected.Count > 0 ? selected : all;
        var canCopy = effective.Count > 0 &&
                      effective.All(t => !isMp4 || Mp4CopyableAudio.Contains(t.Codec));

        if (settings.AudioMode == AudioMode.Copy && canCopy)
        {
            args.Add("-c:a"); args.Add("copy");
            return;
        }

        if (settings.AudioMode == AudioMode.Copy && effective.Count > 0)
            log($"音轨编码 {string.Join("/", effective.Select(t => t.Codec).Distinct())} 无法直接封装进 {(isMp4 ? "MP4" : "MKV")}，已转为 AAC");

        args.Add("-c:a"); args.Add("aac");
        args.Add("-b:a"); args.Add($"{Math.Clamp(settings.AudioBitrateKbps, 64, 512)}k");
    }

    /// <summary>按语言过滤音轨；没有匹配时退回默认音轨（再退回第一条），filterMissed 标记是否发生过回退。</summary>
    private static List<AudioTrack> SelectAudioTracks(AppSettings settings, JobItem job, out bool filterMissed)
    {
        filterMissed = false;
        var all = job.MediaInfo?.AudioTracks ?? new List<AudioTrack>();
        if (all.Count == 0) return all;

        var wanted = NormalizeLanguages(settings.AudioLanguages);
        if (wanted.Count == 0) return all;

        var matched = all.Where(t => MatchesLanguage(t, wanted)).ToList();
        if (matched.Count > 0) return matched;

        filterMissed = true;
        var fallback = all.Where(t => t.IsDefault).ToList();
        return fallback.Count > 0 ? fallback : new List<AudioTrack> { all[0] };
    }

    private static bool MatchesLanguage(AudioTrack track, HashSet<string> wanted)
    {
        if (!string.IsNullOrWhiteSpace(track.Language))
        {
            var lang = NormalizeLanguage(track.Language);
            if (wanted.Contains(lang)) return true;
            if (wanted.Contains(track.Language.Trim().ToLowerInvariant())) return true;
        }

        if (!string.IsNullOrWhiteSpace(track.Title))
            return wanted.Any(w => track.Title.Contains(w, StringComparison.OrdinalIgnoreCase));
        return false;
    }

    private static string NormalizeLanguage(string code) =>
        LanguageAliases.TryGetValue(code.Trim(), out var mapped) ? mapped : code.Trim().ToLowerInvariant();

    private static HashSet<string> NormalizeLanguages(string raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return set;
        foreach (var part in raw.Split(new[] { ',', '，', ';', ' ', '|' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = part.Trim();
            if (token.Length == 0) continue;
            set.Add(NormalizeLanguage(token));
            set.Add(token.ToLowerInvariant());
        }
        return set;
    }

    private static void AddMetadataArgs(List<string> args, AppSettings settings)
    {
        if (!settings.KeepMetadata) return;
        args.Add("-map_metadata"); args.Add("0");
        args.Add("-map_chapters"); args.Add("0");
    }

    private static void AddTrimArgs(List<string> args, AppSettings settings, double? sampleStart = null, double? sampleDuration = null)
    {
        // 画质对比取样本时用显式区间覆盖任务里的裁剪设置
        if (sampleStart.HasValue || sampleDuration.HasValue)
        {
            var s = Math.Max(0, sampleStart ?? 0);
            if (s > 0) { args.Add("-ss"); args.Add(FormatSeconds(s)); }
            if (sampleDuration is > 0) { args.Add("-t"); args.Add(FormatSeconds(sampleDuration.Value)); }
            return;
        }

        var start = Math.Max(0, settings.TrimStartSeconds);
        var end = settings.TrimEndSeconds;
        if (start > 0)
        {
            args.Add("-ss"); args.Add(FormatSeconds(start));
        }
        if (end > start)
        {
            args.Add("-t"); args.Add(FormatSeconds(end - start));
        }
    }

    private static string FormatSeconds(double seconds) =>
        seconds.ToString("0.###", CultureInfo.InvariantCulture);

    private static void AddSubtitleMetadata(List<string> args, SubtitlePlan? plan)
    {
        var lang = string.IsNullOrWhiteSpace(plan?.LanguageTag) ? "chi" : plan!.LanguageTag;
        args.Add("-metadata:s:s:0"); args.Add("language=" + lang);
        args.Add("-disposition:s:s:0"); args.Add("default");
    }

    private static List<string> GetEncoderCandidates(HardwareMode mode, bool h265, bool fallback)
    {
        var sw = h265 ? "libx265" : "libx264";
        var nvenc = h265 ? "hevc_nvenc" : "h264_nvenc";
        var amf = h265 ? "hevc_amf" : "h264_amf";

        return mode switch
        {
            HardwareMode.Software => new() { sw },
            HardwareMode.Nvenc => fallback ? new() { nvenc, sw } : new() { nvenc },
            HardwareMode.Amf => fallback ? new() { amf, sw } : new() { amf },
            _ => new() { nvenc, amf, sw }
        };
    }
}

