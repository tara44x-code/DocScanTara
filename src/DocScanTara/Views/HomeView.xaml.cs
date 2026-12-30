using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DocScanTara.Views;

public partial class HomeView : UserControl, IPage
{
    public HomeView()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
        AppServices.BasketsChanged += () => Dispatcher.BeginInvoke(new Action(Refresh));
    }

    public void OnShown() => Refresh();

    void Refresh()
    {
        if (AppServices.Store == null) return;
        var h = DateTime.Now.Hour;
        GreetingText.Text = h < 12 ? "صباح الخير" : "مساء الخير";
        DateText.Text = DateTime.Now.ToString("dddd، d MMMM yyyy", new CultureInfo("ar-IQ") { DateTimeFormat = { Calendar = new GregorianCalendar() } });

        CardsPanel.Children.Clear();
        foreach (var cab in AppServices.Cabinets)
        {
            var (total, today) = AppServices.Store.Db.Counts(cab.Id);
            int waiting = AppServices.BasketCount(cab, false) + AppServices.BasketCount(cab, true);
            CardsPanel.Children.Add(StatCard(cab.Name, total, today, waiting));
        }

        var recent = AppServices.Store.Db.RecentAudit(12)
            .Select(a => new { a.At, a.Action, Text = $"{CabName(a.Cabinet)}  •  {a.Details}" })
            .ToList();
        RecentList.ItemsSource = recent;
        EmptyRecent.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    Border StatCard(string name, int total, int today, int waiting)
    {
        var muted = (Brush)FindResource("Muted");
        var panel = new StackPanel { Width = 250 };
        panel.Children.Add(new TextBlock { Text = name, FontSize = 14, Foreground = muted, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = total.ToString("N0"), FontSize = 38, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("PrimaryLight"), FontFamily = new FontFamily("Segoe UI"), Margin = new Thickness(0, 2, 0, 0) });
        panel.Children.Add(new TextBlock { Text = "كتاب مؤرشف", Foreground = muted, FontSize = 12 });

        var chips = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        chips.Children.Add(Chip($"اليوم: {today:N0}", "SuccessSoft", "Success"));
        chips.Children.Add(waiting > 0
            ? Chip($"بالسلة: {waiting:N0}", "WarningSoft", "Warning")
            : Chip("السلة فارغة", "AccentSoft", "Primary"));
        panel.Children.Add(chips);

        return new Border { Style = (Style)FindResource("Card"), Child = panel, Padding = new Thickness(20, 18, 20, 18) };
    }

    Border Chip(string text, string back, string fore) => new()
    {
        Background = (Brush)FindResource(back),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(8, 3, 8, 3),
        Margin = new Thickness(0, 0, 6, 0),
        Child = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource(fore) },
    };

    static string CabName(string id) => AppServices.Cabinets.FirstOrDefault(c => c.Id == id)?.Name ?? id;

    void Import_Click(object s, RoutedEventArgs e) => MainWindow.Instance?.GoTo(MainWindow.Page.Import);
    void Scan_Click(object s, RoutedEventArgs e) => MainWindow.Instance?.GoTo(MainWindow.Page.Scan);
    void Basket_Click(object s, RoutedEventArgs e) => MainWindow.Instance?.GoTo(MainWindow.Page.Basket);
    void Search_Click(object s, RoutedEventArgs e) => MainWindow.Instance?.GoTo(MainWindow.Page.Search);
}
