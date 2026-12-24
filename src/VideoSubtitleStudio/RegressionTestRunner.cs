using System.Diagnostics;
using System.Text;
using System.Windows.Media.Imaging;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.Services;

namespace VideoSubtitleStudio;

/// <summary>
/// 补充验收：硬件加速自动回退、真实 PGS 位图字幕轨走完整压制流水线（含缩小分辨率）。
/// 通过 --selftest5 启动，结果写入 %TEMP%\vss-selftest5-result.txt。
/// </summary>
public static class RegressionTestRunner
{
    private static readonly string ReportPath = Path.Combine(Path.GetTempPath(), "vss-selftest5-result.txt");

    public static async Task RunAsync()
    {
        var report = new StringBuilder();
        var ok = false;
        try
        {
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            var temp = Path.Combine(Path.GetTempPath(), "vss-st5-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);

            var baseVideo = Path.Combine(temp, "base.mp4");
            await RunFfmpegAsync(paths.FfmpegPath,
                "-hide_banner -loglevel error -y -f lavfi -i testsrc=duration=3:size=640x360:rate=25 -f lavfi -i sine=frequency=440:duration=3 -c:v libx264 -pix_fmt yuv420p -c:a aac -shortest",
                baseVideo, temp);

            // --- 1. 硬件加速自动回退（本机无 N 卡，h264_nvenc 必然不可用）---
            var hwSettings = NewSettings(outDir, "{name}_hw");
            hwSettings.Hardware = HardwareMode.Nvenc;
            hwSettings.HardwareFallback = true;
            using (var sched = new BatchScheduler(paths, hwSettings))
            {
                sched.EnqueueFiles(new[] { baseVideo });
                sched.Start();
                await WaitFinishedAsync(sched);
                var job = sched.Jobs.First();
                var log = job.GetLogText();
                var codec = await ProbeCodecAsync(paths, job.OutputPath);
                report.AppendLine($"HW_FALLBACK stage={job.Stage} fallback_logged={log.Contains("回退")} codec={codec} " +
                                  $"size={(File.Exists(job.OutputPath) ? new FileInfo(job.OutputPath).Length : 0)}");
                if (job.Stage != JobStage.Completed || !log.Contains("回退") || codec != "h264")
                    throw new InvalidOperationException("NVENC 不可用时未自动回退到 libx264：" + job.ErrorMessage);
            }

            // 关闭回退时应明确失败、给出中文提示且不拖垮其他任务
            var noFallback = NewSettings(outDir, "{name}_nofb");
            noFallback.Hardware = HardwareMode.Nvenc;
            noFallback.HardwareFallback = false;
            using (var sched = new BatchScheduler(paths, noFallback))
            {
                sched.EnqueueFiles(new[] { baseVideo });
                sched.Start();
                await WaitFinishedAsync(sched);
                var job = sched.Jobs.First();
                report.AppendLine($"HW_NO_FALLBACK stage={job.Stage} error={job.ErrorMessage.Replace('\n', ' ')}");
                if (job.Stage != JobStage.Failed)
                    throw new InvalidOperationException("关闭回退后 NVENC 失败未被正确标记");
                if (!job.ErrorMessage.Contains("硬件编码", StringComparison.Ordinal))
                    throw new InvalidOperationException("硬件编码不可用时未给出中文提示：" + job.ErrorMessage);
            }

            // --- 2. 构造真实 1080p PGS 位图字幕轨 ---
            // FFmpeg 的 PGS 段类型：0x14=PDS 0x15=ODS 0x16=PCS 0x17=WDS 0x80=END
            // sup demuxer 每段一个包，END 段需带 1 字节负载（包 >= 4 字节）才会触发 display_end_segment。
            var sup = Path.Combine(temp, "bitmap.sup");
            File.WriteAllBytes(sup, BuildMinimalPgs(1920, 1080));
            var pgsMkv = Path.Combine(temp, "pgs1080.mkv");
            await RunFfmpegAsync(paths.FfmpegPath,
                $"-hide_banner -loglevel error -y -f lavfi -i testsrc=duration=4:size=1920x1080:rate=25 " +
                $"-f lavfi -i sine=frequency=440:duration=4 -f sup -i \"{sup}\" " +
                $"-map 0:v:0 -map 1:a:0 -map 2:s:0 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac -c:s copy -t 4",
                pgsMkv, temp);

            var probe = new MediaProbeService(paths.FfprobePath);
            var info = await probe.ProbeAsync(pgsMkv, CancellationToken.None);
            var track = info.SubtitleTracks.FirstOrDefault();
            report.AppendLine($"PGS_TRACK codec={track?.Codec} is_text={track?.IsText} " +
                              $"duration={info.DurationSeconds:F2} size={new FileInfo(pgsMkv).Length}");
            if (track is null || track.IsText || !track.Codec.Contains("pgs", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("未生成真实位图字幕轨");

            // --- 3. 位图字幕 + 缩放：滤镜链必须先 overlay 再 scale（否则字幕错位/被裁）---
            var (_, chain, map) = SubtitleFilterBuilder.Build(
                new SubtitlePlan { Mode = SubtitleMode.EmbeddedBurn, EmbeddedTrackIndex = 0, IsBitmap = true },
                "input.mkv", "scale=-2:720");
            var overlayAt = chain?.IndexOf("overlay", StringComparison.Ordinal) ?? -1;
            var scaleAt = chain?.IndexOf("scale", StringComparison.Ordinal) ?? -1;
            report.AppendLine($"BITMAP_SCALE_FILTER {chain} map={map}");
            if (chain is null || map != "[v]" || overlayAt < 0 || scaleAt < 0 || overlayAt > scaleAt)
                throw new InvalidOperationException("位图字幕滤镜顺序错误：必须先 overlay 再 scale");

            // --- 4. 原始分辨率位图直压：画面底部必须出现字幕像素（与同参数无字幕输出对比）---
            var style = new SubtitleStyle { FontName = "Microsoft YaHei", FontSize = 48 };
            var nativeControl = await RunJobAsync(paths, pgsMkv, NewSettings(outDir, "{name}_ctrl"), null);
            var nativeJob = await BurnBitmapAsync(paths, pgsMkv, NewSettings(outDir, "{name}_burn"), style);
            var nativeOut = nativeJob.OutputPath;
            var nativePng = Path.Combine(temp, "ctrl_1080.png");
            var nativeBurnPng = Path.Combine(temp, "burn_1080.png");
            await RunFfmpegAsync(paths.FfmpegPath, $"-ss 2.0 -i \"{nativeControl}\" -frames:v 1 -y", nativePng, temp);
            await RunFfmpegAsync(paths.FfmpegPath, $"-ss 2.0 -i \"{nativeOut}\" -frames:v 1 -y", nativeBurnPng, temp);
            var nativeDiff = CompareFrameRegions(nativePng, nativeBurnPng);
            var nativeProbe = await probe.ProbeAsync(nativeOut, CancellationToken.None);
            report.AppendLine($"BITMAP_BURN_ORIGINAL height={nativeProbe.Height} top_diff={nativeDiff.Top} " +
                              $"bottom_diff={nativeDiff.Bottom} in_size={new FileInfo(pgsMkv).Length} " +
                              $"out_size={new FileInfo(nativeOut).Length}");
            if (nativeDiff.Bottom < 5000 || nativeDiff.Bottom < nativeDiff.Top * 3)
                throw new InvalidOperationException(
                    $"原始分辨率位图字幕未烧录到画面底部（top={nativeDiff.Top} bottom={nativeDiff.Bottom}）");

            // --- 5. 1080p → 720p 位图直压：缩小后字幕仍完整可见 ---
            var scaledControlSettings = NewSettings(outDir, "{name}_ctrl720");
            scaledControlSettings.Resolution = ResolutionMode.P720;
            var scaledControl = await RunJobAsync(paths, pgsMkv, scaledControlSettings, null);
            var scaledSettings = NewSettings(outDir, "{name}_burn720");
            scaledSettings.Resolution = ResolutionMode.P720;
            var scaledJob = await BurnBitmapAsync(paths, pgsMkv, scaledSettings, style);
            var scaledOut = scaledJob.OutputPath;
            var scaledPng = Path.Combine(temp, "ctrl_720.png");
            var scaledBurnPng = Path.Combine(temp, "burn_720.png");
            await RunFfmpegAsync(paths.FfmpegPath, $"-ss 2.0 -i \"{scaledControl}\" -frames:v 1 -y", scaledPng, temp);
            await RunFfmpegAsync(paths.FfmpegPath, $"-ss 2.0 -i \"{scaledOut}\" -frames:v 1 -y", scaledBurnPng, temp);
            var scaledDiff = CompareFrameRegions(scaledPng, scaledBurnPng);
            var scaledProbe = await probe.ProbeAsync(scaledOut, CancellationToken.None);
            report.AppendLine($"BITMAP_BURN_P720 width={scaledProbe.Width} height={scaledProbe.Height} " +
                              $"top_diff={scaledDiff.Top} bottom_diff={scaledDiff.Bottom} out_size={new FileInfo(scaledOut).Length}");
            if (scaledProbe.Height != 720)
                throw new InvalidOperationException($"720p 输出高度异常：{scaledProbe.Height}");
            if (scaledDiff.Bottom < 2000 || scaledDiff.Bottom < scaledDiff.Top * 3)
                throw new InvalidOperationException(
                    $"缩小到 720p 后位图字幕未正确烧录（top={scaledDiff.Top} bottom={scaledDiff.Bottom}）");

            report.AppendLine("SELFTEST5 PASS");
            ok = true;
        }
        catch (Exception ex)
        {
            report.AppendLine("SELFTEST5 ERROR: " + ex);
        }
        finally
        {
            File.WriteAllText(ReportPath, report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            System.Windows.Application.Current.Shutdown(Environment.ExitCode);
        }
    }

    private static async Task<JobItem> BurnBitmapAsync(
        RuntimePaths paths, string input, AppSettings settings, SubtitleStyle style)
    {
        using var sched = new BatchScheduler(paths, settings);
        sched.EnqueueFiles(new[] { input });
        var job = sched.Jobs.First();
        job.SubtitleOverride = new SubtitleOptions
        {
            Mode = SubtitleMode.EmbeddedBurn,
            EmbeddedTrackIndex = 0,
            Style = style
        };
        sched.Start();
        await WaitFinishedAsync(sched);
        var log = job.GetLogText();
        if (job.Stage != JobStage.Completed)
            throw new InvalidOperationException($"位图字幕压制失败：{job.ErrorMessage}\n{log}");
        if (!log.Contains("overlay", StringComparison.OrdinalIgnoreCase) &&
            !log.Contains("位图", StringComparison.Ordinal))
            throw new InvalidOperationException("位图字幕未走 overlay 直压路径");
        return job;
    }

    /// <summary>跑一个任务（options 为 null 表示不处理字幕），返回成功完成的任务。</summary>
    private static async Task<string> RunJobAsync(
        RuntimePaths paths, string input, AppSettings settings, SubtitleOptions? options)
    {
        using var sched = new BatchScheduler(paths, settings);
        sched.EnqueueFiles(new[] { input });
        var job = sched.Jobs.First();
        if (options is not null) job.SubtitleOverride = options;
        sched.Start();
        await WaitFinishedAsync(sched);
        if (job.Stage != JobStage.Completed)
            throw new InvalidOperationException($"压制失败：{job.ErrorMessage}\n{job.GetLogText()}");
        return job.OutputPath;
    }

    private static AppSettings NewSettings(string outDir, string template) => new()
    {
        OutputFormat = OutputFormat.Mp4H264,
        Quality = QualityPreset.Balanced,
        Hardware = HardwareMode.Software,
        Resolution = ResolutionMode.Original,
        Concurrency = 1,
        OutputDirectory = outDir,
        FileNameTemplate = template,
        Collision = CollisionMode.Overwrite,
        HardwareFallback = true
    };

    private static async Task WaitFinishedAsync(BatchScheduler scheduler)
    {
        var sw = Stopwatch.StartNew();
        while (scheduler.Jobs.Any(j => !j.IsFinished) && sw.Elapsed < TimeSpan.FromMinutes(3))
            await Task.Delay(300);
    }

    private static async Task<string> ProbeCodecAsync(RuntimePaths paths, string file)
    {
        if (!File.Exists(file)) return "";
        var psi = new ProcessStartInfo(paths.FfprobePath,
            $"-v error -select_streams v:0 -show_entries stream=codec_name -of default=nw=1:nk=1 \"{file}\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        var text = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        return text.Trim();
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

    /// <summary>比较两帧画面顶部（55% 以上）与底部（62% 以下）的强差异像素数，用于判断字幕是否烧在画面下部。</summary>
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

    /// <summary>生成最小合法 HDMV PGS 显示集（400x60 白色块，贴在画面下部），用于构造真实位图字幕轨。</summary>
    private static byte[] BuildMinimalPgs(int width, int height)
    {
        const int pts = 90000; // 90kHz → 1s
        const int blockWidth = 400, blockHeight = 60;
        var objX = (width - blockWidth) / 2;
        var objY = height - 140;

        var rle = new List<byte>();
        for (var i = 0; i < blockHeight; i++)
        {
            rle.AddRange(new byte[] { 0x00, 0xC1, 0x90, 0x01 }); // 400 像素 color=1
            rle.AddRange(new byte[] { 0x00, 0x00 });              // 换行
        }

        var pcs = new List<byte>();
        pcs.AddRange(Be16(width)); pcs.AddRange(Be16(height));
        pcs.Add(0x10);                    // frame rate
        pcs.AddRange(Be16(0));            // composition number
        pcs.Add(0x00);                    // composition state: normal
        pcs.Add(0x00);                    // palette update flag
        pcs.Add(0x00);                    // palette id
        pcs.Add(0x01);                    // 1 object
        pcs.AddRange(Be16(0)); pcs.Add(0x00); pcs.Add(0x00);
        pcs.AddRange(Be16(objX)); pcs.AddRange(Be16(objY));

        var wds = new List<byte> { 0x01, 0x00 };
        wds.AddRange(Be16(objX)); wds.AddRange(Be16(objY));
        wds.AddRange(Be16(blockWidth)); wds.AddRange(Be16(blockHeight));

        var pds = new List<byte> { 0x00, 0x00, 0x00, 0x10, 0x80, 0x80, 0x00, 0x01, 0xEB, 0x80, 0x80, 0xFF };

        var ods = new List<byte>();
        ods.AddRange(Be16(0)); ods.Add(0x00); ods.Add(0xC0);
        var dataLen = rle.Count + 4;
        ods.Add((byte)(dataLen >> 16)); ods.Add((byte)(dataLen >> 8)); ods.Add((byte)dataLen);
        ods.AddRange(Be16(blockWidth)); ods.AddRange(Be16(blockHeight));
        ods.AddRange(rle);

        var bytes = new List<byte>();
        void Segment(byte type, List<byte> payload)
        {
            bytes.AddRange(new byte[] { (byte)'P', (byte)'G' });
            bytes.AddRange(Be32(pts)); bytes.AddRange(Be32(0));
            bytes.Add(type);
            bytes.AddRange(Be16(payload.Count));
            bytes.AddRange(payload);
        }
        Segment(0x16, pcs);   // PCS
        Segment(0x17, wds);   // WDS
        Segment(0x14, pds);    // PDS
        Segment(0x15, ods);    // ODS
        Segment(0x80, new List<byte> { 0x00 }); // END（带 1 字节负载）
        return bytes.ToArray();
    }

    private static byte[] Be16(int v) => new[] { (byte)(v >> 8), (byte)v };
    private static byte[] Be32(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
}
