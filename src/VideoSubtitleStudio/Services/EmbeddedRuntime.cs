using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;

namespace VideoSubtitleStudio.Services;

public sealed record RuntimePaths(string FfmpegPath, string FfprobePath, string RuntimeDirectory);

/// <summary>
/// 将 ffmpeg / ffprobe 以 gzip 压缩资源内嵌在单 exe 中，首次运行自释放到 %LOCALAPPDATA%，后续复用。
/// </summary>
public static class EmbeddedRuntime
{
    private const string VersionTag = "v1-20240207";
    private const string FfmpegResource = "Embedded.ffmpeg.exe.gz";
    private const string FfprobeResource = "Embedded.ffprobe.exe.gz";

    private static readonly SemaphoreSlim ExtractLock = new(1, 1);
    private static RuntimePaths? _cached;

    public static string RuntimeRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VideoSubtitleStudio", "runtime", VersionTag);

    public static async Task<RuntimePaths> EnsureExtractedAsync(IProgress<string>? progress = null)
    {
        if (_cached is not null &&
            File.Exists(_cached.FfmpegPath) &&
            File.Exists(_cached.FfprobePath) &&
            File.Exists(Path.Combine(_cached.RuntimeDirectory, ".version")))
        {
            return _cached;
        }

        await ExtractLock.WaitAsync();
        try
        {
            Directory.CreateDirectory(RuntimeRoot);
            var marker = Path.Combine(RuntimeRoot, ".version");
            var ffmpeg = Path.Combine(RuntimeRoot, "ffmpeg.exe");
            var ffprobe = Path.Combine(RuntimeRoot, "ffprobe.exe");

            if (File.Exists(marker) && File.Exists(ffmpeg) && File.Exists(ffprobe) &&
                new FileInfo(ffmpeg).Length > 1024 * 1024 && new FileInfo(ffprobe).Length > 1024 * 1024)
            {
                _cached = new RuntimePaths(ffmpeg, ffprobe, RuntimeRoot);
                return _cached;
            }

            progress?.Report("正在初始化内置 FFmpeg 引擎（仅首次）...");
            await ExtractOneAsync(FfmpegResource, ffmpeg, "ffmpeg", progress);
            await ExtractOneAsync(FfprobeResource, ffprobe, "ffprobe", progress);
            File.WriteAllText(marker, VersionTag);

            _cached = new RuntimePaths(ffmpeg, ffprobe, RuntimeRoot);
            progress?.Report("内置引擎已就绪");
            return _cached;
        }
        finally
        {
            ExtractLock.Release();
        }
    }

    private static async Task ExtractOneAsync(string resourceName, string targetPath, string label, IProgress<string>? progress)
    {
        var assembly = Assembly.GetExecutingAssembly();
        await using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"内置资源缺失：{resourceName}");
        await using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        var tempPath = targetPath + ".tmp";

        try
        {
            await using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, true))
            {
                var buffer = new byte[1024 * 1024];
                long total = 0;
                int read;
                while ((read = await gzip.ReadAsync(buffer)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read));
                    total += read;
                    progress?.Report($"正在释放内置引擎：{label} ({total / (1024 * 1024)} MB)");
                }
                await output.FlushAsync();
            }

            if (File.Exists(targetPath)) File.Delete(targetPath);
            File.Move(tempPath, targetPath);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* 忽略临时文件清理失败 */ }
            }
        }
    }

    public static void OpenRuntimeFolder()
    {
        if (Directory.Exists(RuntimeRoot))
            Process.Start(new ProcessStartInfo { FileName = RuntimeRoot, UseShellExecute = true });
    }
}
