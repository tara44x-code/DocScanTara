using System.Windows;
using System.Windows.Media;

namespace DocScanTara.Views;

/// <summary>
/// الثيم: فاتح (أبيض) أو داكن (أسود). نغيّر ألوان نفس الفرش (Brushes) الموجودة بـ App.xaml،
/// فكل الشاشات تتلون فوراً بدون إعادة تشغيل.
/// </summary>
public static class Theme
{
    static readonly Dictionary<string, string> Dark = new()
    {
        ["Primary"] = "#3B82F6", ["PrimaryLight"] = "#60A5FA", ["AccentSoft"] = "#1C2B4A",
        ["Surface"] = "#1E2025", ["Back"] = "#15171B", ["Hover"] = "#2A2D33",
        ["Border"] = "#30343B", ["BorderStrong"] = "#434852", ["TextMain"] = "#E8EAED", ["Muted"] = "#9AA3AF",
        ["Danger"] = "#F87171", ["DangerSoft"] = "#3A1F22", ["Success"] = "#4ADE80", ["SuccessSoft"] = "#1B3324",
        ["Warning"] = "#FBBF24", ["WarningSoft"] = "#3A2E16", ["Subtle"] = "#1A1C20", ["Canvas"] = "#121418",
        ["Divider"] = "#2A2D33", ["Placeholder"] = "#4B5260", ["NavText"] = "#C3C8D0", ["Overlay"] = "#FFFFFF",
        ["DangerBorder"] = "#5B2A2E", ["InputHover"] = "#5A616C", ["Track"] = "#2A2D33",
        ["PurpleSoft"] = "#2A2140", ["Purple"] = "#A78BFA", ["OnPrimaryMuted"] = "#DDE8F3",
    };

    static Dictionary<string, Color>? _light;

    public static bool IsDark { get; private set; }

    public static void Apply(bool dark)
    {
        var res = Application.Current.Resources;
        _light ??= Dark.Keys.Where(res.Contains).ToDictionary(k => k, k => ((SolidColorBrush)res[k]).Color);
        foreach (var key in Dark.Keys)
        {
            if (!res.Contains(key) || res[key] is not SolidColorBrush brush) continue;
            var color = dark ? (Color)ColorConverter.ConvertFromString(Dark[key]) : _light[key];
            if (brush.IsFrozen) res[key] = new SolidColorBrush(color);
            else brush.Color = color;
            // المفاتيح بقاموس التطبيق المدمج (لو موجودة) نخليها نفس الفرشاة
            if (!ReferenceEquals(res[key], brush) && res[key] is SolidColorBrush nb && !nb.IsFrozen) nb.Color = color;
        }
        IsDark = dark;
    }
}
