using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using SubtitleStudio.Models;
using SubtitleStudio.Services;

namespace SubtitleStudio.UI;

[ValueConversion(typeof(int), typeof(Visibility))]
public sealed class IndexToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        int current = value is int i ? i : -1;
        int want = int.TryParse(parameter as string, out var w) ? w : 0;
        return current == want ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

[ValueConversion(typeof(int), typeof(bool))]
public sealed class IndexToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        int current = value is int i ? i : -1;
        int want = int.TryParse(parameter as string, out var w) ? w : 0;
        return current == want;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

[ValueConversion(typeof(bool), typeof(Visibility))]
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

[ValueConversion(typeof(int), typeof(Visibility))]
public sealed class ZeroToCollapsedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is int i && i > 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>JobStatus → 主题画刷，换肤自动跟随。</summary>
[ValueConversion(typeof(JobStatus), typeof(System.Windows.Media.Brush))]
public sealed class StatusBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value is JobStatus s ? s switch
        {
            JobStatus.Done => "OkBrush",
            JobStatus.Failed => "ErrBrush",
            JobStatus.Canceled => "WarnBrush",
            JobStatus.Waiting => "Text3Brush",
            JobStatus.Skipped => "Text3Brush",
            _ => "AccentBrush",
        } : "Text3Brush";
        return System.Windows.Application.Current?.TryFindResource(key) as System.Windows.Media.Brush
               ?? System.Windows.Media.Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>png 路径 → 已缓存 ImageSource，失败返回 null 由占位图兜底。</summary>
[ValueConversion(typeof(string), typeof(System.Windows.Media.ImageSource))]
public sealed class PathToImageConverter : IValueConverter
{
    private static readonly Dictionary<string, System.Windows.Media.ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var path = value as string;
        if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return null;

        if (Cache.TryGetValue(path, out var cached)) return cached;

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            Cache[path] = bmp;
            return bmp;
        }
        catch
        {
            Cache[path] = null;
            return null;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>#RRGGBB 字符串 → 实心画刷，给颜色预览方块用。</summary>
[ValueConversion(typeof(string), typeof(System.Windows.Media.Brush))]
public sealed class HexToBrushConverter : IValueConverter
{
    private static readonly Dictionary<string, System.Windows.Media.Brush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var hex = (value as string ?? "").Trim().TrimStart('#');
        if (hex.Length == 3) hex = string.Concat(hex[0], hex[0], hex[1], hex[1], hex[2], hex[2]);
        if (hex.Length != 6) hex = "FFFFFF";
        if (Cache.TryGetValue(hex, out var b)) return b;
        try
        {
            var brush = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(
                    System.Convert.ToByte(hex[..2], 16),
                    System.Convert.ToByte(hex.Substring(2, 2), 16),
                    System.Convert.ToByte(hex.Substring(4, 2), 16)));
            brush.Freeze();
            Cache[hex] = brush;
            return brush;
        }
        catch { return System.Windows.Media.Brushes.White; }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>bool → Visibility（true 可见）。</summary>
[ValueConversion(typeof(bool), typeof(Visibility))]
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool v = value is bool b && b;
        if (parameter as string == "invert") v = !v;
        return v ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

