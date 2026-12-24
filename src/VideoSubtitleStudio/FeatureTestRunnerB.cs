using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.Services;

namespace VideoSubtitleStudio;

/// <summary>
/// B 组增强验收（--selftest7）：字幕时间轴偏移、译文自动断行/语速上限、翻译引擎失败回退、缓存 TTL/LRU + VACUUM。
/// 结果写入 %TEMP%\vss-selftest7-result.txt。
/// </summary>
public static class FeatureTestRunnerB
{
    private static readonly string ReportPath = Path.Combine(Path.GetTempPath(), "vss-selftest7-result.txt");

    public static async Task RunAsync()
    {
        var report = new StringBuilder();
        var ok = false;
        HttpListener? listener = null;
        try
        {
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            var temp = Path.Combine(Path.GetTempPath(), "vss-st7-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);

            // --- 1. 时间轴偏移：单元级 ---
            var doc = new SubtitleDocument
            {
                Cues =
                {
                    new SubtitleCue { Index = 1, Start = TimeSpan.FromSeconds(0.2), End = TimeSpan.FromSeconds(0.4), Text = "很早" },
                    new SubtitleCue { Index = 2, Start = TimeSpan.FromSeconds(2), End = TimeSpan.FromSeconds(3), Text = "第二条" },
                    new SubtitleCue { Index = 3, Start = TimeSpan.FromSeconds(5), End = TimeSpan.FromSeconds(6), Text = "第三条" }
                }
            };
            doc.Shift(-0.5);
            report.AppendLine($"SHIFT cues={doc.Cues.Count} first={doc.Cues[0].Start.TotalSeconds:F2} ids={string.Join(",", doc.Cues.Select(c => c.Index))}");
            if (doc.Cues.Count != 2 || Math.Abs(doc.Cues[0].Start.TotalSeconds - 1.5) > 0.01 || doc.Cues[0].Index != 1 || doc.Cues[1].Index != 2)
                throw new InvalidOperationException("字幕时间轴偏移结果不正确（应丢弃负时间条目并重编号）");

            // --- 2. 译文断行 / 语速上限：单元级 ---
            var longText = "这是一条非常非常长的中文字幕，用来验证自动断行是否会按照每行字数把内容拆成多行显示。";
            var wrapped = SubtitleLineBreaker.Wrap(longText, 12, 3);
            var wrappedLines = wrapped.Split('\n');
            var maxWidth = wrappedLines.Max(SubtitleLineBreaker.Measure);
            report.AppendLine($"WRAP lines={wrappedLines.Length} max_width={maxWidth:F2} text={wrapped.Replace("\n", " / ")}");
            if (wrappedLines.Length < 2 || maxWidth > 12.01)
                throw new InvalidOperationException("译文自动断行未按每行字数生效");
            if (string.Concat(wrappedLines) != longText.Replace(" ", "").Replace("\u3000", ""))
                throw new InvalidOperationException("断行后文字有丢失或多余字符");

            var wrappedAscii = SubtitleLineBreaker.Wrap("This is a fairly long English subtitle line used for testing wrapping behaviour.", 14, 3);
            report.AppendLine($"WRAP_ASCII lines={wrappedAscii.Split('\n').Length} text={wrappedAscii.Replace("\n", " / ")}");
            if (SubtitleLineBreaker.Wrap(longText, 0, 2) != longText)
                throw new InvalidOperationException("每行字数设为 0 时应保持原文不断行");

            var options = new TranslationOptions { MaxCharsPerLine = 12, MaxLinesPerCue = 2, MaxCps = 15 };
            var (formatted, overflow) = SubtitleLineBreaker.Format(longText, 1.0, options);
            report.AppendLine($"CPS overflow={overflow} lines={formatted.Split('\n').Length}");
            if (!overflow) throw new InvalidOperationException("语速上限检查未触发（1 秒内 40+ 字应超限）");
            var (okText, okOverflow) = SubtitleLineBreaker.Format("你好", 6.0, options);
            if (okOverflow || okText != "你好")
                throw new InvalidOperationException("正常长度译文被误判为超限");

            // --- 3. 时间轴偏移：真实压制（字幕原在 4~5s，偏移 -3s 后应在 1~2s 出现）---
            var video = Path.Combine(temp, "base.mp4");
            await RunFfmpegAsync(paths.FfmpegPath,
                "-hide_banner -loglevel error -y -f lavfi -i testsrc=duration=6:size=640x360:rate=25 " +
                "-f lavfi -i sine=frequency=440:duration=6 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac",
                video, temp);
            var srt = Path.Combine(temp, "offset.srt");
            await File.WriteAllTextAsync(srt,
                "1\n00:00:04,000 --> 00:00:05,000\n测试字幕测试字幕\n", new UTF8Encoding(false));

            var burnSettings = new AppSettings
            {
                OutputFormat = OutputFormat.Mp4H264,
                Hardware = HardwareMode.Software,
                Resolution = ResolutionMode.Original,
                Concurrency = 1,
                OutputDirectory = outDir,
                FileNameTemplate = "{name}_offset",
                Collision = CollisionMode.Overwrite,
                AudioMode = AudioMode.Aac
            };
            var burnJob = await RunJobAsync(paths, video, burnSettings, new SubtitleOptions
            {
                Mode = SubtitleMode.ExternalBurn,
                ExternalPath = srt,
                OffsetSeconds = -3.0,
                Style = new SubtitleStyle { FontName = "Microsoft YaHei", FontSize = 72 }
            });
            var control = Path.Combine(outDir, "ctrl.mp4");
            await RunFfmpegAsync(paths.FfmpegPath,
                $"-hide_banner -loglevel error -y -i \"{video}\" -c:v libx264 -preset veryfast -pix_fmt yuv420p -c:a copy",
                control, temp);

            var at15 = Path.Combine(temp, "burn_1_5.png");
            var ctrl15 = Path.Combine(temp, "ctrl_1_5.png");
            var at45 = Path.Combine(temp, "burn_4_5.png");
            var ctrl45 = Path.Combine(temp, "ctrl_4_5.png");
            await RunFfmpegAsync(paths.FfmpegPath, $"-hide_banner -loglevel error -y -ss 1.5 -i \"{burnJob.OutputPath}\" -frames:v 1", at15, temp);
            await RunFfmpegAsync(paths.FfmpegPath, $"-hide_banner -loglevel error -y -ss 1.5 -i \"{control}\" -frames:v 1", ctrl15, temp);
            await RunFfmpegAsync(paths.FfmpegPath, $"-hide_banner -loglevel error -y -ss 4.5 -i \"{control}\" -frames:v 1", ctrl45, temp);
            await RunFfmpegAsync(paths.FfmpegPath, $"-hide_banner -loglevel error -y -ss 4.5 -i \"{burnJob.OutputPath}\" -frames:v 1", at45, temp);
            var diff15 = BottomDiff(ctrl15, at15);
            var diff45 = BottomDiff(ctrl45, at45);
            report.AppendLine($"OFFSET_BURN diff_at_1_5={diff15} diff_at_4_5={diff45} log_has_offset={burnJob.GetLogText().Contains("时间轴偏移")}");
            if (!burnJob.GetLogText().Contains("时间轴偏移"))
                throw new InvalidOperationException("压制日志未记录字幕时间轴偏移");
            if (diff15 < 800)
                throw new InvalidOperationException($"偏移后 1.5s 处没有字幕像素（diff={diff15}）");
            if (diff45 > diff15 / 3)
                throw new InvalidOperationException($"偏移后原时间点 4.5s 仍有字幕残留（diff={diff45}，1.5s={diff15}）");

            // --- 4. 翻译引擎失败回退链：主引擎连不通，回退到本地模拟端点 ---
            var port = FreePort();
            listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            listener.Start();
            var serverTask = ServeTranslationsAsync(listener);

            var badProvider = new TranslationProviderConfig
            {
                Name = "不可用引擎",
                Type = TranslationProviderType.OpenAICompatible,
                BaseUrl = "http://127.0.0.1:1/v1",
                Model = "dead-model",
                Concurrency = 1,
                TimeoutSeconds = 15
            };
            var goodProvider = new TranslationProviderConfig
            {
                Name = "模拟引擎",
                Type = TranslationProviderType.OpenAICompatible,
                BaseUrl = $"http://localhost:{port}/v1",
                Model = "mock-model",
                Concurrency = 1,
                TimeoutSeconds = 30
            };
            var translationSettings = new TranslationSettings
            {
                Providers = new List<TranslationProviderConfig> { badProvider, goodProvider }
            };
            var translationOptions = new TranslationOptions
            {
                Enabled = true,
                ProviderId = badProvider.Id,
                SourceLanguage = "en",
                TargetLanguage = "zh-Hans",
                BatchSize = 10,
                ContextCues = 0,
                RetryCount = 0,
                CacheEnabled = false,
                MaxCharsPerLine = 0,
                MaxCps = 0,
                AutoFallback = true
            };

            var cacheDir = Path.Combine(temp, "cache");
            Directory.CreateDirectory(cacheDir);
            using (var cache = new TranslationCache(0, 0, Path.Combine(cacheDir, "tr.sqlite")))
            {
                var service = new TranslationService(cache);
                var logs = new List<string>();
                var sourceDoc = new SubtitleDocument
                {
                    Cues =
                    {
                        new SubtitleCue { Index = 1, Start = TimeSpan.Zero, End = TimeSpan.FromSeconds(2), Text = "Good morning" },
                        new SubtitleCue { Index = 2, Start = TimeSpan.FromSeconds(2), End = TimeSpan.FromSeconds(4), Text = "Please mute your phone" }
                    }
                };
                var tr = await service.TranslateWithFallbackAsync(sourceDoc, translationOptions,
                    translationSettings.Providers, s => logs.Add(s), null, CancellationToken.None);
                report.AppendLine($"FALLBACK provider={tr.ProviderName} texts={string.Join("|", tr.Translated.Select(t => t.Text))} " +
                                  $"fallback_logged={logs.Any(l => l.Contains("回退"))}");
                if (!logs.Any(l => l.Contains("回退")))
                    throw new InvalidOperationException("主引擎失败后未记录回退日志");
                if (tr.ProviderName.Contains("不可用"))
                    throw new InvalidOperationException("未回退到可用引擎");
                if (tr.Translated.Count != 2 || tr.Translated.Any(t => string.IsNullOrWhiteSpace(t.Text)))
                    throw new InvalidOperationException("回退后译文为空");
            }

            // --- 5. 缓存 TTL / LRU / VACUUM ---
            var cachePath = Path.Combine(cacheDir, "prune.sqlite");
            using (var cache = new TranslationCache(0, 0, cachePath))
            {
                for (var i = 0; i < 5; i++)
                    cache.Set("k" + i, "p", "m", "src" + i, "dst" + i);
                // 前两条做成 60 天前的旧数据
                using (var conn = new SqliteConnection($"Data Source={cachePath}"))
                {
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "UPDATE translations SET created_at = $old WHERE cache_key IN ('k0','k1')";
                    cmd.Parameters.AddWithValue("$old", DateTime.UtcNow.AddDays(-60).ToString("O"));
                    cmd.ExecuteNonQuery();
                }
            }
            var sizeBefore = new FileInfo(cachePath).Length;
            using (var cache = new TranslationCache(30, 2, cachePath))
            {
                var count = cache.Count();
                var sizeAfter = new FileInfo(cachePath).Length;
                report.AppendLine($"CACHE_PRUNE count={count} pruned={cache.LastPrunedCount} " +
                                  $"size_before={sizeBefore} size_after={sizeAfter} remaining={string.Join(",", new[] { "k0", "k1" }.Select(k => cache.Get(k) ?? "-"))}");
                if (count != 2)
                    throw new InvalidOperationException($"TTL/LRU 清理后应剩 2 条，实际 {count}");
                if (cache.Get("k0") is not null || cache.Get("k1") is not null)
                    throw new InvalidOperationException("过期条目未被清理");
            }

            report.AppendLine("SELFTEST7 PASS");
            ok = true;
        }
        catch (Exception ex)
        {
            report.AppendLine("SELFTEST7 ERROR: " + ex);
        }
        finally
        {
            try { listener?.Stop(); listener?.Close(); } catch { }
            File.WriteAllText(ReportPath, report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            System.Windows.Application.Current.Shutdown(Environment.ExitCode);
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>模拟 OpenAI 兼容端点：从请求里取出待翻译 id，返回对应译文。</summary>
    private static async Task ServeTranslationsAsync(HttpListener listener)
    {
        var dict = new Dictionary<int, string> { [1] = "大家早上好", [2] = "请把手机调成静音" };
        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch { return; }

            try
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync();

                var ids = new List<int>();
                using (var doc = JsonDocument.Parse(body))
                {
                    if (doc.RootElement.TryGetProperty("messages", out var messages))
                    {
                        foreach (var m in messages.EnumerateArray())
                        {
                            if (!m.TryGetProperty("content", out var content)) continue;
                            var text = content.GetString() ?? "";
                            var start = text.LastIndexOf("[{", StringComparison.Ordinal);
                            var end = text.LastIndexOf("}]", StringComparison.Ordinal);
                            if (start < 0 || end <= start) continue;
                            using var arr = JsonDocument.Parse(text[start..(end + 2)]);
                            foreach (var item in arr.RootElement.EnumerateArray())
                                if (item.TryGetProperty("id", out var id) && id.TryGetInt32(out var v)) ids.Add(v);
                        }
                    }
                }

                var items = ids.Select(id => new { id, text = dict.TryGetValue(id, out var t) ? t : $"译文{id}" }).ToList();
                var payload = JsonSerializer.Serialize(new
                {
                    choices = new[]
                    {
                        new { message = new { role = "assistant", content = JsonSerializer.Serialize(new { items }) } }
                    }
                });
                var bytes = Encoding.UTF8.GetBytes(payload);
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/json";
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes);
            }
            catch
            {
                ctx.Response.StatusCode = 500;
            }
            finally
            {
                try { ctx.Response.Close(); } catch { }
            }
        }
    }

    private static async Task<JobItem> RunJobAsync(RuntimePaths paths, string input, AppSettings settings, SubtitleOptions? options)
    {
        using var sched = new BatchScheduler(paths, settings);
        sched.EnqueueFiles(new[] { input });
        var job = sched.Jobs.First();
        if (options is not null) job.SubtitleOverride = options;
        sched.Start();
        var sw = Stopwatch.StartNew();
        while (!job.IsFinished && sw.Elapsed < TimeSpan.FromMinutes(3))
            await Task.Delay(300);
        if (job.Stage != JobStage.Completed)
            throw new InvalidOperationException($"任务失败：{job.ErrorMessage}\n{job.GetLogText()}");
        return job;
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
            throw new InvalidOperationException($"素材/帧准备失败 ({Path.GetFileName(outputPath)}): {err}");
    }

    /// <summary>比较两张图片下半部分（62% 以下）的强差异像素数，用于判断字幕是否出现。</summary>
    private static int BottomDiff(string a, string b)
    {
        var pa = LoadPixels(a, out var w, out var h);
        var pb = LoadPixels(b, out var w2, out var h2);
        if (w != w2 || h != h2) return -1;
        var split = h * 62 / 100;
        var count = 0;
        for (var y = split; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                var d = Math.Max(Math.Abs(pa[i] - pb[i]),
                    Math.Max(Math.Abs(pa[i + 1] - pb[i + 1]), Math.Abs(pa[i + 2] - pb[i + 2])));
                if (d > 45) count++;
            }
        }
        return count;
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
