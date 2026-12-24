using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using SharpCompress.Compressors.Xz;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

public sealed record RuntimePaths(string FfmpegPath, string FfprobePath, string RuntimeDirectory);

/// <summary>
/// 将 ffmpeg / ffprobe 以 LZMA2 压缩的合并资源内嵌在单 exe 中，首次运行自释放到 %LOCALAPPDATA%，后续复用。
/// 资源格式：XZ([u32 大端长度][ffmpeg.exe][u32 大端长度][ffprobe.exe])。
/// 释放目录名取资源内容哈希，换引擎后老目录自动失效，不会误用旧版本。
/// </summary>
public static class EmbeddedRuntime
{
    private const string BundleResource = "Embedded.engine.bin.xz";

    private static readonly SemaphoreSlim ExtractLock = new(1, 1);
    private static RuntimePaths? _cached;
    private static string? _versionTag;

    public static string RuntimeRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VideoSubtitleStudio", "runtime", VersionTag);

    /// <summary>引擎版本目录名 = "engine-" + 内嵌资源 SHA256 前 12 位（首次访问时计算一次）。</summary>
    private static string VersionTag
    {
        get
        {
            if (_versionTag is not null) return _versionTag;
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(BundleResource)
                ?? throw new InvalidOperationException($"内置资源缺失：{BundleResource}");
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(stream);
            _versionTag = "engine-" + Convert.ToHexString(hash)[..12].ToLowerInvariant();
            return _versionTag;
        }
    }

    public static RuntimePaths? Current => _cached;

    public static async Task<RuntimePaths> EnsureExtractedAsync(IProgress<string>? progress = null)
    {
        // 允许用户指定外部 FFmpeg 目录（想换更新版 NVENC/编解码器时用）
        var custom = AppSettings.Load().FfmpegDirectory;
        if (!string.IsNullOrWhiteSpace(custom))
        {
            var customFfmpeg = Path.Combine(custom, "ffmpeg.exe");
            var customFfprobe = Path.Combine(custom, "ffprobe.exe");
            if (File.Exists(customFfmpeg) && File.Exists(customFfprobe))
            {
                _cached = new RuntimePaths(customFfmpeg, customFfprobe, custom);
                return _cached;
            }
        }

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
            var assembly = Assembly.GetExecutingAssembly();
            await using var resource = assembly.GetManifestResourceStream(BundleResource)
                ?? throw new InvalidOperationException($"内置资源缺失：{BundleResource}");
            await using var xz = new XZStream(resource);
            await ExtractMemberAsync(xz, ffmpeg, "ffmpeg", progress);
            await ExtractMemberAsync(xz, ffprobe, "ffprobe", progress);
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

    private static async Task ExtractMemberAsync(Stream source, string targetPath, string label, IProgress<string>? progress)
    {
        // 4 字节大端长度
        var header = new byte[4];
        if (!await ReadExactlyAsync(source, header))
            throw new InvalidOperationException("内置引擎数据不完整（缺少长度头）");
        var length = ((long)header[0] << 24) | ((long)header[1] << 16) | ((long)header[2] << 8) | header[3];
        if (length < 1024 * 1024 || length > 1024L * 1024 * 1024)
            throw new InvalidOperationException($"内置引擎数据异常：{label} 长度 {length}");

        var tempPath = targetPath + ".tmp";
        try
        {
            await using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, true))
            {
                var buffer = new byte[1024 * 1024];
                long total = 0;
                while (total < length)
                {
                    var want = (int)Math.Min(buffer.Length, length - total);
                    var read = await source.ReadAsync(buffer.AsMemory(0, want));
                    if (read == 0) throw new InvalidOperationException($"内置引擎数据被截断：{label}");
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

    private static async Task<bool> ReadExactlyAsync(Stream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset));
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    public static void OpenRuntimeFolder()
    {
        if (Directory.Exists(RuntimeRoot))
            Process.Start(new ProcessStartInfo { FileName = RuntimeRoot, UseShellExecute = true });
    }
}
