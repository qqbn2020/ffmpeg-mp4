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

    public static List<string> GetEncoderCandidates(AppSettings settings)
    {
        var h265 = settings.OutputFormat is OutputFormat.Mp4H265 or OutputFormat.MkvH265;
        return GetEncoderCandidates(settings.Hardware, h265, settings.HardwareFallback);
    }

    public static List<string> BuildArguments(
        JobItem job, AppSettings settings, string outputPath, Action<string> log,
        string? encoderOverride = null, TempWorkspace? workspace = null, SubtitlePlan? plan = null)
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
            args.Add(outputPath);
            return args;
        }

        var candidates = GetEncoderCandidates(settings);
        var chosen = encoderOverride ?? candidates[0];

        var (vf, filterComplex, videoMap) = SubtitleFilterBuilder.Build(
            plan, workspace?.InputFileName ?? Path.GetFileName(job.FilePath), scale);

        // 走 filter_complex 时只能映射滤镜输出 [v]：若同时映射 0:v:0，输出会多出一条未烧录字幕的原始视频轨，
        // 播放器默认显示第一条，用户会以为字幕没压上。
        args.Add("-map");
        args.Add(string.IsNullOrEmpty(filterComplex) ? "0:v:0" : videoMap!);
        args.Add("-map");
        args.Add("0:a?");

        if (chosen == "libx264" || chosen == "libx265")
        {
            args.Add("-c:v"); args.Add(chosen);
            args.Add("-crf"); args.Add(crf.ToString());
            args.Add("-preset"); args.Add("medium");
        }
        else if (chosen.Contains("nvenc", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-c:v"); args.Add(chosen);
            args.Add("-preset"); args.Add("p4");
            args.Add("-rc"); args.Add("vbr");
            args.Add("-b:v"); args.Add("0");
            args.Add("-cq"); args.Add(crf.ToString());
        }
        else if (chosen.Contains("amf", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-c:v"); args.Add(chosen);
            args.Add("-quality"); args.Add("balanced");
            args.Add("-qp"); args.Add(crf.ToString());
        }

        if (!string.IsNullOrEmpty(filterComplex))
        {
            args.Add("-filter_complex"); args.Add(filterComplex);
        }
        else if (!string.IsNullOrEmpty(vf))
        {
            args.Add("-vf"); args.Add(vf);
        }

        args.Add("-c:a"); args.Add("aac");
        args.Add("-b:a"); args.Add("192k");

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

        args.Add(outputPath);
        return args;
    }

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
