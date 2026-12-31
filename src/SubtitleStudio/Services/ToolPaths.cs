using SubtitleStudio.Models;

namespace SubtitleStudio.Services;

/// <summary>ffmpeg / ffprobe / OpenCC 的定位与自检。</summary>
public sealed class ToolPaths
{
    public string Ffmpeg { get; private set; } = "";
    public string Ffprobe { get; private set; } = "";
    public string Opencc { get; private set; } = "";
    public string OpenccConfig { get; private set; } = "";

    public bool HasFfmpeg => File.Exists(Ffmpeg);
    public bool HasFfprobe => File.Exists(Ffprobe);
    public bool HasOpencc => File.Exists(Opencc) && File.Exists(OpenccConfig);

    public static ToolPaths Resolve(AppSettings s)
    {
        var t = new ToolPaths();

        t.Ffmpeg = FirstValid(s.FfmpegPath, "ffmpeg.exe", Local("ffmpeg.exe"), Local("ffmpeg\\ffmpeg.exe"), Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"), BundledTools.Existing("ffmpeg.exe"));
        t.Ffprobe = FirstValid(s.FfprobePath, "ffprobe.exe", Local("ffprobe.exe"), Local("ffmpeg\\ffprobe.exe"), Path.Combine(AppContext.BaseDirectory, "ffprobe.exe"), BundledTools.Existing("ffprobe.exe"));
        t.Opencc = FirstValid(s.OpenccPath, "opencc.exe", Local("opencc.exe"), Local("OpenCC\\opencc.exe"), Path.Combine(AppContext.BaseDirectory, "opencc.exe"));
        t.OpenccConfig = FirstValid(s.OpenccConfig, Local("t2s.json"), Local("OpenCC\\t2s.json"), Path.Combine(AppContext.BaseDirectory, "t2s.json"));

        if (string.IsNullOrEmpty(t.Ffmpeg)) t.Ffmpeg = FromEnv("ffmpeg.exe") ?? "";
        if (string.IsNullOrEmpty(t.Ffprobe)) t.Ffprobe = FromEnv("ffprobe.exe") ?? "";

        return t;
    }

    /// <summary>随程序分发的 tools 目录；开发时也从工程往上找几级，避免反复拷贝上百 MB 的 ffmpeg。</summary>
    private static string Local(string name)
    {
        var dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            var hit = Path.Combine(dir, "tools", name);
            if (File.Exists(hit)) return hit;
            dir = Path.GetDirectoryName(dir);
        }
        return Path.Combine(AppContext.BaseDirectory, "tools", name);
    }

    private static string? FromEnv(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var f = Path.Combine(dir.Trim(), exe);
                if (File.Exists(f)) return f;
            }
            catch { }
        }
        return null;
    }

    private static string FirstValid(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (string.IsNullOrWhiteSpace(c)) continue;
            try { if (File.Exists(c)) return c; } catch { }
        }
        return "";
    }

    /// <summary>
    /// 先按常规顺序找；找不到且本 exe 内嵌了引擎，就解压内置版本再用（首次运行几秒，之后直接复用）。
    /// </summary>
    public static ToolPaths ResolveOrExtract(AppSettings s, IProgress<string>? progress = null)
    {
        var t = Resolve(s);
        if (t.HasFfmpeg && t.HasFfprobe) return t;
        if (!BundledTools.HasPayload) return t;

        progress?.Report("正在释放内置 FFmpeg…");
        BundledTools.Ensure(progress);
        return Resolve(s);
    }

    public string Describe()
    {
        string N(string p)
        {
            if (string.IsNullOrEmpty(p)) return "未找到";
            return p.StartsWith(BundledTools.Dir, StringComparison.OrdinalIgnoreCase) ? p + "（内置）" : p;
        }
        return $"ffmpeg: {N(Ffmpeg)}\nffprobe: {N(Ffprobe)}\nOpenCC: {(HasOpencc ? Opencc + " + t2s.json" : "未安装（默认走内置繁简词典，不需要它）")}";
    }
}
