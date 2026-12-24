using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using Microsoft.Win32;

namespace VideoSubtitleStudio;

public sealed partial class AboutWindow : Window
{
    private sealed record ComponentInfo(string Name, string Purpose, string License, string Source);

    private string _licenseText = string.Empty;

    public AboutWindow()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"版本 {version} · .NET 8 WPF 单文件版 · 内嵌 FFmpeg 引擎";

        ComponentsGrid.ItemsSource = new List<ComponentInfo>
        {
            new("FFmpeg (ffmpeg.exe / ffprobe.exe)", "媒体探测、格式转换、字幕压制", "GPL v3", "https://ffmpeg.org/download.html"),
            new("libx264", "H.264 视频编码", "GPL v2+", "https://code.videolan.org/videolan/x264.git"),
            new("libass", "ASS/SRT 字幕渲染", "ISC / MIT", "https://github.com/libass/libass"),
            new("SQLite (Microsoft.Data.Sqlite + SQLitePCLRaw)", "翻译缓存与断点续翻", "Public Domain / MIT", "https://www.sqlite.org/"),
            new("System.Text.Encoding.CodePages", "GBK / BIG5 / Shift_JIS 字幕编码识别", "MIT", "https://github.com/dotnet/runtime"),
            new("System.Security.Cryptography.ProtectedData", "Windows DPAPI 加密 API Key", "MIT", "https://github.com/dotnet/runtime"),
            new(".NET 8 / WPF", "应用运行时与桌面界面", "MIT", "https://github.com/dotnet/runtime")
        };

        var asm = Assembly.GetExecutingAssembly();
        using (var stream = asm.GetManifestResourceStream("Embedded.GPL-3.0.txt"))
        {
            if (stream is not null)
            {
                using var reader = new StreamReader(stream);
                _licenseText = reader.ReadToEnd();
            }
        }
        LicenseBox.Text = string.IsNullOrEmpty(_licenseText)
            ? "未能加载内嵌许可证文本，请访问 https://www.gnu.org/licenses/gpl-3.0.html"
            : _licenseText;
    }

    private void SaveLicense_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            FileName = "GPL-3.0.txt",
            Filter = "文本文件|*.txt",
            Title = "保存 GNU GPL v3 许可证全文"
        };
        if (dlg.ShowDialog() == true)
        {
            File.WriteAllText(dlg.FileName, _licenseText);
            MessageBox.Show("许可证文本已保存", "关于", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void CopyNotice_Click(object sender, RoutedEventArgs e)
    {
        var notice =
            "视频字幕批量工作台 0.2.0\n" +
            "本软件内嵌 FFmpeg（GPL v3 构建，含 libx264、libass）与 SQLite 等开源组件。\n" +
            "FFmpeg 源码获取：https://ffmpeg.org/download.html / https://git.ffmpeg.org/ffmpeg.git\n" +
            "GNU GPL v3 全文：https://www.gnu.org/licenses/gpl-3.0.html\n" +
            "分发本软件时须随附 GPL v3 许可证全文并保留本声明。";
        Clipboard.SetText(notice);
        MessageBox.Show("合规声明已复制到剪贴板", "关于", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
