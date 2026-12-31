using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using SubtitleStudio.Models;
using SubtitleStudio.ViewModels;

namespace SubtitleStudio;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _s;

    public SettingsWindow(AppSettings settings)
    {
        _s = settings;
        InitializeComponent();

        DataContext = _s;

        Bind(FmtBox, MainViewModel.Formats, nameof(AppSettings.TargetFormat));
        Bind(CodecBox, MainViewModel.Codecs, nameof(AppSettings.VideoCodec));
        Bind(PresetBox, MainViewModel.Presets, nameof(AppSettings.EncodePreset));
        Bind(EngineBox, MainViewModel.Engines, nameof(AppSettings.TranslateEngine));
        Bind(AfterBox, MainViewModel.AfterDoneOptions, nameof(AppSettings.AfterDone));
    }

    private static void Bind(System.Windows.Controls.ComboBox box, System.Collections.IEnumerable items, string path)
    {
        box.ItemsSource = items;
        box.SetBinding(System.Windows.Controls.ComboBox.SelectedItemProperty, new Binding(path));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = _s.DarkTheme ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            int round = 2;
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            int backdrop = 3;
            if (DwmSetWindowAttribute(hwnd, 38, ref backdrop, sizeof(int)) == 0)
                Root.Background = Brushes.Transparent;
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void OnBrowseExe(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择程序",
            Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog() != true) return;

        var tag = (sender as FrameworkElement)?.Tag as string;
        switch (tag)
        {
            case "ffmpeg": _s.FfmpegPath = dlg.FileName; break;
            case "ffprobe": _s.FfprobePath = dlg.FileName; break;
            case "opencc": _s.OpenccPath = dlg.FileName; break;
            case "t2s": _s.OpenccConfig = dlg.FileName; break;
        }
    }

    private void OnBrowseDir(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择目录" };
        if (dlg.ShowDialog() == true) _s.OutputDir = dlg.FolderName;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        _s.Save();
        Close();
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        _s.Save();
        Close();
    }
}
