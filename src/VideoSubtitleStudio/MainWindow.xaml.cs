using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.ViewModels;
using WinForms = System.Windows.Forms;

namespace VideoSubtitleStudio;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private WinForms.NotifyIcon? _tray;
    private bool _reallyExit;
    private bool _loadingDrawer;

    private static readonly int[] Bitrates = { 96, 128, 192, 256, 320 };

    public MainWindow()
    {
        // 先应用主题，再解析 XAML：控件第一次解析画笔时就是正确颜色，
        // 否则深色主题下部分控件会残留浅色（DynamicResource 在样式 Setter 里不刷新）
        try { Services.ThemeManager.Apply(AppSettings.Load().Theme); } catch { }
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;
        ConcurrencyBox.SelectedIndex = _vm.ConcurrencyIndex;

        ResolutionCombo.ItemsSource = new[] { "保持原分辨率", "最高 1080p", "最高 720p", "最高 480p" };
        AudioModeCombo.ItemsSource = new[] { "复制原音轨", "转 AAC" };
        AudioBitrateCombo.ItemsSource = new[] { "96 kbps", "128 kbps", "192 kbps", "256 kbps", "320 kbps" };

        PreviewKeyDown += MainWindow_PreviewKeyDown;
        // 按屏幕可用区域自适应初始尺寸（高分屏 / 小屏都不会把右侧抽屉挤出屏幕）
        // 注意：SystemParameters.WorkArea 在本机返回的是物理像素，需要除以 DPI 缩放折算成 DIP
        double scale = 1.0;
        try
        {
            using var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
            if (g.DpiX > 0) scale = g.DpiX / 96.0;
        }
        catch
        {
            scale = 1.0;
        }
        if (scale <= 0) scale = 1.0;
        var area = SystemParameters.WorkArea;
        var maxW = area.Width / scale - 24;
        var maxH = area.Height / scale - 24;
        Width = Math.Max(MinWidth, Math.Min(1160, maxW));
        Height = Math.Max(MinHeight, Math.Min(720, maxH));
        Left = area.Left + (area.Width - Width * scale) / 2;
        Top = area.Top + (area.Height - Height * scale) / 2;
        CreateTrayIcon();
        LoadDrawer();
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.Space when _vm.IsRunning && !_vm.IsPaused:
                _vm.PauseCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Space:
                _vm.StartCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.A when ctrl:
                _vm.SetSelection(true);
                e.Handled = true;
                break;
            case Key.O when ctrl:
                _vm.AddFilesCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Delete:
                _vm.RemoveSelected();
                e.Handled = true;
                break;
            case Key.F5:
                _vm.StartCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape when _vm.SelectedCount > 0:
                _vm.SetSelection(false);
                e.Handled = true;
                break;
        }
    }

    // ---------------- 详情抽屉 ----------------

    private void JobList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (JobList.SelectedItem is JobItem job)
        {
            _vm.SelectedJob = job;
            LoadDrawer();
        }
    }

    private void DrawerClose_Click(object sender, RoutedEventArgs e)
    {
        _vm.SelectedJob = null;
        JobList.SelectedItem = null;
        LoadDrawer();
    }

    private void LoadDrawer()
    {
        var job = _vm.SelectedJob;
        _loadingDrawer = true;
        try
        {
            if (job is null)
            {
                DrawerPanel.Visibility = Visibility.Collapsed;
                return;
            }
            DrawerPanel.Visibility = Visibility.Visible;
            var s = job.SettingsOverride ?? _vm.GlobalSettings;

            DrawerTitle.Text = job.FileName;
            DrawerPath.Text = job.FilePath;
            DrawerOwnBadge.Visibility = job.HasOwnSettings ? Visibility.Visible : Visibility.Collapsed;
            DrawerStage.Text = job.StageText;
            DrawerMeta.Text = $"{job.ResolutionText} · {job.DurationText}";

            FmtMp4.IsChecked = s.OutputFormat == OutputFormat.Mp4H264;
            FmtMkv.IsChecked = s.OutputFormat is OutputFormat.MkvH264 or OutputFormat.MkvH265;
            FmtRemux.IsChecked = s.OutputFormat == OutputFormat.Remux;

            QualitySlider.Value = CrfOf(s.Quality);
            QualityValue.Text = ((int)QualitySlider.Value).ToString(CultureInfo.InvariantCulture);
            TargetSizeCheck.IsChecked = s.QualityMode == QualityMode.TargetSize;
            TargetSizeBox.Text = s.TargetSizeMb.ToString(CultureInfo.InvariantCulture);

            ResolutionCombo.SelectedIndex = (int)s.Resolution;
            AudioModeCombo.SelectedIndex = (int)s.AudioMode;
            AudioBitrateCombo.SelectedIndex = Math.Max(0, Array.IndexOf(Bitrates, NearestBitrate(s.AudioBitrateKbps)));
            AudioLangBox.Text = s.AudioLanguages;
            TrimStartBox.Text = s.TrimStartSeconds > 0 ? s.TrimStartSeconds.ToString("0.###", CultureInfo.InvariantCulture) : "";
            TrimEndBox.Text = s.TrimEndSeconds > 0 ? s.TrimEndSeconds.ToString("0.###", CultureInfo.InvariantCulture) : "";
        }
        finally
        {
            _loadingDrawer = false;
            UpdateDrawerEnabledStates();
        }
    }

    private void UpdateDrawerEnabledStates()
    {
        if (QualitySlider is null || TargetSizeBox is null || AudioBitrateCombo is null) return;
        var bySize = TargetSizeCheck.IsChecked == true;
        QualitySlider.IsEnabled = !bySize;
        TargetSizeBox.IsEnabled = bySize;
        AudioBitrateCombo.IsEnabled = AudioModeCombo.SelectedIndex == (int)AudioMode.Aac;
    }

    private void QualitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (QualityValue is null) return;
        QualityValue.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.InvariantCulture);
    }

    private void TargetSize_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDrawer) return;
        UpdateDrawerEnabledStates();
    }

    private void SaveDrawer_Click(object sender, RoutedEventArgs e)
    {
        var job = _vm.SelectedJob;
        if (job is null) return;

        var settings = (job.SettingsOverride ?? _vm.GlobalSettings).Clone();
        settings.OutputFormat = FmtRemux.IsChecked == true
            ? OutputFormat.Remux
            : FmtMkv.IsChecked == true ? OutputFormat.MkvH264 : OutputFormat.Mp4H264;
        settings.QualityMode = TargetSizeCheck.IsChecked == true ? QualityMode.TargetSize : QualityMode.Crf;
        settings.Quality = QualityOf((int)Math.Round(QualitySlider.Value));
        if (int.TryParse(TargetSizeBox.Text.Trim(), out var size))
            settings.TargetSizeMb = Math.Clamp(size, 5, 100000);
        settings.Resolution = (ResolutionMode)Math.Max(0, ResolutionCombo.SelectedIndex);
        settings.AudioMode = (AudioMode)Math.Max(0, AudioModeCombo.SelectedIndex);
        settings.AudioBitrateKbps = Bitrates[Math.Clamp(AudioBitrateCombo.SelectedIndex, 0, Bitrates.Length - 1)];
        settings.AudioLanguages = AudioLangBox.Text.Trim();
        settings.TrimStartSeconds = ParseSeconds(TrimStartBox.Text);
        settings.TrimEndSeconds = ParseSeconds(TrimEndBox.Text);
        if (settings.TrimEndSeconds > 0 && settings.TrimEndSeconds <= settings.TrimStartSeconds)
            settings.TrimEndSeconds = 0;

        _vm.ApplyDrawerSettings(job, settings);
        LoadDrawer();
    }

    private void FollowGlobal_Click(object sender, RoutedEventArgs e)
    {
        var job = _vm.SelectedJob;
        if (job is null) return;
        _vm.ClearJobSettings(job);
        LoadDrawer();
    }

    private void OpenOutputDir_Click(object sender, RoutedEventArgs e) => _vm.OpenOutputDirectory();

    private static double CrfOf(QualityPreset quality) => quality switch
    {
        QualityPreset.High => 20,
        QualityPreset.Compact => 26,
        _ => 23
    };

    private static QualityPreset QualityOf(int crf) => crf <= 21 ? QualityPreset.High
        : crf >= 25 ? QualityPreset.Compact
        : QualityPreset.Balanced;

    private static int NearestBitrate(int kbps)
    {
        var best = Bitrates[0];
        var diff = int.MaxValue;
        foreach (var b in Bitrates)
        {
            var d = Math.Abs(b - kbps);
            if (d >= diff) continue;
            diff = d;
            best = b;
        }
        return best;
    }

    private static double ParseSeconds(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        return double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : 0;
    }

    // ---------------- 窗口与托盘 ----------------

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await _vm.InitializeAsync();
        // 默认选中第一行，右侧详情抽屉立即可用
        if (JobList.SelectedItem is null && JobList.Items.Count > 0)
            JobList.SelectedIndex = 0;
        LoadDrawer();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_reallyExit && _vm.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            _tray?.ShowBalloonTip(2000, "仍在后台运行", "程序已最小化到托盘，双击图标可恢复。", WinForms.ToolTipIcon.Info);
            return;
        }
        _tray?.Dispose();
        _tray = null;
        _vm.Dispose();
    }

    private void CreateTrayIcon()
    {
        try
        {
            _tray = new WinForms.NotifyIcon
            {
                Icon = System.Drawing.SystemIcons.Application,
                Text = "视频字幕批量工作台",
                Visible = true
            };
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("显示主窗口", null, (_, _) => RestoreFromTray());
            menu.Items.Add("开始全部任务", null, (_, _) =>
            {
                RestoreFromTray();
                _vm.StartCommand.Execute(null);
            });
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("退出", null, (_, _) => ExitApplication());
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (_, _) => RestoreFromTray();
        }
        catch
        {
            // 托盘不可用时忽略（远程桌面/无 shell 环境）
        }
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitApplication()
    {
        _reallyExit = true;
        _tray?.Dispose();
        _tray = null;
        Close();
        Application.Current.Shutdown();
    }

    // ---------------- 拖放与排序 ----------------

    private void Window_DragEnter(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            _vm.DropPaths(paths);
        e.Handled = true;
    }

    private void ConcurrencyBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && ConcurrencyBox.SelectedIndex >= 0)
            _vm.SetConcurrency(ConcurrencyBox.SelectedIndex + 1);
    }

    private void ToggleLog_Click(object sender, RoutedEventArgs e)
    {
        LogDrawer.Visibility = LogDrawer.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RuntimeFolder_Click(object sender, MouseButtonEventArgs e)
    {
        _vm.OpenRuntimeFolderCommand.Execute(null);
    }

    private Point _dragStart;
    private string? _dragPath;

    private void JobList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragPath = (e.OriginalSource as FrameworkElement)?.DataContext is JobItem job ? job.FilePath : null;
    }

    private void JobList_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragPath is null) return;
        var delta = e.GetPosition(this) - _dragStart;
        if (Math.Abs(delta.Y) < 6 && Math.Abs(delta.X) < 6) return;
        DragDrop.DoDragDrop(this, _dragPath, DragDropEffects.Move);
        _dragPath = null;
    }

    private void JobList_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.StringFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void JobList_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.StringFormat) is not string source) return;
        var target = (e.OriginalSource as FrameworkElement)?.DataContext as JobItem;
        _vm.MoveJob(source, target?.FilePath, below: false);
        e.Handled = true;
    }
}
