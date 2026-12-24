using System.Diagnostics;
using System.Text;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.Services;

namespace VideoSubtitleStudio;

/// <summary>
/// 单任务独立设置验收（--selftest9）：同一批次的多个视频各自使用不同的输出格式/分辨率/裁剪/音轨，
/// 互不影响，且不改动全局设置。结果写入 %TEMP%\vss-selftest9-result.txt。
/// </summary>
public static class FeatureTestRunnerD
{
    private static readonly string ReportPath = Path.Combine(Path.GetTempPath(), "vss-selftest9-result.txt");

    public static async Task RunAsync()
    {
        var report = new StringBuilder();
        var ok = false;
        try
        {
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            var temp = Path.Combine(Path.GetTempPath(), "vss-st9-" + Guid.NewGuid().ToString("N"));
            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);

            // 素材：5 秒画面 + 一条中文音轨
            var srcA = Path.Combine(temp, "a.mp4");
            var srcB = Path.Combine(temp, "b.mp4");
            await RunFfmpegAsync(paths.FfmpegPath,
                "-hide_banner -loglevel error -y " +
                "-f lavfi -i testsrc=duration=5:size=640x360:rate=25 " +
                "-f lavfi -i sine=frequency=440:duration=5 " +
                "-c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac " +
                "-metadata:s:a:0 language=chi",
                srcA, temp);
            File.Copy(srcA, srcB);

            // 全局设置：原分辨率 MP4，两个任务都应覆盖它
            var global = Base(outDir);
            using var sched = new BatchScheduler(paths, global);
            sched.EnqueueFiles(new[] { srcA, srcB });
            var jobA = sched.Jobs[0];
            var jobB = sched.Jobs[1];

            // 任务 A：1920x1080 MP4 + 中文音轨 + 裁剪 1-3 秒
            jobA.SettingsOverride = Base(outDir);
            jobA.SettingsOverride.Resolution = ResolutionMode.P1080;
            jobA.SettingsOverride.OutputFormat = OutputFormat.Mp4H264;
            jobA.SettingsOverride.AudioLanguages = "chi";
            jobA.SettingsOverride.TrimStartSeconds = 1;
            jobA.SettingsOverride.TrimEndSeconds = 3;

            // 任务 B：480p MKV + H.265，不裁剪
            jobB.SettingsOverride = Base(outDir);
            jobB.SettingsOverride.Resolution = ResolutionMode.P480;
            jobB.SettingsOverride.OutputFormat = OutputFormat.MkvH265;

            report.AppendLine($"SUMMARY_A {jobA.SettingsSummary}");
            report.AppendLine($"SUMMARY_B {jobB.SettingsSummary}");
            report.AppendLine($"GLOBAL_FORMAT {global.OutputFormat} GLOBAL_RES {global.Resolution} GLOBAL_TRIM {global.TrimStartSeconds}-{global.TrimEndSeconds}");
            if (!jobA.SettingsSummary.Contains("1080p") || !jobA.SettingsSummary.Contains("裁剪"))
                throw new InvalidOperationException("任务 A 的设置摘要不正确");
            if (!jobB.SettingsSummary.Contains("480p") || !jobB.SettingsSummary.Contains("MKV"))
                throw new InvalidOperationException("任务 B 的设置摘要不正确");
            if (!jobA.SettingsDetail.Contains("裁剪 1s - 3s"))
                throw new InvalidOperationException("任务 A 的详细设置说明缺少裁剪区间");

            sched.Start();
            var sw = Stopwatch.StartNew();
            while ((!jobA.IsFinished || !jobB.IsFinished) && sw.Elapsed < TimeSpan.FromMinutes(6))
                await Task.Delay(300);
            foreach (var j in new[] { jobA, jobB })
            {
                if (j.Stage != JobStage.Completed)
                    throw new InvalidOperationException($"任务失败（{Path.GetFileName(j.FilePath)}）：{j.ErrorMessage}\n{j.GetLogText()}");
            }

            var probe = new MediaProbeService(paths.FfprobePath);
            var infoA = await probe.ProbeAsync(jobA.OutputPath, CancellationToken.None);
            var infoB = await probe.ProbeAsync(jobB.OutputPath, CancellationToken.None);
            report.AppendLine($"A out={Path.GetFileName(jobA.OutputPath)} h={infoA.Height} dur={infoA.DurationSeconds:F2} size={new FileInfo(jobA.OutputPath).Length}");
            report.AppendLine($"B out={Path.GetFileName(jobB.OutputPath)} h={infoB.Height} dur={infoB.DurationSeconds:F2} size={new FileInfo(jobB.OutputPath).Length}");

            if (infoA.Height != 1080)
                throw new InvalidOperationException($"任务 A 未按自己的 1080p 设置输出：{infoA.Height}");
            if (infoB.Height != 480)
                throw new InvalidOperationException($"任务 B 未按自己的 480p 设置输出：{infoB.Height}");
            if (!jobA.OutputPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("任务 A 输出容器不是 MP4");
            if (!jobB.OutputPath.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("任务 B 输出容器不是 MKV");
            if (Math.Abs(infoA.DurationSeconds - 2.0) > 0.6)
                throw new InvalidOperationException($"任务 A 裁剪未生效：{infoA.DurationSeconds:F2}s");
            if (Math.Abs(infoB.DurationSeconds - 5.0) > 0.6)
                throw new InvalidOperationException($"任务 B 不该被裁剪：{infoB.DurationSeconds:F2}s");

            // 全局设置不得被任务级覆盖污染
            if (global.Resolution != ResolutionMode.Original || global.TrimStartSeconds != 0 || global.OutputFormat != OutputFormat.Mp4H264)
                throw new InvalidOperationException("任务级设置污染了全局设置");
            if (global.Subtitle is null || global.Translation is null)
                throw new InvalidOperationException("全局设置的副本结构异常");

            // 清除独立设置后应回到跟随全局
            jobA.SettingsOverride = null;
            report.AppendLine($"RESET_A has_own={jobA.HasOwnSettings} summary={jobA.SettingsSummary}");
            if (jobA.HasOwnSettings || !jobA.SettingsSummary.Contains("全局"))
                throw new InvalidOperationException("清除独立设置后未回到跟随全局");

            report.AppendLine("SELFTEST9 PASS");
            ok = true;
        }
        catch (Exception ex)
        {
            report.AppendLine("SELFTEST9 ERROR: " + ex);
        }
        finally
        {
            File.WriteAllText(ReportPath, report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            System.Windows.Application.Current.Shutdown(Environment.ExitCode);
        }
    }

    private static AppSettings Base(string outDir) => new()
    {
        OutputFormat = OutputFormat.Mp4H264,
        QualityMode = QualityMode.Crf,
        Quality = QualityPreset.Balanced,
        Hardware = HardwareMode.Software,
        Resolution = ResolutionMode.Original,
        Concurrency = 1,
        OutputDirectory = outDir,
        FileNameTemplate = "{name}_out",
        Collision = CollisionMode.Overwrite,
        AudioMode = AudioMode.Aac
    };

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

