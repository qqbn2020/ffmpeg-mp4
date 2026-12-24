using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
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
                else if (type == "audio" && string.IsNullOrEmpty(info.AudioCodec))
                {
                    info.AudioCodec = codec;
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
        var last = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .TakeLast(3)
            .Select(x => x.Trim())
            .Where(x => !x.StartsWith("In file", StringComparison.OrdinalIgnoreCase))
            .LastOrDefault();
        return string.IsNullOrWhiteSpace(last) ? fallback : last;
    }
}
