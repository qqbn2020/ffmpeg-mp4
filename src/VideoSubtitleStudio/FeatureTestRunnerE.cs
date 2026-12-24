using System.Diagnostics;
using System.Windows.Media;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.Services;
using VideoSubtitleStudio.ViewModels;

namespace VideoSubtitleStudio;

/// <summary>
/// UI/功能增强验收（--selftest10）：单任务启动与挂起、二维码表排序、命名预设、主题切换、
/// 画质对比取样参数、硬件编码器探测、设置整体同步。结果写入 %TEMP%\vss-selftest10-result.txt。
/// </summary>
public static class FeatureTestRunnerE
{
    private static readonly string ReportPath = Path.Combine(Path.GetTempPath(), "vss-selftest10-result.txt");

    public static async Task RunAsync()
    {
        var report = new StringBuilder();
        var ok = false;
        try
        {
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            var temp = Path.Combine(Path.GetTempPath(), "vss-st10-" + Guid.NewGuid().ToString("N"));
            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);

            // ---------- 1. 设置整体同步：新增字段不丢 ----------
            var live = new AppSettings();
            var edited = new AppSettings
            {
                QualityMode = QualityMode.TargetSize,
                TargetSizeMb = 88,
                Preset = EncoderPreset.Slow,
                AudioLanguages = "chi",
                TrimStartSeconds = 3,
                Theme = "Dark",
                MinimizeToTray = true,
                FfmpegDirectory = @"D:\ffmpeg\bin"
            };
            live.CopyFrom(edited);
            report.AppendLine($"COPYFROM quality={live.QualityMode} target={live.TargetSizeMb} preset={live.Preset} " +
                              $"lang={live.AudioLanguages} trim={live.TrimStartSeconds} theme={live.Theme} tray={live.MinimizeToTray}");
            if (live.QualityMode != QualityMode.TargetSize || live.TargetSizeMb != 88 || live.Preset != EncoderPreset.Slow ||
                live.AudioLanguages != "chi" || live.TrimStartSeconds != 3 || live.Theme != "Dark" ||
                !live.MinimizeToTray || live.FfmpegDirectory != @"D:\ffmpeg\bin")
                throw new InvalidOperationException("CopyFrom 未同步全部字段");

            // ---------- 2. 命名预设：内置 + 另存为 + 删除（备份并还原用户预设文件）----------
            var presetPath = Path.Combine(AppSettings.SettingsDirectory, "presets.json");
            string? backup = File.Exists(presetPath) ? File.ReadAllText(presetPath) : null;
            try
            {
                var builtIn = PresetStore.Load();
                report.AppendLine($"PRESET builtin={builtIn.Count(p => p.BuiltIn)} names={string.Join("|", builtIn.Select(p => p.Name))}");
                if (builtIn.Count(p => p.BuiltIn) < 4)
                    throw new InvalidOperationException("内置预设数量不足");

                PresetStore.AddOrReplace("测试预设", new AppSettings { QualityMode = QualityMode.Crf, TargetSizeMb = 42 }, out var afterAdd);
                var added = afterAdd.FirstOrDefault(p => p.Name == "测试预设");
                if (added is null || added.Settings.TargetSizeMb != 42 || added.BuiltIn)
                    throw new InvalidOperationException("预设保存后未正确回读");

                PresetStore.Remove("测试预设", out var afterRemove);
                if (afterRemove.Any(p => p.Name == "测试预设"))
                    throw new InvalidOperationException("预设删除失败");
                report.AppendLine($"PRESET_ROUNDTRIP add={added.Name} remove_ok={afterRemove.All(p => p.Name != "测试预设")}");
            }
            finally
            {
                if (backup is null) { try { File.Delete(presetPath); } catch { } }
                else File.WriteAllText(presetPath, backup);
            }

            // ---------- 3. 主题切换 ----------
            ThemeManager.Apply("Dark");
            var darkBg = ((SolidColorBrush)System.Windows.Application.Current.Resources["Bg"]).Color;
            ThemeManager.Apply("Light");
            var lightBg = ((SolidColorBrush)System.Windows.Application.Current.Resources["Bg"]).Color;
            report.AppendLine($"THEME dark={darkBg} light={lightBg} current={ThemeManager.Current}");
            if (darkBg == lightBg || ThemeManager.Current != "Light")
                throw new InvalidOperationException("主题切换未生效");

            // ---------- 4. 画质对比取样参数 ----------
            var sampleArgs = ConversionService.BuildArguments(new JobItem { FilePath = Path.Combine(temp, "x.mp4") },
                new AppSettings { TrimStartSeconds = 30, TrimEndSeconds = 60 }, Path.Combine(outDir, "s.mp4"), _ => { },
                sampleStartSeconds: 12.5, sampleDurationSeconds: 2);
            var sampleLine = string.Join(" ", sampleArgs);
            report.AppendLine("SAMPLE_ARGS " + sampleLine);
            if (!sampleLine.Contains("-ss 12.5") || !sampleLine.Contains("-t 2"))
                throw new InvalidOperationException("画质对比样本区间未覆盖任务裁剪设置");
            if (sampleLine.Contains("-ss 30"))
                throw new InvalidOperationException("样本区间仍带上了任务的裁剪起点");

            // ---------- 5. 剩余时间/体积文案解析 ----------
            var etaCases = new (string Eta, double Expected)[] { ("02:30", 150), ("01:02:03", 3723) };
            foreach (var (eta, expected) in etaCases)
            {
                var parsed = MainViewModel.ParseEta(eta);
                if (parsed is null || Math.Abs(parsed.Value - expected) > 0.01)
                    throw new InvalidOperationException($"ETA 解析失败：{eta} → {parsed}");
            }
            report.AppendLine($"ETA mmss={MainViewModel.ParseEta("02:30")} hhmmss={MainViewModel.ParseEta("01:02:03")} span={MainViewModel.FormatSpan(3723)} size={MainViewModel.FormatSizeStatic(1536L * 1024 * 1024)}");

            // ---------- 6. 硬件编码器探测 ----------
            var probes = await EncoderCapabilities.ProbeAsync(paths);
            report.AppendLine($"ENCODERS {EncoderCapabilities.Describe(probes)}");
            report.AppendLine("ENCODERS_DETAIL " + string.Join(" | ", probes.Select(p => $"{p.Key}:{p.StateText}")));
            if (probes.Count != 4)
                throw new InvalidOperationException("编码器探测结果数量异常");

            // ---------- 7. 单任务启动 + 挂起（真实流水线，1 秒素材）----------
            var srcA = Path.Combine(temp, "a.mp4");
            var srcB = Path.Combine(temp, "b.mp4");
            await MakeAsync(paths.FfmpegPath, srcA, temp);
            File.Copy(srcA, srcB);

            var settings = new AppSettings
            {
                OutputFormat = OutputFormat.Mp4H264,
                QualityMode = QualityMode.Crf,
                Quality = QualityPreset.Balanced,
                Hardware = HardwareMode.Software,
                Concurrency = 2,
                OutputDirectory = outDir,
                FileNameTemplate = "{name}_out",
                Collision = CollisionMode.Overwrite
            };
            using var sched = new BatchScheduler(paths, settings);
            sched.EnqueueFiles(new[] { srcA, srcB });
            var jobA = sched.Jobs[0];
            var jobB = sched.Jobs[1];

            sched.ToggleHold(jobB);                 // 挂起 B
            sched.StartSingle(jobA);                // 只跑 A
            var sw = Stopwatch.StartNew();
            while (!jobA.IsFinished && sw.Elapsed < TimeSpan.FromMinutes(4)) await Task.Delay(200);
            await Task.Delay(1500);                 // 留时间验证 B 没被派发
            report.AppendLine($"SINGLE a_stage={jobA.Stage} b_stage={jobB.Stage} b_held={jobB.IsHeld} a_out={Path.GetFileName(jobA.OutputPath)}");
            if (jobA.Stage != JobStage.Completed)
                throw new InvalidOperationException($"单任务启动失败：{jobA.ErrorMessage}");
            if (jobB.Stage != JobStage.Imported || !jobB.IsHeld)
                throw new InvalidOperationException("挂起的任务本不该被派发");

            sched.ToggleHold(jobB);                 // 恢复 B
            sched.Start();                          // 派发剩余任务
            sw.Restart();
            while (!jobB.IsFinished && sw.Elapsed < TimeSpan.FromMinutes(4)) await Task.Delay(200);
            report.AppendLine($"RESUME b_stage={jobB.Stage} b_out={Path.GetFileName(jobB.OutputPath)}");
            if (jobB.Stage != JobStage.Completed)
                throw new InvalidOperationException($"恢复挂起后未执行：{jobB.ErrorMessage}");

            // ---------- 8. 队列排序 ----------
            var order0 = string.Join(",", sched.Jobs.Select(j => Path.GetFileName(j.FilePath)));
            sched.Jobs.Move(0, 1);
            var order1 = string.Join(",", sched.Jobs.Select(j => Path.GetFileName(j.FilePath)));
            report.AppendLine($"ORDER before={order0} after={order1}");
            if (order0 == order1)
                throw new InvalidOperationException("队列排序未生效");

            report.AppendLine("SELFTEST10 PASS");
            ok = true;
        }
        catch (Exception ex)
        {
            report.AppendLine("SELFTEST10 ERROR: " + ex);
        }
        finally
        {
            File.WriteAllText(ReportPath, report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            System.Windows.Application.Current.Shutdown(Environment.ExitCode);
        }
    }

    private static async Task MakeAsync(string ffmpeg, string outputPath, string workingDir)
    {
        var psi = new ProcessStartInfo(ffmpeg,
            $"-hide_banner -loglevel error -y -f lavfi -i testsrc=duration=1:size=320x180:rate=25 " +
            $"-f lavfi -i sine=frequency=440:duration=1 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac \"{outputPath}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingDir,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        var err = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0 || !File.Exists(outputPath))
            throw new InvalidOperationException("素材生成失败：" + err);
    }
}
