using System.Windows;
using System.Windows.Media;

namespace DocScanTara.Views;

/// <summary>
/// الثيم: فاتح (أبيض) أو داكن (أسود). نغيّر ألوان نفس الفرش (Brushes) الموجودة بـ App.xaml،
/// فكل الشاشات تتلون فوراً بدون إعادة تشغيل.
/// </summary>
public static class Theme
{
    /// <summary>داكن عصري: خلفية فحمية، نصوص بيضاء واضحة، ولمسة نيون (سماوي) بالتحديد والأرقام.</summary>
    static readonly Dictionary<string, string> Dark = new()
    {
        ["Primary"] = "#3B82F6", ["PrimaryLight"] = "#22D3EE", ["AccentSoft"] = "#0E2A47",
        ["Surface"] = "#171B24", ["Back"] = "#0E1117", ["Hover"] = "#222838",
        ["Border"] = "#2A3142", ["BorderStrong"] = "#3A4357", ["TextMain"] = "#F3F6FA", ["Muted"] = "#AEB8C7",
        ["Danger"] = "#FB7185", ["DangerSoft"] = "#3B1A24", ["Success"] = "#34D399", ["SuccessSoft"] = "#0F2E25",
        ["Warning"] = "#FBBF24", ["WarningSoft"] = "#3A2C0E", ["Subtle"] = "#131720", ["Canvas"] = "#0B0E13",
        ["Divider"] = "#232A38", ["Placeholder"] = "#556074", ["NavText"] = "#D3DAE5", ["Overlay"] = "#FFFFFF",
        ["DangerBorder"] = "#5B2333", ["InputHover"] = "#5B677D", ["Track"] = "#232A38",
        ["PurpleSoft"] = "#2A1F47", ["Purple"] = "#C4B5FD", ["OnPrimaryMuted"] = "#E0F2FE",
    };

    static Dictionary<string, Color>? _light;

    public static bool IsDark { get; private set; }

    public static void Apply(bool dark)
    {
        var res = Application.Current.Resources;
        _light ??= Dark.Keys.Where(res.Contains).ToDictionary(k => k, k => ((SolidColorBrush)res[k]).Color);
        foreach (var key in Dark.Keys)
        {
            if (!res.Contains(key) || !_light.ContainsKey(key)) continue;
            var color = dark ? (Color)ColorConverter.ConvertFromString(Dark[key]) : _light[key];
            // فرشاة جديدة: كل الشاشات تستخدم DynamicResource فتتلون فوراً
            res[key] = new SolidColorBrush(color);
        }
        IsDark = dark;
    }
}
