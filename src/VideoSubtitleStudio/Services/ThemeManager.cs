using System.Windows;
using System.Windows.Media;

namespace VideoSubtitleStudio.Services;

/// <summary>浅色/深色主题：直接替换全局画笔资源（XAML 里这些颜色都用 DynamicResource 引用）。</summary>
public static class ThemeManager
{
    private static readonly Dictionary<string, (string Light, string Dark)> Palette = new()
    {
        ["Bg"] = ("#F6F7F9", "#14161A"),
        ["Surface"] = ("#FFFFFF", "#1B1E24"),
        ["MutedSurface"] = ("#EFF1F4", "#24282F"),
        ["Border"] = ("#DDE1E7", "#2E333B"),
        ["Text"] = ("#1F2329", "#E6E8EC"),
        ["SubText"] = ("#6B7280", "#9BA3AE"),
        ["Accent"] = ("#2563EB", "#6AA2FF"),
        ["AccentBg"] = ("#E8F0FE", "#1E2C46"),
        ["RunningBg"] = ("#E8F0FE", "#1E2C46"),
        ["Success"] = ("#15803D", "#4ADE80"),
        ["SuccessBg"] = ("#E7F6EC", "#143024"),
        ["Warning"] = ("#B45309", "#F0B429"),
        ["WarningBg"] = ("#FEF3E2", "#37301A"),
        ["Danger"] = ("#B91C1C", "#F87171"),
        ["DangerBg"] = ("#FEECEC", "#3A1D1D")
    };

    public static string Current { get; private set; } = "Light";

    public static void Apply(string? theme)
    {
        var dark = string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase);
        Current = dark ? "Dark" : "Light";
        var app = Application.Current;
        if (app is null) return;
        foreach (var (key, colors) in Palette)
            app.Resources[key] = Brush(dark ? colors.Dark : colors.Light);
    }

    public static void Toggle()
    {
        Apply(Current == "Dark" ? "Light" : "Dark");
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
