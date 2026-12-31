namespace SubtitleStudio.Services;

/// <summary>抽一帧当封面，列表卡片用。失败静默，不阻塞主流程。</summary>
public sealed class ThumbnailService
{
    private static readonly Dictionary<string, string> Done = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    private static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SubtitleStudio", "thumbs");

    public async Task<string?> GetAsync(string ffmpeg, string video, double durationSec, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) return null;

        long stamp = 0;
        try { stamp = new FileInfo(video).LastWriteTimeUtc.Ticks; } catch { }
        var key = video + "|" + stamp;

        lock (Gate) if (Done.TryGetValue(key, out var hit)) return hit;

        try
        {
            Directory.CreateDirectory(Dir);
            var outPng = Path.Combine(Dir, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key))) + ".jpg");
            if (File.Exists(outPng))
            {
                Remember(key, outPng);
                return outPng;
            }

            double ss = durationSec > 30 ? durationSec * 0.1 : 1;
            var r = await ProcessEx.CaptureAsync(ffmpeg, new[]
            {
                "-y", "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", ss.ToString("0.###"),
                "-i", video, "-frames:v", "1",
                "-vf", "scale=240:-2", "-q:v", "5", outPng,
            }, ct).ConfigureAwait(false);

            if (r.Code == 0 && File.Exists(outPng))
            {
                Remember(key, outPng);
                return outPng;
            }
        }
        catch { }
        return null;
    }

    private static void Remember(string key, string path)
    {
        lock (Gate) Done[key] = path;
    }
}
