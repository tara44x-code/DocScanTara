using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DocScanTara.Views;

/// <summary>
/// النافذة الرئيسية. القائمة الجانبية مثل DocuWare: الخزائن (الأرشيف) والسلال (بانتظار الحفظ) لكل خزانة.
/// </summary>
public partial class MainWindow : Window
{
    public static MainWindow? Instance { get; private set; }
    readonly UIElement[] _pages;
    readonly Dictionary<string, (Border Badge, TextBlock Text)> _badges = new();

    public enum Page { Home, Import, Scan, Basket, Search, Settings }
    sealed record NavTarget(Page Page, string? CabinetId, bool Old = false);

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;
        _pages = new UIElement[] { HomePage, ImportPage, ScanPage, BasketPage, SearchPage, SettingsPage };
        var v = typeof(MainWindow).Assembly.GetName().Version;
        VersionText.Text = $"الإصدار {v?.ToString(3)}";
        UserText.Text = Environment.UserName;

        BuildNav();
        UpdateThemeButton();
        AppServices.BasketsChanged += () => Dispatcher.BeginInvoke(new Action(UpdateBadges));
        AppServices.DocuWareIndexed += msg => Dispatcher.BeginInvoke(new Action(() =>
        {
            var lines = msg.Split('\n');
            IndexStatusText.Text = lines[0] + (lines.Length > 1 ? "  ⚠" : "");
            IndexStatusText.ToolTip = msg;
            IndexStatusText.SetResourceReference(TextBlock.ForegroundProperty, lines.Length > 1 ? "Warning" : "Muted");
            if (lines.Length > 1)
                MessageBox.Show(this, msg, "أرشيف DocuWare", MessageBoxButton.OK, MessageBoxImage.Information);
            if (SearchPage.IsVisible) SearchPage.OnShown();
        }));
        Loaded += (_, _) =>
        {
            UpdateBadges();
            // أرشيف DocuWare: أول مرة يقرا الكل، وبعدها الجديد بس، بالخلفية بدون ما يعطلك
            var progress = new Progress<string>(m => IndexStatusText.Text = m);
            _ = AppServices.IndexDocuWareAsync(progress);
        };
    }

    // ------------------------------------------------------------------ القائمة الجانبية
    void BuildNav()
    {
        Nav.Items.Clear();
        AddItem("\uE80F", "الرئيسية", new(Page.Home, null));

        AddHeader("الخزائن — الأرشيف");
        foreach (var cab in AppServices.Cabinets)
            AddItem("\uE8F1", cab.Name, new(Page.Search, cab.Id));

        AddHeader("السلال — بانتظار الحفظ");
        foreach (var cab in AppServices.Cabinets)
        {
            AddItem("\uE896", $"سلة {cab.Name}", new(Page.Basket, cab.Id), badgeFor: cab.Id);
            AddItem("\uE81C", $"سلة {cab.Name} القديم", new(Page.Basket, cab.Id, true), badgeFor: cab.Id + ":old");
        }

        AddHeader("أدوات");
        AddItem("\uE838", "استيراد من مجلد", new(Page.Import, null));
        AddItem("\uE749", "المسح الضوئي", new(Page.Scan, null));
        AddItem("\uE721", "بحث بكل الخزائن", new(Page.Search, "*"));
        AddItem("\uE713", "الإعدادات", new(Page.Settings, null));

        Nav.SelectedIndex = 0;
    }

    void AddHeader(string text) => Nav.Items.Add(new TabItem
    {
        Style = (Style)FindResource("NavHeader"),
        Header = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Muted"),
        },
    });

    void AddItem(string glyph, string text, NavTarget target, string? badgeFor = null)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), Margin = new Thickness(0, 0, 12, 0) });
        sp.Children.Add(new TextBlock { Text = text });
        if (badgeFor != null)
        {
            var t = new TextBlock { Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var b = new Border
            {
                Background = (Brush)FindResource("Danger"),
                CornerRadius = new CornerRadius(9),
                MinWidth = 20,
                Height = 18,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(10, 0, 0, 0),
                Visibility = Visibility.Collapsed,
                Child = t,
            };
            sp.Children.Add(b);
            _badges[badgeFor] = (b, t);
        }
        Nav.Items.Add(new TabItem { Style = (Style)FindResource("NavTab"), Header = sp, Tag = target });
    }

    public void GoTo(Page p)
    {
        foreach (var o in Nav.Items)
            if (o is TabItem { Tag: NavTarget t } ti && t.Page == p && t.CabinetId is null or "*")
            {
                Nav.SelectedItem = ti;
                return;
            }
        foreach (var o in Nav.Items)
            if (o is TabItem { Tag: NavTarget t } ti && t.Page == p)
            {
                Nav.SelectedItem = ti;
                return;
            }
    }

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pages == null || e.OriginalSource != Nav) return;
        if (Nav.SelectedItem is not TabItem { Tag: NavTarget t }) return;
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visibility = i == (int)t.Page ? Visibility.Visible : Visibility.Collapsed;

        if (t.Page == Page.Search) SearchPage.SelectCabinet(t.CabinetId);
        if (t.Page == Page.Basket) BasketPage.SelectCabinet(t.CabinetId, t.Old);
        if (_pages[(int)t.Page] is IPage page) page.OnShown();
    }

    // ------------------------------------------------------------------ شريط الأدوات
    void ScanSingle_Click(object sender, RoutedEventArgs e) => ShowScanMenu((Button)sender, batch: false);
    void ScanBatch_Click(object sender, RoutedEventArgs e) => ShowScanMenu((Button)sender, batch: true);

    /// <summary>قائمة صغيرة: وجه واحد لو وجهين.</summary>
    void ShowScanMenu(Button owner, bool batch)
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft, PlacementTarget = owner, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var one = new MenuItem { Header = batch ? "مجموعة — وجه واحد" : "مفرد — وجه واحد", FontWeight = FontWeights.SemiBold };
        one.Click += (_, _) => StartScan(batch, duplex: false);
        var two = new MenuItem { Header = batch ? "مجموعة — وجهين" : "مفرد — وجهين", FontWeight = FontWeights.SemiBold };
        two.Click += (_, _) => StartScan(batch, duplex: true);
        menu.Items.Add(one);
        menu.Items.Add(two);
        menu.IsOpen = true;
    }

    void StartScan(bool batch, bool duplex)
    {
        GoTo(Page.Scan);
        ScanPage.QuickScan(batch, duplex);
    }

    void Import_Click(object sender, RoutedEventArgs e) => GoTo(Page.Import);
    void Store_Click(object sender, RoutedEventArgs e) => GoTo(Page.Basket);
    void Search_Click(object sender, RoutedEventArgs e) => GoTo(Page.Search);
    void Settings_Click(object sender, RoutedEventArgs e) => GoTo(Page.Settings);

    /// <summary>
    /// تبديل الداكن/الفاتح: الألوان تنطبق صح من بداية التشغيل، فنحفظ الاختيار ونعيد فتح البرنامج.
    /// </summary>
    void Theme_Click(object sender, RoutedEventArgs e)
    {
        var next = !Theme.IsDark;
        var r = MessageBox.Show(this, $"البرنامج راح يعيد فتح نفسه حتى يصير {(next ? "داكن" : "فاتح")}. تستمر؟",
            "الثيم", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        AppServices.Settings.DarkTheme = next;
        AppServices.Settings.Save();
        try
        {
            var exe = Environment.ProcessPath;
            if (exe != null) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch (Exception ex) { AppServices.Log(ex); }
        Application.Current.Shutdown();
    }

    void UpdateThemeButton()
    {
        ThemeGlyph.Text = Theme.IsDark ? "\uE706" : "\uE708"; // شمس / قمر
        ThemeText.Text = Theme.IsDark ? "فاتح" : "داكن";
    }

    /// <summary>عدد الكتب بانتظار الحفظ بكل سلة (الرقم الأحمر).</summary>
    void UpdateBadges()
    {
        foreach (var c in AppServices.Cabinets)
            foreach (var old in new[] { false, true })
            {
                if (!_badges.TryGetValue(old ? c.Id + ":old" : c.Id, out var b)) continue;
                int n = AppServices.BasketCount(c, old);
                b.Text.Text = n > 99 ? "99+" : n.ToString();
                b.Badge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
    }
}

/// <summary>الشاشات اللي تحتاج تحديث لما تنفتح.</summary>
public interface IPage
{
    void OnShown();
}
