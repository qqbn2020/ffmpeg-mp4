using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.Services;

namespace VideoSubtitleStudio;

/// <summary>
/// C 组增强验收（--selftest8）：CLI headless 参数解析与真实转换、完成后动作（webhook / 桌面提示）。
/// 结果写入 %TEMP%\vss-selftest8-result.txt。
/// </summary>
public static class FeatureTestRunnerC
{
    private static readonly string ReportPath = Path.Combine(Path.GetTempPath(), "vss-selftest8-result.txt");

    public static async Task RunAsync()
    {
        var report = new StringBuilder();
        var ok = false;
        HttpListener? listener = null;
        try
        {
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            var temp = Path.Combine(Path.GetTempPath(), "vss-st8-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);

            var source = Path.Combine(temp, "cli.mp4");
            await RunFfmpegAsync(paths.FfmpegPath,
                "-hide_banner -loglevel error -y -f lavfi -i testsrc=duration=4:size=640x360:rate=25 " +
                "-f lavfi -i sine=frequency=440:duration=4 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac",
                source, temp);

            // --- 1. 参数解析：非法选项、取值缺失、未知格式都应给出参数错误（退出码 2）---
            var badCode = await CliRunner.RunAsync(new[] { "--convert", source, "--format", "nope" });
            var missingCode = await CliRunner.RunAsync(new[] { "--convert", "--outdir" });
            var unknownCode = await CliRunner.RunAsync(new[] { "--convert", source, "--bogus" });
            report.AppendLine($"CLI_PARSE bad_format={badCode} missing_value={missingCode} unknown_option={unknownCode}");
            if (badCode != 2 || missingCode != 2 || unknownCode != 2)
                throw new InvalidOperationException("命令行参数错误未返回退出码 2");

            // --- 2. 真实 CLI 转换：格式/preset/音频语言/裁剪/报告 ---
            var report_path = Path.Combine(temp, "report.csv");
            var cliArgs = new[]
            {
                "--convert", source,
                "--outdir", outDir,
                "--template", "{name}_cli",
                "--format", "mkvh264",
                "--quality", "compact",
                "--preset", "veryfast",
                "--audio", "copy",
                "--audio-lang", "chi",
                "--trim", "1-3",
                "--resolution", "720p",
                "--jobs", "1",
                "--quiet",
                "--report", report_path
            };
            var quiet = Console.Out;
            Console.SetOut(TextWriter.Null);
            int code;
            try { code = await CliRunner.RunAsync(cliArgs); }
            finally { Console.SetOut(quiet); }

            var output = Path.Combine(outDir, "cli_cli.mkv");
            var exists = File.Exists(output);
            double duration = 0;
            int height = 0;
            if (exists)
            {
                var probe = new MediaProbeService(paths.FfprobePath);
                var info = await probe.ProbeAsync(output, CancellationToken.None);
                duration = info.DurationSeconds;
                height = info.Height;
            }
            report.AppendLine($"CLI_RUN exit={code} exists={exists} duration={duration:F2} height={height} " +
                              $"report={File.Exists(report_path)}");
            if (code != 0 || !exists)
                throw new InvalidOperationException("命令行转换未成功产出文件");
            if (Math.Abs(duration - 2.0) > 0.6)
                throw new InvalidOperationException($"命令行裁剪后时长异常：{duration:F2}s");
            if (height != 720)
                throw new InvalidOperationException($"命令行缩放未生效：高度 {height}");
            if (!File.Exists(report_path) || !File.ReadAllText(report_path).Contains("cli_cli.mkv"))
                throw new InvalidOperationException("命令行未写出结果 CSV");

            // --- 3. 目录扫描 + --recursive ---
            var nested = Path.Combine(temp, "batch", "sub");
            Directory.CreateDirectory(nested);
            File.Copy(source, Path.Combine(nested, "a.mp4"), true);
            var batchOut = Path.Combine(temp, "batchout");
            Console.SetOut(TextWriter.Null);
            try
            {
                code = await CliRunner.RunAsync(new[]
                {
                    "--convert", Path.Combine(temp, "batch"), "--recursive",
                    "--outdir", batchOut, "--format", "remux", "--quiet", "--overwrite"
                });
            }
            finally { Console.SetOut(quiet); }
            var remuxed = Path.Combine(batchOut, "a_1.mp4");
            report.AppendLine($"CLI_RECURSIVE exit={code} outputs={(Directory.Exists(batchOut) ? Directory.GetFiles(batchOut).Length : 0)}");
            if (code != 0 || !Directory.Exists(batchOut) || Directory.GetFiles(batchOut).Length == 0)
                throw new InvalidOperationException("命令行递归扫描目录未产出结果");

            // --- 4. webhook 通知 ---
            var port = FreePort();
            listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            listener.Start();
            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(async () =>
            {
                try
                {
                    var ctx = await listener.GetContextAsync();
                    using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                    var body = await reader.ReadToEndAsync();
                    ctx.Response.StatusCode = 200;
                    ctx.Response.Close();
                    received.TrySetResult(body);
                }
                catch (Exception ex)
                {
                    received.TrySetException(ex);
                }
            });

            var hookSettings = new AppSettings { WebhookEnabled = true, WebhookUrl = $"http://localhost:{port}/hook" };
            var sent = await CompletionNotifier.PostWebhookAsync(hookSettings,
                "batch.completed", new { total = 2, completed = 2, failed = 0 });
            var bodyText = "";
            if (await Task.WhenAny(received.Task, Task.Delay(5000)) == received.Task)
                bodyText = await received.Task;
            var payloadOk = false;
            if (bodyText.Length > 0)
            {
                using var doc = JsonDocument.Parse(bodyText);
                payloadOk = doc.RootElement.TryGetProperty("event", out var ev) &&
                            ev.GetString() == "batch.completed" &&
                            doc.RootElement.TryGetProperty("payload", out var pl) &&
                            pl.TryGetProperty("completed", out var c) && c.GetInt32() == 2;
            }
            report.AppendLine($"WEBHOOK sent={sent} received={bodyText.Length > 0} payload_ok={payloadOk} body={Trim(bodyText)}");
            if (!sent || !payloadOk)
                throw new InvalidOperationException("webhook 通知未正确送达或负载格式不符");

            // 关闭开关时不应发送
            hookSettings.WebhookEnabled = false;
            var skipped = await CompletionNotifier.PostWebhookAsync(hookSettings, "batch.completed", new { total = 1 });
            if (skipped) throw new InvalidOperationException("webhook 关闭时仍然发送了请求");

            // --- 5. 完成动作：调度器批量结束事件 ---
            var actionSettings = new AppSettings
            {
                OutputFormat = OutputFormat.Mp4H264,
                Hardware = HardwareMode.Software,
                Concurrency = 1,
                OutputDirectory = outDir,
                FileNameTemplate = "{name}_notify",
                Collision = CollisionMode.Overwrite,
                NotifyOnFinish = false,
                WebhookEnabled = true,
                WebhookUrl = $"http://localhost:{port}/hook"
            };
            var second = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(async () =>
            {
                try
                {
                    var ctx = await listener.GetContextAsync();
                    using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                    var body = await reader.ReadToEndAsync();
                    ctx.Response.StatusCode = 200;
                    ctx.Response.Close();
                    second.TrySetResult(body);
                }
                catch (Exception ex)
                {
                    second.TrySetException(ex);
                }
            });

            using (var sched = new BatchScheduler(paths, actionSettings))
            {
                var messages = new List<string>();
                sched.StatusChanged += (_, message) =>
                {
                    lock (messages) messages.Add(message);
                };
                sched.EnqueueFiles(new[] { source });
                sched.Start();
                var sw = Stopwatch.StartNew();
                while (sw.Elapsed < TimeSpan.FromMinutes(3) &&
                       !(sched.Jobs.All(j => j.IsFinished) && messages.Any(m => m.Contains("批量任务结束"))))
                    await Task.Delay(300);
                var finished = messages.Any(m => m.Contains("批量任务结束"));
                var hookSent = messages.Any(m => m.Contains("webhook 通知已发送"));
                var secondBody = "";
                if (await Task.WhenAny(second.Task, Task.Delay(5000)) == second.Task)
                    secondBody = await second.Task;
                report.AppendLine($"BATCH_ACTIONS finished_event={finished} webhook_sent={hookSent} hook_body={Trim(secondBody)} " +
                                  $"job_stage={sched.Jobs.First().Stage}");
                if (!finished) throw new InvalidOperationException("批量结束时未触发完成事件");
                if (!hookSent) throw new InvalidOperationException("批量结束时未发送 webhook");
                if (sched.Jobs.First().Stage != JobStage.Completed)
                    throw new InvalidOperationException("批量任务未成功完成");
            }

            report.AppendLine("SELFTEST8 PASS");
            ok = true;
        }
        catch (Exception ex)
        {
            report.AppendLine("SELFTEST8 ERROR: " + ex);
        }
        finally
        {
            try { listener?.Stop(); listener?.Close(); } catch { }
            File.WriteAllText(ReportPath, report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            System.Windows.Application.Current.Shutdown(Environment.ExitCode);
        }
    }

    private static string Trim(string text) => text.Length <= 200 ? text : text[..200] + "...";

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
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
