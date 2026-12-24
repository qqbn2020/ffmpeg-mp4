using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

public sealed class MediaProbeService
{
    private readonly string _ffprobePath;
    private static readonly HashSet<string> BitmapSubtitleCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "pgs", "hdmv_pgs_subtitle", "dvd_subtitle", "xsub", "dvb_subtitle", "dvb_teletext"
    };

    public MediaProbeService(string ffprobePath) => _ffprobePath = ffprobePath;

    public async Task<MediaInfo> ProbeAsync(string filePath, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _ffprobePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-print_format");
        psi.ArgumentList.Add("json");
        psi.ArgumentList.Add("-show_format");
        psi.ArgumentList.Add("-show_streams");
        psi.ArgumentList.Add(filePath);

        using var process = new Process { StartInfo = psi };
        if (!process.Start()) throw new InvalidOperationException("无法启动内置 ffprobe");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        if (process.ExitCode != 0)
            throw new InvalidOperationException(ClassifyError(stderr, "无法探测媒体流（文件可能损坏或格式不受支持）"));

        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        var info = new MediaInfo
        {
            FileSizeBytes = new FileInfo(filePath).Length
        };

        if (root.TryGetProperty("format", out var format) &&
            format.TryGetProperty("duration", out var dur) &&
            double.TryParse(dur.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            info.DurationSeconds = seconds;
        }

        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                var type = s.TryGetProperty("codec_type", out var t) ? t.GetString() : null;
                var codec = s.TryGetProperty("codec_name", out var c) ? c.GetString() ?? "" : "";

                if (type == "video" && info.Width == 0)
                {
                    info.VideoCodec = codec;
                    if (s.TryGetProperty("width", out var w)) info.Width = w.GetInt32();
                    if (s.TryGetProperty("height", out var h)) info.Height = h.GetInt32();
                    if (info.DurationSeconds <= 0 && s.TryGetProperty("duration", out var sd) &&
                        double.TryParse(sd.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var vs))
                        info.DurationSeconds = vs;
                }
                else if (type == "audio")
                {
                    var audio = new AudioTrack
                    {
                        Index = s.TryGetProperty("index", out var aidx) ? aidx.GetInt32() : 0,
                        Codec = codec,
                        Channels = s.TryGetProperty("channels", out var ch) ? ch.GetInt32() : 0
                    };
                    if (s.TryGetProperty("bit_rate", out var br) &&
                        long.TryParse(br.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var brv))
                        audio.BitRate = brv;
                    if (s.TryGetProperty("tags", out var atags))
                    {
                        if (atags.TryGetProperty("language", out var alang)) audio.Language = alang.GetString() ?? "";
                        if (atags.TryGetProperty("title", out var atitle)) audio.Title = atitle.GetString() ?? "";
                    }
                    if (s.TryGetProperty("disposition", out var adisp) &&
                        adisp.TryGetProperty("default", out var ad)) audio.IsDefault = ad.GetInt32() != 0;
                    info.AudioTracks.Add(audio);
                    if (string.IsNullOrEmpty(info.AudioCodec)) info.AudioCodec = codec;
                }
                else if (type == "subtitle")
                {
                    var track = new SubtitleTrack
                    {
                        Index = s.TryGetProperty("index", out var idx) ? idx.GetInt32() : 0,
                        Codec = codec,
                        IsText = !BitmapSubtitleCodecs.Contains(codec)
                    };
                    if (s.TryGetProperty("tags", out var tags))
                    {
                        if (tags.TryGetProperty("language", out var lang)) track.Language = lang.GetString() ?? "";
                        if (tags.TryGetProperty("title", out var title)) track.Title = title.GetString() ?? "";
                    }
                    if (s.TryGetProperty("disposition", out var disp))
                    {
                        if (disp.TryGetProperty("forced", out var f)) track.IsForced = f.GetInt32() != 0;
                        if (disp.TryGetProperty("default", out var d)) track.IsDefault = d.GetInt32() != 0;
                    }
                    info.SubtitleTracks.Add(track);
                }
            }
        }

        if (string.IsNullOrEmpty(info.VideoCodec))
            throw new InvalidOperationException("文件中未找到视频流");

        return info;
    }

    public static string ClassifyError(string raw, string fallback)
    {
        var text = raw.Trim();
        if (string.IsNullOrWhiteSpace(text)) return fallback;

        // 先把最常见的英文原句翻译成用户能看懂的提示，其余再退回原始错误行
        var friendly = TranslateKnownError(text);
        if (friendly is not null) return friendly;

        var last = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .TakeLast(3)
            .Select(x => x.Trim())
            .Where(x => !x.StartsWith("In file", StringComparison.OrdinalIgnoreCase))
            .LastOrDefault();
        return string.IsNullOrWhiteSpace(last) ? fallback : last;
    }

    private static string? TranslateKnownError(string text)
    {
        // 硬件编码不可用（NVIDIA / AMD）——显卡、驱动或编码器不支持
        if (Regex.IsMatch(text,
                @"Cannot load nvcuda|Cannot load nvEncodeAPI|OpenEncodeSessionEx failed|No capable devices found|" +
                @"InitializeEncoder failed|nvenc.*(not (available|supported|found))|" +
                @"CreateComponent\(AMFVideoEncoder|amf.*(not (available|supported|found)|failed to (create|initialize))",
                RegexOptions.IgnoreCase))
            return "当前显卡或驱动不支持所选硬件编码（NVENC / AMF），请改用软件编码（libx264 / libx265），" +
                   "或在设置中开启「硬件编码不可用时自动回退」";

        // 编码器完全没输出：通常是编码器初始化失败或滤镜链没有帧
        if (Regex.IsMatch(text, @"Nothing was written into output file", RegexOptions.IgnoreCase))
            return "编码没有产出任何画面数据，通常是硬件编码器不可用或滤镜链无输出；请改用软件编码后重试";

        // 磁盘空间 / 权限
        if (Regex.IsMatch(text, @"No space left on device", RegexOptions.IgnoreCase))
            return "磁盘空间不足，请清理输出目录后重试";
        if (Regex.IsMatch(text, @"Permission denied|Access is denied", RegexOptions.IgnoreCase))
            return "没有写入权限，请检查输出目录是否可写或文件是否被其他程序占用";

        // 输入文件
        if (Regex.IsMatch(text, @"Invalid data found when processing input|moov atom not found",
                RegexOptions.IgnoreCase))
            return "视频文件损坏或格式不受支持（可能未完整下载）";

        return null;
    }
}
