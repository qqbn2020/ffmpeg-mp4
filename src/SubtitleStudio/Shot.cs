using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SubtitleStudio;

/// <summary>
/// 界面自检截图：SubtitleStudio.exe --shot &lt;目录&gt; [--demo 视频目录] [--dark]
/// 直接把窗口绘制成 PNG，方便在没有桌面控制能力的环境里核对 UI 效果。
/// </summary>
public static class Shot
{
    public static void Save(Window w, string path)
    {
        var dpi = VisualTreeHelper.GetDpi(w);
        int px = Math.Max(1, (int)Math.Round(w.ActualWidth * dpi.DpiScaleX));
        int py = Math.Max(1, (int)Math.Round(w.ActualHeight * dpi.DpiScaleY));

        var rtb = new RenderTargetBitmap(px, py, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(w);

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
