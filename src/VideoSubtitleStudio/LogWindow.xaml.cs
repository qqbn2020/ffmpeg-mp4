using System.Windows;

namespace VideoSubtitleStudio;

public partial class LogWindow : Window
{
    public LogWindow(string title, string log)
    {
        InitializeComponent();
        TitleText.Text = title;
        LogBox.Text = string.IsNullOrWhiteSpace(log) ? "暂无日志" : log;
        LogBox.ScrollToEnd();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        System.Windows.Clipboard.SetText(LogBox.Text);
        System.Windows.MessageBox.Show("日志已复制到剪贴板", "任务日志", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }
}
