using System.Text;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

public sealed record SubtitlePlan
{
    public SubtitleMode Mode { get; init; }
    public string? ExternalInputPath { get; init; }
    public bool ExternalUseAss { get; init; } = true;
    public int EmbeddedTrackIndex { get; init; }
    public bool IsBitmap { get; init; }
    public string ForceStyle { get; init; } = string.Empty;
    public string LanguageTag { get; init; } = "chi";
    public string? ExtractedPath { get; init; }
}

public static class SubtitleFilterBuilder
{
    public static (string? Vf, string? FilterComplex, string? VideoMap) Build(
        SubtitlePlan? plan, string inputFileName, string? scaleFilter)
    {
        var vFilters = new List<string>();

        if (plan is { Mode: SubtitleMode.EmbeddedBurn, IsBitmap: true })
        {
            // 位图字幕（PGS/DVD）自带画布尺寸与坐标，必须先在原始分辨率上 overlay 再统一缩放。
            // 若先缩放画面，字幕位图仍是原尺寸，会出现字幕偏大、错位或被裁切。
            var chain = new List<string> { $"[0:v][0:s:{plan.EmbeddedTrackIndex}]overlay" };
            if (!string.IsNullOrWhiteSpace(scaleFilter)) chain.Add(scaleFilter);
            chain.Add("format=yuv420p");
            return (null, string.Join(",", chain) + "[v]", "[v]");
        }

        if (!string.IsNullOrWhiteSpace(scaleFilter)) vFilters.Add(scaleFilter);

        if (plan is { Mode: SubtitleMode.ExternalBurn } && !string.IsNullOrWhiteSpace(plan.ExternalInputPath))
        {
            var fileName = Path.GetFileName(plan.ExternalInputPath);
            var filter = fileName.EndsWith(".srt", StringComparison.OrdinalIgnoreCase) ? "subtitles" : "ass";
            vFilters.Add($"{filter}=filename='{fileName}'");
        }
        else if (plan is { Mode: SubtitleMode.EmbeddedBurn, IsBitmap: false })
        {
            vFilters.Add($"subtitles=filename='{inputFileName}':si={plan.EmbeddedTrackIndex}:force_style='{plan.ForceStyle}'");
        }

        return (vFilters.Count > 0 ? string.Join(",", vFilters) : null, null, null);
    }
}

public sealed class SubtitleService
{
    private readonly FfmpegRunner _runner;

    public SubtitleService(FfmpegRunner runner) => _runner = runner;

    public static SubtitlePlan? ResolvePlan(
        JobItem job, SubtitleOptions options, string? externalPath, bool externalUseAss, string? extractedPath)
    {
        return options.Mode switch
        {
            SubtitleMode.None => null,
            SubtitleMode.EmbeddedBurn => new SubtitlePlan
            {
                Mode = SubtitleMode.EmbeddedBurn,
                EmbeddedTrackIndex = options.EmbeddedTrackIndex,
                IsBitmap = !(job.MediaInfo?.SubtitleTracks.ElementAtOrDefault(options.EmbeddedTrackIndex)?.IsText ?? true),
                ForceStyle = options.Style.ToForceStyleString(),
                LanguageTag = options.LanguageTag
            },
            SubtitleMode.ExternalBurn => new SubtitlePlan
            {
                Mode = SubtitleMode.ExternalBurn,
                ExternalInputPath = externalPath,
                ExternalUseAss = true,
                ForceStyle = options.Style.ToForceStyleString(),
                LanguageTag = options.LanguageTag
            },
            SubtitleMode.ExternalSoft => new SubtitlePlan
            {
                Mode = SubtitleMode.ExternalSoft,
                ExternalInputPath = externalPath,
                ExternalUseAss = externalUseAss,
                LanguageTag = options.LanguageTag
            },
            SubtitleMode.ExtractEmbedded => new SubtitlePlan
            {
                Mode = SubtitleMode.ExtractEmbedded,
                EmbeddedTrackIndex = options.EmbeddedTrackIndex,
                ExtractedPath = extractedPath
            },
            _ => null
        };
    }

    public static string ResolveEffectiveExternalPath(SubtitleOptions options)
    {
        // 阶段三翻译结果路径优先，否则使用用户选择的外挂字幕
        if (!string.IsNullOrWhiteSpace(options.TranslatedPath) && File.Exists(options.TranslatedPath))
            return options.TranslatedPath;
        return options.ExternalPath;
    }

    public static void ValidateEmbeddedTrack(JobItem job, SubtitleOptions options, bool requireText)
    {
        var tracks = job.MediaInfo?.SubtitleTracks ?? new List<SubtitleTrack>();
        if (tracks.Count == 0)
            throw new InvalidOperationException("该视频没有内嵌软字幕轨，无法执行内嵌字幕操作；如需添加字幕请选择「外挂字幕」");
        if (options.EmbeddedTrackIndex < 0 || options.EmbeddedTrackIndex >= tracks.Count)
            throw new InvalidOperationException($"所选内嵌字幕轨 #{options.EmbeddedTrackIndex + 1} 不存在（共有 {tracks.Count} 条）");
        if (requireText && !tracks[options.EmbeddedTrackIndex].IsText)
            throw new InvalidOperationException("所选字幕为位图字幕（PGS/DVD），无法提取为文本，可改用「内嵌字幕直压」；翻译需先 OCR");
    }

    public static string ResolveExtractPath(JobItem job, SubtitleOptions options, AppSettings settings)
    {
        var name = Path.GetFileNameWithoutExtension(job.FilePath);
        var lang = string.IsNullOrWhiteSpace(options.LanguageTag) ? "" : "_" + options.LanguageTag;
        var ext = options.ExtractFormat.Equals("ass", StringComparison.OrdinalIgnoreCase) ? ".ass" : ".srt";
        var dir = string.IsNullOrWhiteSpace(settings.OutputDirectory)
            ? Path.GetDirectoryName(job.FilePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : settings.OutputDirectory;
        Directory.CreateDirectory(dir);

        var candidate = Path.Combine(dir, $"{name}{lang}{ext}");
        if (!File.Exists(candidate)) return candidate;
        return settings.Collision switch
        {
            CollisionMode.Overwrite => candidate,
            CollisionMode.Skip => string.Empty,
            _ => FindFreeExtractName(dir, name + lang, ext)
        };
    }

    private static string FindFreeExtractName(string dir, string baseName, string ext)
    {
        for (var i = 1; i < 10000; i++)
        {
            var candidate = Path.Combine(dir, $"{baseName}_{i:D2}{ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{baseName}_{Guid.NewGuid():N}{ext}");
    }

    public async Task<string> PrepareExternalAsync(
        SubtitleOptions options, MediaInfo? mediaInfo, TempWorkspace ws, bool generateSrt,
        Action<string> log, CancellationToken ct)
    {
        var source = ResolveEffectiveExternalPath(options);
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
            throw new InvalidOperationException("未找到外挂字幕文件，请在任务字幕设置中选择 SRT / ASS / VTT 文件");

        var loaded = SubtitleParser.Load(source);
        log($"外挂字幕：{Path.GetFileName(source)} · 编码 {loaded.EncodingName} · {loaded.FormatName} · {loaded.Document.Cues.Count} 条");

        if (Math.Abs(options.OffsetSeconds) >= 0.001)
        {
            loaded.Document.Shift(options.OffsetSeconds);
            log($"字幕时间轴偏移 {options.OffsetSeconds:+0.###;-0.###}s → 有效 {loaded.Document.Cues.Count} 条");
        }

        var playResX = mediaInfo is { Width: > 0 } ? mediaInfo.Width : loaded.Document.PlayResX;
        var playResY = mediaInfo is { Height: > 0 } ? mediaInfo.Height : loaded.Document.PlayResY;
        loaded.Document.PlayResX = playResX;
        loaded.Document.PlayResY = playResY;

        // 按视频实际高度换算字号，让不同分辨率下的视觉大小一致（基准 1080p）
        var style = options.Style.Clone();
        style.FontSize = (int)Math.Round(style.FontSize * playResY / 1080.0);
        style.FontSize = Math.Max(8, style.FontSize);

        var utf8NoBom = new UTF8Encoding(false);
        var ass = loaded.Document.ToAss(style);
        await File.WriteAllTextAsync(ws.AssPath, ass, utf8NoBom, ct);
        if (generateSrt)
            await File.WriteAllTextAsync(ws.SrtPath, loaded.Document.ToSrt(), utf8NoBom, ct);

        return generateSrt ? ws.SrtPath : ws.AssPath;
    }

    public async Task<string?> ExtractEmbeddedAsync(
        SubtitleOptions options, TempWorkspace ws, string targetPath,
        Action<string> log, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(targetPath))
        {
            log("按冲突策略跳过已存在的字幕文件");
            return null;
        }
        var format = options.ExtractFormat.Equals("ass", StringComparison.OrdinalIgnoreCase) ? "ass" : "srt";
        var args = new List<string>
        {
            "-i", ws.InputPath,
            "-map", $"0:s:{options.EmbeddedTrackIndex}",
            "-c:s", format,
            targetPath
        };
        log($"提取内嵌字幕轨 #{options.EmbeddedTrackIndex + 1} → {format.ToUpperInvariant()}");
        var result = await _runner.RunAsync(args, 0, null, ct, ws.Path);
        if (!result.Success)
            throw new InvalidOperationException(MediaProbeService.ClassifyError(result.ErrorText, "提取内嵌字幕失败"));
        return targetPath;
    }

    public async Task<byte[]?> CapturePreviewAsync(
        string sourcePath, MediaInfo mediaInfo, SubtitleOptions options, double atSeconds,
        FfmpegRunner runner, CancellationToken ct)
    {
        using var ws = new TempWorkspace(sourcePath);
        SubtitlePlan? plan = null;
        if (options.Mode is SubtitleMode.ExternalBurn or SubtitleMode.ExternalSoft)
        {
            var svc = new SubtitleService(runner);
            var path = await svc.PrepareExternalAsync(options, mediaInfo, ws, false, _ => { }, ct);
            plan = ResolvePlan(new JobItem { MediaInfo = mediaInfo }, options, path, true, null);
            if (plan is not null) plan = plan with { Mode = SubtitleMode.ExternalBurn };
        }
        else if (options.Mode == SubtitleMode.EmbeddedBurn)
        {
            ValidateEmbeddedTrack(new JobItem { MediaInfo = mediaInfo }, options, false);
            plan = ResolvePlan(new JobItem { MediaInfo = mediaInfo }, options, null, true, null);
        }
        else if (options.Mode == SubtitleMode.ExtractEmbedded)
        {
            ValidateEmbeddedTrack(new JobItem { MediaInfo = mediaInfo }, options, true);
            var isAss = options.ExtractFormat.Equals("ass", StringComparison.OrdinalIgnoreCase);
            var format = isAss ? "ass" : "srt";
            var res = await runner.RunAsync(new[]
            {
                "-i", ws.InputPath, "-map", $"0:s:{options.EmbeddedTrackIndex}",
                "-c:s", format, isAss ? ws.AssPath : ws.SrtPath
            }, 0, null, ct, ws.Path);
            if (res.Success && File.Exists(isAss ? ws.AssPath : ws.SrtPath))
            {
                var loaded = SubtitleParser.Load(isAss ? ws.AssPath : ws.SrtPath);
                var style = options.Style.Clone();
                style.FontSize = Math.Max(8, (int)Math.Round(style.FontSize * mediaInfo.Height / 1080.0));
                loaded.Document.PlayResX = mediaInfo.Width;
                loaded.Document.PlayResY = mediaInfo.Height;
                await File.WriteAllTextAsync(ws.AssPath, loaded.Document.ToAss(style), new UTF8Encoding(false), ct);
                plan = new SubtitlePlan
                {
                    Mode = SubtitleMode.ExternalBurn,
                    ExternalInputPath = ws.AssPath,
                    ExternalUseAss = true
                };
            }
        }

        var seek = Math.Max(0, atSeconds);
        var args = new List<string> { "-ss", seek.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), "-i", ws.InputPath };
        var (vf, fc, map) = SubtitleFilterBuilder.Build(plan, ws.InputFileName, null);
        if (!string.IsNullOrEmpty(fc)) args.AddRange(new[] { "-filter_complex", fc });
        else if (!string.IsNullOrEmpty(vf)) args.AddRange(new[] { "-vf", vf });
        if (!string.IsNullOrEmpty(map)) { args.Add("-map"); args.Add(map); }
        args.AddRange(new[] { "-frames:v", "1", "-y", "preview.png" });

        var result = await runner.RunAsync(args, 0, null, ct, ws.Path);
        if (!result.Success || !File.Exists(ws.PreviewPath)) return null;
        return await File.ReadAllBytesAsync(ws.PreviewPath, ct);
    }
}
