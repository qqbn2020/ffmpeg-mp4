using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SubtitleStudio.Models;
using SubtitleStudio.Services;
using SubtitleStudio.ViewModels;

namespace SubtitleStudio;

public partial class MainWindow : Window
{
    public MainViewModel Vm { get; }

    /// <summary>日志行由定时器从 Logger 队列里取，避免后台线程直接改集合。</summary>
    private readonly ObservableCollection<LogLine> _logLines = new();
    private readonly DispatcherTimer _logTimer;

    public MainWindow(MainViewModel vm)
    {
        Vm = vm;
        InitializeComponent();

        DataContext = vm;
        LogList.ItemsSource = _logLines;

        _logTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _logTimer.Tick += (_, _) => PumpLog();
        _logTimer.Start();

        vm.Jobs.CollectionChanged += OnJobsChanged;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedJob)) UpdateEmptyState();
        };
        SourceInitialized += (_, _) => FitToWorkArea();
        Loaded += (_, _) => { UpdateEmptyState(); TryEnableMica(); _ = Vm.EnsureEngineAsync(); };
        StateChanged += (_, _) => RefreshMaxGlyph();
    }

    /// <summary>
    /// 按当前屏幕可用工作区收窄默认窗口，避免小屏笔记本一打开就超出屏幕高度。
    /// 只走尺寸上限，不改变 ResizeMode（窗口始终可自由拉伸）。
    /// </summary>
    private void FitToWorkArea()
    {
        try
        {
            var wa = SystemParameters.WorkArea;
            double maxW = Math.Max(MinWidth, wa.Width * 0.94);
            double maxH = Math.Max(MinHeight, wa.Height * 0.90);
            if (double.IsNaN(Width) || Width > maxW) Width = maxW;
            if (double.IsNaN(Height) || Height > maxH) Height = maxH;
            Left = wa.Left + Math.Max(0, (wa.Width - Width) / 2);
            Top = wa.Top + Math.Max(0, (wa.Height - Height) / 2);
        }
        catch { }
    }

    // ---------------- 外观：Win11 Mica / 圆角 / 深色标题栏 ----------------
    private void TryEnableMica()
    {
        if (App.NoMica) return;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            // 深色标题栏
            int dark = Vm.IsDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));

            // 圆角
            int round = 2;
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));

            // Mica 背景（Win11 22H2+ 才有；失败就退回纯色）
            int backdrop = 3;
            if (DwmSetWindowAttribute(hwnd, 38, ref backdrop, sizeof(int)) == 0)
                Root.Background = Brushes.Transparent;
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>换肤时重建主题字典并重绘标题栏。</summary>
    public void ApplyTheme(bool dark)
    {
        var dicts = System.Windows.Application.Current.Resources.MergedDictionaries;
        dicts[0].Source = new Uri(dark ? "Themes/Theme.Dark.xaml" : "Themes/Theme.Light.xaml", UriKind.Relative);
        ThemeBtn.Content = dark ? "\u2600" : "\u263E";

        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int v = dark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, 20, ref v, sizeof(int));
                int cap = dark ? unchecked((int)0x00151A21) : unchecked((int)0x00F6F8FB);
                DwmSetWindowAttribute(hwnd, 35, ref cap, sizeof(int));
            }
        }
        catch { }
    }

    // ---------------- 交互 ----------------
    private void OnJobsChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateEmptyState();

    private void UpdateEmptyState()
    {
        EmptyState.Visibility = Vm.Jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAddFiles(object sender, RoutedEventArgs e) => Vm.AddFilesCmd.Execute(null);
    private void OnAddFolder(object sender, RoutedEventArgs e) => Vm.AddFolderCmd.Execute(null);

    private void OnToggleTheme(object sender, RoutedEventArgs e)
    {
        Vm.Settings.DarkTheme = !Vm.Settings.DarkTheme;
        ApplyTheme(Vm.Settings.DarkTheme);
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        var w = new SettingsWindow(Vm.Settings) { Owner = this };
        w.ShowDialog();
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnCardDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (JobList.SelectedItem is JobItem) Vm.DrawerOpen = true;
    }

    private void OnDetailClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: JobItem j })
        {
            JobList.SelectedItem = j;
            Vm.SelectedJob = j;
        }
    }

    private void OnCloseDrawer(object sender, RoutedEventArgs e) => Vm.DrawerOpen = false;

    private void OnTab0(object sender, RoutedEventArgs e) => Vm.DrawerTab = 0;
    private void OnTab1(object sender, RoutedEventArgs e) => Vm.DrawerTab = 1;
    private void OnTab2(object sender, RoutedEventArgs e) => Vm.DrawerTab = 2;
    private void OnTab3(object sender, RoutedEventArgs e) => Vm.DrawerTab = 3;

    private void OnToggleLog(object sender, RoutedEventArgs e)
        => Vm.Settings.ShowLogPanel = LogToggle.IsChecked == true;

    private void OnHideLog(object sender, RoutedEventArgs e)
    {
        LogToggle.IsChecked = false;
        Vm.Settings.ShowLogPanel = false;
    }

    private void OnCopyLog(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine,
                _logLines.Select(l => $"{l.Time} {l.Text}")));
        }
        catch (Exception ex) { MessageBox.Show("复制失败：" + ex.Message); }
    }

    private void OnOpenLogFile(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Logger.LogFile) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show("打开失败：" + ex.Message); }
    }

    private void PumpLog()
    {
        var batch = Logger.Drain();
        if (batch.Count == 0) return;

        foreach (var l in batch) _logLines.Add(l);
        while (_logLines.Count > 1200) _logLines.RemoveAt(0);

        if (LogToggle.IsChecked == true) LogList.ScrollIntoView(_logLines[^1]);
    }

    // ---------------- 拖拽 ----------------
    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;

        var dirs = files.Where(Directory.Exists).ToList();
        var root = dirs.Count > 0 ? dirs[0] : null;
        Vm.AddPaths(files, root);
    }

    private void RefreshMaxGlyph()
    {
        // 最大化时换图标并留出工作区边距，避免卡片被裁
        if (WindowState == WindowState.Maximized)
        {
            var wa = SystemParameters.WorkArea;
            Root.Margin = new Thickness(7);
            Root.CornerRadius = new CornerRadius(0);
            _ = wa;
        }
        else
        {
            Root.Margin = new Thickness(0);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _logTimer.Stop();
        Vm.Shutdown();
        base.OnClosed(e);
    }
}
