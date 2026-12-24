using System.Diagnostics;
using System.Windows;

namespace VideoSubtitleStudio;

public partial class LogWindow : Window
{
    private readonly string _log;

    public LogWindow(string title, string log)
    {
        InitializeComponent();
        TitleText.Text = title;
        _log = log ?? string.Empty;
        LogBox.Text = string.IsNullOrWhiteSpace(log) ? "暂无日志" : log;
        LogBox.ScrollToEnd();
        HelpText.Text = HasError ? "遇到报错？可以一键搜索这条错误的中文说明" : "";
    }

    private bool HasError =>
        _log.Contains("失败", StringComparison.Ordinal) ||
        _log.Contains("错误", StringComparison.Ordinal) ||
        _log.Contains("Error", StringComparison.OrdinalIgnoreCase);

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        System.Windows.Clipboard.SetText(LogBox.Text);
        System.Windows.MessageBox.Show("日志已复制到剪贴板", "任务日志", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }

    private void SearchError_Click(object sender, RoutedEventArgs e)
    {
        // 取最后一条含错误关键字的行，去掉时间戳后作为检索词
        var line = _log.Split('\n')
            .Select(l => l.Trim())
            .LastOrDefault(l => l.Contains("失败", StringComparison.Ordinal) ||
                                l.Contains("错误", StringComparison.Ordinal) ||
                                l.Contains("Error", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(line))
        {
            MessageBox.Show(this, "日志里没有找到明显的报错行。", "搜索错误", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (line.StartsWith('[') && line.Contains(']'))
            line = line[(line.IndexOf(']') + 1)..].Trim();
        if (line.Length > 180) line = line[..180];

        var query = Uri.EscapeDataString($"{line} ffmpeg");
        try
        {
            Process.Start(new ProcessStartInfo($"https://www.bing.com/search?q={query}") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法打开浏览器：" + ex.Message, "搜索错误", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
