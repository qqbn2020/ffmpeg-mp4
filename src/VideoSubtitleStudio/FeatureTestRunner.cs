using System.Diagnostics;
using System.Text;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.Services;

namespace VideoSubtitleStudio;

/// <summary>
/// A 组增强验收（--selftest6）：音轨选择/复制、元数据与章节、编码 preset、片段裁剪、目标体积两遍编码。
/// 结果写入 %TEMP%\vss-selftest6-result.txt。
/// </summary>
public static class FeatureTestRunner
{
    private static readonly string ReportPath = Path.Combine(Path.GetTempPath(), "vss-selftest6-result.txt");

    public static async Task RunAsync()
    {
        var report = new StringBuilder();
        var ok = false;
        try
        {
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            var temp = Path.Combine(Path.GetTempPath(), "vss-st6-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);

            // 素材：5 秒画面 + 两条音轨（chi / eng）
            var source = Path.Combine(temp, "multi.mkv");
            await RunFfmpegAsync(paths.FfmpegPath,
                "-hide_banner -loglevel error -y " +
                "-f lavfi -i testsrc=duration=5:size=640x360:rate=25 " +
                "-f lavfi -i sine=frequency=440:duration=5 " +
                "-f lavfi -i sine=frequency=880:duration=5 " +
                "-map 0:v:0 -map 1:a:0 -map 2:a:0 " +
                "-c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac " +
                "-metadata:s:a:0 language=chi -metadata:s:a:1 language=eng",
                source, temp);

            var probe = new MediaProbeService(paths.FfprobePath);
            var info = await probe.ProbeAsync(source, CancellationToken.None);
            report.AppendLine($"SOURCE audio_tracks={info.AudioTracks.Count} langs={string.Join(",", info.AudioTracks.Select(t => t.Language))}");
            if (info.AudioTracks.Count != 2)
                throw new InvalidOperationException("探测未返回两条音轨");

            // --- 1. 参数层断言：语言过滤 / 复制音轨 / 元数据章节 / 裁剪 / preset ---
            var job = new JobItem { FilePath = source, MediaInfo = info };
            var argSettings = new AppSettings
            {
                OutputFormat = OutputFormat.MkvH264,
                Hardware = HardwareMode.Software,
                AudioMode = AudioMode.Copy,
                AudioLanguages = "chi",
                KeepMetadata = true,
                TrimStartSeconds = 1,
                TrimEndSeconds = 3,
                Preset = EncoderPreset.Slow,
                QualityMode = QualityMode.Crf
            };
            var args = ConversionService.BuildArguments(job, argSettings, Path.Combine(outDir, "x.mkv"), _ => { });
            var line = string.Join(" ", args);
            report.AppendLine("ARGS " + line);
            var chiIndex = info.AudioTracks.First(t => t.Language.Equals("chi", StringComparison.OrdinalIgnoreCase)).Index;
            var engIndex = info.AudioTracks.First(t => t.Language.StartsWith("eng", StringComparison.OrdinalIgnoreCase)).Index;
            if (!args.Contains($"0:{chiIndex}") || args.Contains($"0:{engIndex}"))
                throw new InvalidOperationException("按语言筛选音轨未生效");
            if (!line.Contains("-c:a copy"))
                throw new InvalidOperationException("音频复制模式未生成 -c:a copy");
            if (!line.Contains("-map_metadata 0") || !line.Contains("-map_chapters 0"))
                throw new InvalidOperationException("未保留元数据/章节");
            if (!line.Contains("-ss 1") || !line.Contains("-t 2"))
                throw new InvalidOperationException("裁剪参数不正确");
            if (!line.Contains("-preset slow"))
                throw new InvalidOperationException("软件编码 preset 未生效");

            // NVENC preset 映射
            var nvArgs = ConversionService.BuildArguments(job, argSettings, Path.Combine(outDir, "y.mkv"), _ => { },
                encoderOverride: "h264_nvenc");
            if (!string.Join(" ", nvArgs).Contains("-preset p6"))
                throw new InvalidOperationException("NVENC preset 映射不正确");

            // 目标体积码率估算与两遍参数
            var sizeSettings = new AppSettings
            {
                OutputFormat = OutputFormat.Mp4H264,
                Hardware = HardwareMode.Software,
                QualityMode = QualityMode.TargetSize,
                TargetSizeMb = 2,
                AudioMode = AudioMode.Aac
            };
            var kbps = ConversionService.ComputeVideoBitrateKbps(sizeSettings, job);
            report.AppendLine($"TARGET_BITRATE kbps={kbps} duration={ConversionService.EffectiveDuration(job, sizeSettings):F2}");
            if (kbps <= 0) throw new InvalidOperationException("目标体积码率估算失败");
            if (ConversionService.GetEncoderCandidates(sizeSettings).Count != 1 ||
                ConversionService.GetEncoderCandidates(sizeSettings)[0] != "libx264")
                throw new InvalidOperationException("目标体积模式应固定软件编码器");

            // --- 2. 真实流水线：只保留中文音轨并复制 ---
            var langSettings = Base(outDir, "{name}_lang");
            langSettings.AudioLanguages = "chi";
            langSettings.AudioMode = AudioMode.Copy;
            var langJob = await RunAsync(paths, source, langSettings);
            var langProbe = await ProbeAudioAsync(paths, langJob.OutputPath);
            report.AppendLine($"LANG_FILTER audio_count={langProbe.Count} langs={string.Join(",", langProbe.Languages)} " +
                              $"log_has_transcode={langJob.GetLogText().Contains("已转为 AAC")}");
            if (langProbe.Count != 1)
                throw new InvalidOperationException($"语言过滤后音轨数应为 1，实际 {langProbe.Count}");
            if (langJob.GetLogText().Contains("已转为 AAC"))
                throw new InvalidOperationException("可复制的音轨被强制转码");

            // --- 3. 真实流水线：片段裁剪（1s → 3s，输出应约 2 秒）---
            var trimSettings = Base(outDir, "{name}_trim");
            trimSettings.TrimStartSeconds = 1;
            trimSettings.TrimEndSeconds = 3;
            var trimJob = await RunAsync(paths, source, trimSettings);
            var trimProbe = await probe.ProbeAsync(trimJob.OutputPath, CancellationToken.None);
            report.AppendLine($"TRIM duration={trimProbe.DurationSeconds:F2} size={new FileInfo(trimJob.OutputPath).Length}");
            if (Math.Abs(trimProbe.DurationSeconds - 2.0) > 0.6)
                throw new InvalidOperationException($"裁剪后时长异常：{trimProbe.DurationSeconds:F2}s（期望约 2s）");

            // --- 4. 真实流水线：目标体积两遍编码（用高熵噪声素材，否则低复杂度画面即使最高质量也到不了目标码率）---
            var noiseSource = Path.Combine(temp, "noise.mp4");
            await RunFfmpegAsync(paths.FfmpegPath,
                "-hide_banner -loglevel error -y -f lavfi -i \"nullsrc=s=640x360:r=25:d=5,geq=random(1)*255:128:128\" " +
                "-f lavfi -i sine=frequency=440:duration=5 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac",
                noiseSource, temp);
            var sizeJob = await RunAsync(paths, noiseSource, sizeSettings);
            var sizeBytes = new FileInfo(sizeJob.OutputPath).Length;
            var log = sizeJob.GetLogText();
            report.AppendLine($"TWO_PASS size={sizeBytes} mb={sizeBytes / 1024.0 / 1024.0:F2} " +
                              $"two_pass_log={log.Contains("两遍")} pass_log_cleaned={!Directory.EnumerateFiles(Path.GetTempPath(), "vss-pass-*").Any()}");
            if (!log.Contains("两遍"))
                throw new InvalidOperationException("目标体积模式未走两遍编码");
            if (sizeBytes < 1024 * 1024 || sizeBytes > 3500 * 1024)
                throw new InvalidOperationException($"目标体积偏差过大：{sizeBytes / 1024.0 / 1024.0:F2} MB（目标 2 MB）");
            if (Directory.EnumerateFiles(Path.GetTempPath(), "vss-pass-*").Any())
                throw new InvalidOperationException("两遍编码的 passlog 未清理");

            report.AppendLine("SELFTEST6 PASS");
            ok = true;
        }
        catch (Exception ex)
        {
            report.AppendLine("SELFTEST6 ERROR: " + ex);
        }
        finally
        {
            File.WriteAllText(ReportPath, report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            System.Windows.Application.Current.Shutdown(Environment.ExitCode);
        }
    }

    private static AppSettings Base(string outDir, string template) => new()
    {
        OutputFormat = OutputFormat.Mp4H264,
        QualityMode = QualityMode.Crf,
        Quality = QualityPreset.Balanced,
        Hardware = HardwareMode.Software,
        Resolution = ResolutionMode.Original,
        Concurrency = 1,
        OutputDirectory = outDir,
        FileNameTemplate = template,
        Collision = CollisionMode.Overwrite,
        AudioMode = AudioMode.Aac
    };

    private static async Task<JobItem> RunAsync(RuntimePaths paths, string input, AppSettings settings)
    {
        using var sched = new BatchScheduler(paths, settings);
        sched.EnqueueFiles(new[] { input });
        var job = sched.Jobs.First();
        sched.Start();
        var sw = Stopwatch.StartNew();
        while (!job.IsFinished && sw.Elapsed < TimeSpan.FromMinutes(5))
            await Task.Delay(300);
        if (job.Stage != JobStage.Completed)
            throw new InvalidOperationException($"任务失败：{job.ErrorMessage}\n{job.GetLogText()}");
        return job;
    }

    private static async Task<(int Count, List<string> Languages)> ProbeAudioAsync(RuntimePaths paths, string file)
    {
        var psi = new ProcessStartInfo(paths.FfprobePath,
            $"-v error -select_streams a -show_entries stream=index:stream_tags=language -of csv=p=0 \"{file}\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        var text = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        var langs = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().TrimEnd(',').Split(',', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "")
            .Where(l => l.Length > 0 && !int.TryParse(l, out _))
            .ToList();
        var count = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        return (count, langs);
    }

    private static async Task RunFfmpegAsync(string ffmpeg, string arguments, string outputPath, string workingDir)
    {
        var psi = new ProcessStartInfo(ffmpeg, arguments + $" \"{outputPath}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingDir,
            RedirectStandardError = true
        };
        using var proc = Process.Start(psi)!;
        var err = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0 || !File.Exists(outputPath))
            throw new InvalidOperationException($"素材准备失败 ({Path.GetFileName(outputPath)}): {err}");
    }
}
