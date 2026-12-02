using System.Windows;
using System.Windows.Controls;

namespace DocScanTara.Views;

public partial class MainWindow : Window
{
    public static MainWindow? Instance { get; private set; }
    readonly UIElement[] _pages;

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;
        _pages = new UIElement[] { HomePage, ImportPage, ScanPage, BasketPage, SearchPage, SettingsPage };
        var v = typeof(MainWindow).Assembly.GetName().Version;
        VersionText.Text = $"الإصدار {v?.ToString(3)}";
        UserText.Text = Environment.UserName;

        AppServices.BasketsChanged += () => Dispatcher.BeginInvoke(new Action(UpdateBadge));
        Loaded += (_, _) => UpdateBadge();
    }

    public enum Page { Home, Import, Scan, Basket, Search, Settings }

    public void GoTo(Page p) => Nav.SelectedIndex = (int)p;

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pages == null || e.OriginalSource != Nav) return;
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visibility = i == Nav.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
        if (_pages[Nav.SelectedIndex] is IPage page) page.OnShown();
    }

    /// <summary>عدد الكتب بانتظار الحفظ بكل السلال (يظهر بجانب "السلال").</summary>
    void UpdateBadge()
    {
        int n = 0;
        foreach (var c in AppServices.Cabinets)
        {
            try { n += AppServices.BasketFor(c).List().Count; } catch { }
        }
        BasketBadgeText.Text = n > 99 ? "99+" : n.ToString();
        BasketBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

/// <summary>الشاشات اللي تحتاج تحديث لما تنفتح.</summary>
public interface IPage
{
    void OnShown();
}
