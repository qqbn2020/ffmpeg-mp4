using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VideoSubtitleStudio.ViewModels;

namespace VideoSubtitleStudio;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;
        ConcurrencyBox.SelectedIndex = _vm.ConcurrencyIndex;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await _vm.InitializeAsync();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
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
}
