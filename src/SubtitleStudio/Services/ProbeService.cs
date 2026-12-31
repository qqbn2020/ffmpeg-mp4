using System.Text.Json;
using SubtitleStudio.Models;

namespace SubtitleStudio.Services;

public sealed class ProbeService
{
    private readonly ToolPaths _tools;

    public ProbeService(ToolPaths tools) => _tools = tools;

    public async Task<MediaInfo> ProbeAsync(string file, CancellationToken ct)
    {
        var info = new MediaInfo();
        if (!_tools.HasFfprobe)
        {
            info.Error = "未找到 ffprobe.exe";
            return info;
        }

        var args = new[]
        {
            "-v", "error",
            "-print_format", "json",
            "-show_format",
            "-show_streams",
            file,
        };

        var r = await ProcessEx.CaptureAsync(_tools.Ffprobe, args, ct).ConfigureAwait(false);
        if (r.Code != 0 || string.IsNullOrWhiteSpace(r.StdOut))
        {
            info.Error = string.IsNullOrWhiteSpace(r.StdErr) ? $"ffprobe 返回码 {r.Code}" : r.StdErr.Trim();
            return info;
        }

        try
        {
            var data = JsonSerializer.Deserialize<ProbeJson>(r.StdOut,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (data == null) { info.Error = "ffprobe 输出解析失败"; return info; }

            double dur = 0;
            if (double.TryParse(data.format?.duration, out var d)) dur = d;

            foreach (var s in data.streams)
            {
                switch (s.codec_type)
                {
                    case "video":
                        if (info.Width == 0 && s.width.HasValue)
                        {
                            info.Width = s.width.Value;
                            info.Height = s.height ?? 0;
                            info.VideoCodec = s.codec_name ?? "";
                            info.VideoIndex = s.index;
                        }
                        break;
                    case "audio":
                        info.Audios.Add(new AudioTrack
                        {
                            Index = s.index,
                            Codec = s.codec_name ?? "",
                            Channels = s.channels ?? 0,
                            Language = Tag(s, "language"),
                        });
                        break;
                    case "subtitle":
                    case "data":
                        if (s.codec_type == "subtitle")
                        {
                            info.Subtitles.Add(new SubtitleTrack
                            {
                                Index = s.index,
                                Codec = s.codec_name ?? "",
                                Language = string.IsNullOrWhiteSpace(Tag(s, "language")) ? "unknown" : Tag(s, "language"),
                                Title = Tag(s, "title"),
                            });
                        }
                        break;
                }
            }

            // 部分 mkv 的 duration 落在流上
            if (dur <= 0)
            {
                var v = data.streams.FirstOrDefault(x => x.codec_type == "video");
                _ = v;
            }

            info.DurationSec = dur;
            info.Ok = true;
            return info;
        }
        catch (Exception ex)
        {
            info.Error = "解析 ffprobe JSON 失败：" + ex.Message;
            return info;
        }
    }

    private static string Tag(ProbeJson.Stream s, string key)
    {
        if (s.tags != null && s.tags.TryGetValue(key, out var v)) return v ?? "";
        return "";
    }
}
