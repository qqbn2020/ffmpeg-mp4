using System.IO.Compression;
using System.Reflection;

namespace SubtitleStudio.Services;

/// <summary>
/// 内置 FFmpeg：把 ffmpeg.exe / ffprobe.exe 以 Brotli 压缩形式嵌在 exe 里，
/// 首次运行时释放到 <c>%LOCALAPPDATA%\SubtitleStudio\bin\</c>，用户不需要自己装任何东西。
/// 构建期若 Assets 目录没有这些 .bin，就是普通瘦身版（继续走外部 tools 目录 / PATH）。
/// </summary>
public static class BundledTools
{
    /// <summary>释放目标目录。</summary>
    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SubtitleStudio", "bin");

    private static readonly (string Resource, string File)[] Items =
    {
        ("Assets.ffmpeg.bin", "ffmpeg.exe"),
        ("Assets.ffprobe.bin", "ffprobe.exe"),
    };

    private static readonly Assembly Asm = typeof(BundledTools).Assembly;

    /// <summary>这个 exe 是否带了内置引擎。</summary>
    public static bool HasPayload => Asm.GetManifestResourceInfo(Items[0].Resource) != null;

    /// <summary>已经释放过的文件路径（没有则返回 null），供 ToolPaths 直接取用。</summary>
    public static string? Existing(string file)
    {
        var p = Path.Combine(Dir, file);
        try { return File.Exists(p) && new FileInfo(p).Length > 1_000_000 ? p : null; }
        catch { return null; }
    }

    /// <summary>把内置引擎解压到本地目录，已存在则跳过。<paramref name="progress"/> 回报已写出的 MB 数。</summary>
    public static void Ensure(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!HasPayload) return;

        Directory.CreateDirectory(Dir);
        var buf = new byte[1 << 20];

        foreach (var (res, file) in Items)
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(Dir, file);
            if (Existing(file) != null) continue;

            var stream = Asm.GetManifestResourceStream(res)
                ?? throw new InvalidOperationException("内置引擎资源缺失：" + res);

            var tmp = target + ".tmp";
            long written = 0, nextReport = 32L << 20;

            using (stream)
            using (var br = new BrotliStream(stream, CompressionMode.Decompress))
            using (var outp = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, buf.Length))
            {
                int n;
                while ((n = br.Read(buf, 0, buf.Length)) > 0)
                {
                    outp.Write(buf, 0, n);
                    written += n;
                    if (written >= nextReport)
                    {
                        nextReport += 32L << 20;
                        progress?.Report($"{file} 已释放 {written >> 20} MB");
                    }
                }
                outp.Flush(true);
            }

            if (File.Exists(target)) File.Delete(target);
            File.Move(tmp, target);
            progress?.Report($"{file} 释放完成（{written >> 20} MB）");
        }
    }

    /// <summary>释放目录里的引擎是否已可用。</summary>
    public static bool Ready => Existing("ffmpeg.exe") != null && Existing("ffprobe.exe") != null;
}
