using System.Diagnostics;
using System.Text;

namespace VideoSubtitleStudio.Services;

public sealed record EncoderProbe(string Key, string Label, bool Listed, bool Usable, string Detail)
{
    public string StateText => !Listed ? "未编译进引擎" : Usable ? "可用" : $"不可用（{Detail}）";
}

/// <summary>探测本机可用的硬件编码器：先看 ffmpeg -encoders 是否编入，再做 0.2 秒真实试编码确认驱动可用。</summary>
public static class EncoderCapabilities
{
    private static readonly (string Key, string Label)[] Targets =
    {
        ("h264_nvenc", "NVIDIA NVENC · H.264"),
        ("hevc_nvenc", "NVIDIA NVENC · H.265"),
        ("h264_amf", "AMD AMF · H.264"),
        ("h264_qsv", "Intel QSV · H.264")
    };

    private static List<EncoderProbe>? _cache;
    private static readonly SemaphoreSlim Lock = new(1, 1);

    public static async Task<List<EncoderProbe>> ProbeAsync(RuntimePaths paths, CancellationToken ct = default)
    {
        if (_cache is not null) return _cache;
        await Lock.WaitAsync(ct);
        try
        {
            if (_cache is not null) return _cache;
            var listed = await ListEncodersAsync(paths.FfmpegPath, ct);
            var results = new List<EncoderProbe>();
            foreach (var (key, label) in Targets)
            {
                if (!listed.Contains(key))
                {
                    results.Add(new EncoderProbe(key, label, false, false, "未编译"));
                    continue;
                }
                var (ok, detail) = await TestEncodeAsync(paths.FfmpegPath, key, ct);
                results.Add(new EncoderProbe(key, label, true, ok, detail));
            }
            _cache = results;
            return results;
        }
        finally
        {
            Lock.Release();
        }
    }

    /// <summary>一行摘要，给设置窗口/关于窗口显示</summary>
    public static string Describe(IEnumerable<EncoderProbe> probes)
    {
        var list = probes.ToList();
        var usable = list.Where(p => p.Usable).Select(p => p.Label.Split('·').Last().Trim()).Distinct().ToList();
        var gpu = list.Where(p => p.Usable).Select(p => p.Label.Split('·').First().Trim()).Distinct().ToList();
        if (gpu.Count == 0) return "本机未检测到可用硬件编码器，将使用软件编码（x264/x265）";
        return $"可用硬件编码：{string.Join(" / ", gpu)}（{string.Join("、", usable)}）";
    }

    private static async Task<HashSet<string>> ListEncodersAsync(string ffmpeg, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var psi = new ProcessStartInfo(ffmpeg, "-hide_banner -encoders")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            var text = await p.StandardOutput.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            foreach (var line in text.Split('\n'))
            {
                foreach (var (key, _) in Targets)
                    if (line.Contains(key, StringComparison.OrdinalIgnoreCase)) set.Add(key);
            }
        }
        catch
        {
            // 列不出来就当作没有硬件编码
        }
        return set;
    }

    private static async Task<(bool Ok, string Detail)> TestEncodeAsync(string ffmpeg, string encoder, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(ffmpeg,
                $"-hide_banner -loglevel error -y -f lavfi -i color=c=black:s=256x144:d=0.2 -c:v {encoder} -f null -")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true
            };
            using var p = Process.Start(psi)!;
            var errTask = p.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                await p.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { p.Kill(true); } catch { }
                return (false, "试编码超时");
            }
            var err = await errTask;
            if (p.ExitCode == 0) return (true, "试编码通过");
            return (false, Shorten(string.IsNullOrWhiteSpace(err) ? $"退出码 {p.ExitCode}" : err));
        }
        catch (Exception ex)
        {
            return (false, Shorten(ex.Message));
        }
    }

    private static string Shorten(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        if (line.Length > 80) line = line[..80] + "…";
        var cleaned = new StringBuilder(line);
        cleaned.Replace(Environment.NewLine, " ");
        return cleaned.ToString();
    }
}
