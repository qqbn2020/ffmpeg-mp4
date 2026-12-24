using System.Runtime.InteropServices;

namespace VideoSubtitleStudio.Services;

/// <summary>
/// 为每个任务创建纯 ASCII 无空格的临时工作目录，并通过硬链接把输入文件映射为纯 ASCII 文件名，
/// 彻底规避 Windows 下 FFmpeg 字幕滤镜路径中的盘符冒号、中文与空格转义问题。
/// </summary>
public sealed class TempWorkspace : IDisposable
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    public string Path { get; }
    public string InputFileName { get; }
    public string InputPath => System.IO.Path.Combine(Path, InputFileName);
    public string AssPath => System.IO.Path.Combine(Path, "sub.ass");
    public string SrtPath => System.IO.Path.Combine(Path, "sub.srt");
    public string EmbeddedSrtPath => System.IO.Path.Combine(Path, "embedded.srt");
    public string TranslatedAssPath => System.IO.Path.Combine(Path, "translated.ass");
    public string TranslatedSrtPath => System.IO.Path.Combine(Path, "translated.srt");
    public string PreviewPath => System.IO.Path.Combine(Path, "preview.png");

    public TempWorkspace(string sourcePath)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vss-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);

        var ext = System.IO.Path.GetExtension(sourcePath);
        if (string.IsNullOrWhiteSpace(ext) || ext.Length > 8) ext = ".mp4";
        InputFileName = "input" + ext.ToLowerInvariant();

        var target = InputPath;
        if (!CreateHardLink(target, sourcePath, IntPtr.Zero))
        {
            // 跨卷或文件系统不支持硬链接时退化为符号链接 / 复制
            try
            {
                File.CreateSymbolicLink(target, sourcePath);
            }
            catch
            {
                File.Copy(sourcePath, target);
            }
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
        catch
        {
            // 文件可能仍被占用，交给系统临时目录清理
        }
    }
}
