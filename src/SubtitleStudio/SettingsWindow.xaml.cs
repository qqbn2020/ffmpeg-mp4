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
        BindChoice(AfterBox, MainViewModel.AfterDoneChoices, nameof(AppSettings.AfterDone));
        BindChoice(ResBox, ResolutionPresets.All, nameof(AppSettings.ResolutionPreset));
        BindChoice(TargetLangBox, LanguageCatalog.All, nameof(AppSettings.TargetLanguage), "Display");
        BindChoice(BiTopBox, LanguageCatalog.BilingualTops, nameof(AppSettings.BilingualTop));

        SourceInitialized += (_, _) => FitToWorkArea();
    }

    /// <summary>按当前屏幕工作区限制弹窗高度，小屏笔记本也可完整显示。</summary>
    private void FitToWorkArea()
    {
        try
        {
            var wa = SystemParameters.WorkArea;
            double maxW = Math.Max(MinWidth, wa.Width * 0.92);
            double maxH = Math.Max(MinHeight, wa.Height * 0.86);
            if (double.IsNaN(Width) || Width > maxW) Width = maxW;
            if (double.IsNaN(Height) || Height > maxH) Height = maxH;
            Left = wa.Left + Math.Max(0, (wa.Width - Width) / 2);
            Top = wa.Top + Math.Max(0, (wa.Height - Height) / 2);
        }
        catch { }
    }

    private static void Bind(System.Windows.Controls.ComboBox box, System.Collections.IEnumerable items, string path)
    {
        box.ItemsSource = items;
        box.SetBinding(System.Windows.Controls.ComboBox.SelectedItemProperty, new Binding(path));
    }

    /// <summary>绑定 Code/Label 型选项列表：显示 Label、选中值写回 Code。</summary>
    private static void BindChoice(System.Windows.Controls.ComboBox box,
        System.Collections.IEnumerable items, string path, string displayPath = "Label")
    {
        box.ItemsSource = items;
        box.DisplayMemberPath = displayPath;
        box.SelectedValuePath = "Code";
        box.SetBinding(System.Windows.Controls.ComboBox.SelectedValueProperty, new Binding(path));
    }

    private void OnBrowseSub(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择本地字幕文件",
            Filter = "字幕文件|*.srt;*.ass;*.ssa;*.vtt|所有文件|*.*",
        };
        if (dlg.ShowDialog() != true) return;
        _s.ExternalSubtitlePath = dlg.FileName;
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
