using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VideoSubtitleStudio.ViewModels;
using WinForms = System.Windows.Forms;

namespace VideoSubtitleStudio;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private WinForms.NotifyIcon? _tray;
    private bool _reallyExit;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;
        ConcurrencyBox.SelectedIndex = _vm.ConcurrencyIndex;
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        CreateTrayIcon();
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

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await _vm.InitializeAsync();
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

    // ---- 拖拽排序（卡片/列表通用）----
    private System.Windows.Point _dragStart;
    private string? _dragPath;

    private void JobList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragPath = (e.OriginalSource as FrameworkElement)?.DataContext is Models.JobItem job ? job.FilePath : null;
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
        var target = (e.OriginalSource as FrameworkElement)?.DataContext as Models.JobItem;
        _vm.MoveJob(source, target?.FilePath, below: false);
        e.Handled = true;
    }
}
