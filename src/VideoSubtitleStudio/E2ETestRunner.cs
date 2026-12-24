using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.Services;

namespace VideoSubtitleStudio;

/// <summary>
/// 端到端验收：真实素材、真实 Ollama 模型（若可用）、画面级烧录校验、批量并发与失败隔离。
/// 通过 --e2etest 启动，结果写入 %TEMP%\vss-e2etest-result.txt。
/// </summary>
public static class E2ETestRunner
{
    private static readonly string ReportPath = Path.Combine(Path.GetTempPath(), "vss-e2etest-result.txt");

    public static async Task RunAsync()
    {
        var report = new StringBuilder();
        var ok = false;
        try
        {
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            var temp = Path.Combine(Path.GetTempPath(), "vss-e2e-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);

            report.AppendLine("RUNTIME " + paths.FfmpegPath);

            // --- 1. 生成真实素材 ---
            var baseVideo = Path.Combine(temp, "base.mp4");
            var zhSrt = Path.Combine(temp, "zh.srt");
            var gbkSrt = Path.Combine(temp, "gbk.srt");
            var enSrt = Path.Combine(temp, "en.srt");
            var embeddedZh = Path.Combine(temp, "embedded_zh.mp4");
            var bilingualSrc = Path.Combine(temp, "bilingual_src.mp4");
            var translateSrc = Path.Combine(temp, "translate_src.mp4");
            var corrupt = Path.Combine(temp, "corrupt.mp4");

            await RunFfmpegAsync(paths.FfmpegPath,
                "-hide_banner -loglevel error -y -f lavfi -i testsrc=duration=4:size=640x360:rate=25 -f lavfi -i sine=frequency=440:duration=4 -c:v libx264 -pix_fmt yuv420p -c:a aac -shortest",
                baseVideo, temp);
            await File.WriteAllTextAsync(zhSrt,
                "1\n00:00:00,300 --> 00:00:03,800\n你好，世界 · 内嵌字幕测试\n", new UTF8Encoding(false));
            await File.WriteAllTextAsync(gbkSrt,
                "1\n00:00:00,300 --> 00:00:03,800\n简体中文 GBK 外挂字幕\n", Encoding.GetEncoding("GB18030"));
            await File.WriteAllTextAsync(enSrt,
                "1\n00:00:00,300 --> 00:00:01,900\nGood morning, everyone.\n\n2\n00:00:02,000 --> 00:00:03,800\nPlease turn off your mobile phones.\n",
                new UTF8Encoding(false));
            await RunFfmpegAsync(paths.FfmpegPath,
                $"-i \"{baseVideo}\" -i \"{zhSrt}\" -map 0:v:0 -map 0:a:0 -map 1:s:0 -c copy -c:s mov_text -shortest",
                embeddedZh, temp);
            await RunFfmpegAsync(paths.FfmpegPath,
                $"-i \"{baseVideo}\" -i \"{enSrt}\" -map 0:v:0 -map 0:a:0 -map 1:s:0 -c copy -c:s mov_text -shortest",
                translateSrc, temp);
            File.Copy(baseVideo, bilingualSrc, overwrite: true);
            await File.WriteAllBytesAsync(corrupt, Encoding.ASCII.GetBytes("NOT_A_VALID_VIDEO_FILE_00000000"));
            report.AppendLine($"ASSETS base={new FileInfo(baseVideo).Length} gbk_srt={new FileInfo(gbkSrt).Length}");

            // --- 2. 探测真实 Ollama 模型 ---
            var ollama = await TryGetOllamaAsync();
            report.AppendLine(ollama is null
                ? "OLLAMA unavailable, translation scenario skipped"
                : $"OLLAMA model={ollama.Model}");

            // --- 3. 配置批量任务 ---
            var settings = new AppSettings
            {
                OutputFormat = OutputFormat.Mp4H264,
                Quality = QualityPreset.High,
                Hardware = HardwareMode.Software,
                Resolution = ResolutionMode.Original,
                Concurrency = 2,
                OutputDirectory = outDir,
                Collision = CollisionMode.Overwrite,
                HardwareFallback = true
            };
            if (ollama is not null)
                settings.Translation.Providers = new List<TranslationProviderConfig> { ollama };

            var style = new SubtitleStyle
            {
                FontName = "Microsoft YaHei", FontSize = 48, PrimaryColor = "#FFFFFF",
                OutlineColor = "#000000", Outline = 2, Shadow = 1, Alignment = 2, MarginV = 18
            };
            var assFields = style.ToAssStyleLine(640, 360).Split(',').Length;
            report.AppendLine($"ASS_STYLE fields={assFields}");
            if (assFields != 23) throw new InvalidOperationException($"ASS 样式字段数应为 23，实际 {assFields}");

            using var scheduler = new BatchScheduler(paths, settings);
            scheduler.EnqueueFiles(new[] { embeddedZh, baseVideo, translateSrc, bilingualSrc, corrupt });
            var jobs = scheduler.Jobs.ToList();
            var jEmbed = jobs[0];
            var jGbk = jobs[1];
            var jTranslate = jobs[2];
            var jBilingual = jobs[3];
            var jBroken = jobs[4];

            jEmbed.SubtitleOverride = new SubtitleOptions { Mode = SubtitleMode.EmbeddedBurn, EmbeddedTrackIndex = 0, Style = style.Clone() };
            jGbk.SubtitleOverride = new SubtitleOptions { Mode = SubtitleMode.ExternalBurn, ExternalPath = gbkSrt, Style = style.Clone() };
            jTranslate.SubtitleOverride = new SubtitleOptions { Mode = SubtitleMode.EmbeddedBurn, EmbeddedTrackIndex = 0, Style = style.Clone() };
            jBilingual.SubtitleOverride = new SubtitleOptions { Mode = SubtitleMode.ExternalBurn, ExternalPath = enSrt, Style = style.Clone() };
            if (ollama is not null)
            {
                jTranslate.TranslationOverride = MakeTranslationOptions(ollama, bilingual: false);
                jBilingual.TranslationOverride = MakeTranslationOptions(ollama, bilingual: true);
            }

            // --- 4. 真实批量并发执行 ---
            scheduler.Start();
            var sw = Stopwatch.StartNew();
            while (scheduler.Jobs.Any(j => !j.IsFinished) && sw.Elapsed < TimeSpan.FromMinutes(8))
                await Task.Delay(400);

            report.AppendLine($"BATCH elapsed={sw.Elapsed.TotalSeconds:F1}s " +
                              $"completed={scheduler.Jobs.Count(j => j.Stage == JobStage.Completed)} " +
                              $"failed={scheduler.Jobs.Count(j => j.Stage == JobStage.Failed)}");
            foreach (var j in scheduler.Jobs)
                report.AppendLine($"  JOB {j.FileName} stage={j.StageText} out={Path.GetFileName(j.OutputPath)} " +
                                  $"err={j.ErrorMessage.Replace('\n', ' ')}");
            var jobLogPath = Path.Combine(Path.GetTempPath(), "vss-e2e-jobs.log");
            File.WriteAllText(jobLogPath,
                string.Join("\n\n", scheduler.Jobs.Select(j => $"=== {j.FileName} ===\n{j.GetLogText()}")));
            report.AppendLine("JOB_LOGS " + jobLogPath);

            if (jBroken.Stage != JobStage.Failed) throw new InvalidOperationException("损坏文件未被隔离");
            if (jEmbed.Stage != JobStage.Completed || jGbk.Stage != JobStage.Completed)
                throw new InvalidOperationException("基础压制场景存在失败");

            // --- 5. 画面级校验：字幕是否真的烧录 ---
            var refPng = Path.Combine(temp, "ref.png");
            await RunFfmpegAsync(paths.FfmpegPath, $"-ss 1.0 -i \"{baseVideo}\" -frames:v 1 -y", refPng, temp);
            foreach (var (name, job) in new[] { ("EMBED_BURN", jEmbed), ("GBK_BURN", jGbk), ("TRANSLATE_BURN", jTranslate), ("BILINGUAL_BURN", jBilingual) })
            {
                if (job.Stage != JobStage.Completed) continue;
                var png = Path.Combine(temp, name + ".png");
                await RunFfmpegAsync(paths.FfmpegPath, $"-ss 1.0 -i \"{job.OutputPath}\" -frames:v 1 -y", png, temp);
                var (top, bottom) = CompareFrameRegions(refPng, png);
                var burned = bottom > 250 && bottom > top * 2;
                report.AppendLine($"FRAME {name} top_diff={top} bottom_diff={bottom} burned={burned}");
                if (!burned) throw new InvalidOperationException($"{name} 画面未检测到字幕烧录");
            }

            // --- 6. 真实翻译结果校验 ---
            if (ollama is not null)
            {
                foreach (var (label, job) in new[] { ("SINGLE", jTranslate), ("BILINGUAL", jBilingual) })
                {
                    var tr = job.TranslationResult;
                    if (tr is null) throw new InvalidOperationException($"{label} 场景无 TranslationResult");
                    var hasChinese = tr.Translated.Any(c => Regex.IsMatch(c.Text, @"[\u4e00-\u9fff]"));
                    var timeDrift = tr.Original.Count != tr.Translated.Count ||
                                    tr.Original.Where((c, i) => c.Start != tr.Translated[i].Start || c.End != tr.Translated[i].End).Any();
                    report.AppendLine($"TRANSLATE {label} provider={tr.ProviderName} count={tr.Translated.Count}/{tr.Original.Count} " +
                                      $"calls={tr.ApiCalls} cache={tr.CacheHits} warnings={tr.Warnings.Count} " +
                                      $"has_chinese={hasChinese} time_drift={timeDrift} " +
                                      $"text=[{string.Join(" | ", tr.Translated.Select(c => c.Text))}]");
                    if (!hasChinese || timeDrift) throw new InvalidOperationException($"{label} 真实模型翻译结果校验失败");
                }
            }

            // --- 7. 清单与报告 ---
            var manifestPath = Path.Combine(temp, "manifest.json");
            var reportPath = Path.Combine(temp, "report.csv");
            JobListSerializer.ExportManifest(scheduler.Jobs, manifestPath);
            JobListSerializer.ExportReport(scheduler.Jobs, reportPath);
            var entries = JobListSerializer.ImportManifest(manifestPath);
            report.AppendLine($"ARTIFACTS manifest={entries.Count} report_lines={File.ReadAllLines(reportPath).Length}");
            if (entries.Count != 5) throw new InvalidOperationException("清单导出条目数不符");

            report.AppendLine("E2ETEST PASS");
            ok = true;
        }
        catch (Exception ex)
        {
            report.AppendLine("E2ETEST ERROR: " + ex);
        }
        finally
        {
            File.WriteAllText(ReportPath, report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            System.Windows.Application.Current.Shutdown(Environment.ExitCode);
        }
    }

    private static TranslationOptions MakeTranslationOptions(TranslationProviderConfig provider, bool bilingual) => new()
    {
        Enabled = true,
        ProviderId = provider.Id,
        SourceLanguage = "auto",
        TargetLanguage = "zh-Hans",
        Bilingual = bilingual,
        BatchSize = 10,
        ContextCues = 2,
        RetryCount = 1,
        CacheEnabled = true,
        StylePrompt = "自然流畅、简洁口语化，保留专有名词与数字"
    };

    private static async Task<TranslationProviderConfig?> TryGetOllamaAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            var json = await http.GetStringAsync("http://localhost:11434/api/tags");
            using var doc = JsonDocument.Parse(json);
            var models = doc.RootElement.GetProperty("models").EnumerateArray()
                .Select(m => m.GetProperty("name").GetString() ?? string.Empty)
                .Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            var model = models.FirstOrDefault(m => m.Contains("Hy-MT", StringComparison.OrdinalIgnoreCase) ||
                                                   m.Contains("translate", StringComparison.OrdinalIgnoreCase))
                        ?? models.FirstOrDefault();
            if (model is null) return null;
            return new TranslationProviderConfig
            {
                Name = "E2E Ollama",
                Type = TranslationProviderType.Ollama,
                BaseUrl = "http://localhost:11434",
                Model = model,
                Concurrency = 1,
                TimeoutSeconds = 240
            };
        }
        catch { return null; }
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
            throw new InvalidOperationException($"FFmpeg 素材准备失败 ({Path.GetFileName(outputPath)}): {err}");
    }

    private static (int Top, int Bottom) CompareFrameRegions(string a, string b)
    {
        var pa = LoadPixels(a, out var w, out var h);
        var pb = LoadPixels(b, out var w2, out var h2);
        if (w != w2 || h != h2) return (-1, -1);
        var splitTop = h * 55 / 100;
        var splitBottom = h * 62 / 100;
        var top = 0;
        var bottom = 0;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                var d = Math.Max(Math.Abs(pa[i] - pb[i]),
                    Math.Max(Math.Abs(pa[i + 1] - pb[i + 1]), Math.Abs(pa[i + 2] - pb[i + 2])));
                if (d <= 45) continue;
                if (y < splitTop) top++;
                else if (y >= splitBottom) bottom++;
            }
        }
        return (top, bottom);
    }

    private static byte[] LoadPixels(string png, out int width, out int height)
    {
        var decoder = new PngBitmapDecoder(new Uri(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        width = frame.PixelWidth;
        height = frame.PixelHeight;
        var converted = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        var bytes = new byte[width * height * 4];
        converted.CopyPixels(bytes, width * 4, 0);
        return bytes;
    }
}
