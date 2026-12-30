using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DocScanTara.Imaging;

namespace DocScanTara.Views;

/// <summary>عارض الصفحات: تنقل، تكبير، تدوير. يدعم TIFF متعدد الصفحات و PDF والصور.</summary>
public partial class PageViewer : UserControl
{
    readonly List<(string File, int Index)> _pages = new();
    readonly List<(int FirstPage, int Count)> _parts = new();
    int _current;
    bool _fit = true;
    int _loadToken;

    /// <summary>زاوية التدوير الحالية (0/90/180/270). تنطبق على الملف عند الحفظ.</summary>
    public int Rotation { get; private set; }
    public int PageCount => _pages.Count;

    public PageViewer() => InitializeComponent();

    public async Task LoadAsync(IReadOnlyList<string> files)
    {
        _pages.Clear();
        _current = 0;
        Rotation = 0;
        Rotate.Angle = 0;
        _fit = true;
        PageImage.Source = null;
        EmptyPanel.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _parts.Clear();
        foreach (var f in files)
        {
            int n = await Task.Run(() => ImageTools.PageCount(f));
            _parts.Add((_pages.Count, n));
            for (int i = 0; i < n; i++) _pages.Add((f, i));
        }
        BuildPartsBar();
        await ShowAsync();
    }

    public void Clear()
    {
        _pages.Clear();
        _parts.Clear();
        BuildPartsBar();
        PageImage.Source = null;
        PageText.Text = "";
        EmptyText.Text = "اختر كتاب حتى ينعرض هنا";
        EmptyPanel.Visibility = Visibility.Visible;
    }

    async Task ShowAsync()
    {
        if (_pages.Count == 0) { PageText.Text = ""; return; }
        int token = ++_loadToken;
        var (file, idx) = _pages[_current];
        PageText.Text = $"{_current + 1} / {_pages.Count}";
        HighlightPart();
        BitmapSource bmp;
        try { bmp = await ImageTools.LoadPageAsync(file, idx); }
        catch (Exception ex)
        {
            EmptyText.Text = "تعذر عرض الملف: " + ex.Message;
            EmptyPanel.Visibility = Visibility.Visible;
            return;
        }
        if (token != _loadToken) return; // تم طلب صفحة ثانية بالأثناء
        EmptyPanel.Visibility = Visibility.Collapsed;
        PageImage.Source = bmp;
        if (_fit) FitToWidth();
    }

    // ------------------------------------------------------------------ الكتاب ومرفقاته
    /// <summary>اسم الجزء: الأول "الكتاب" والباقي "مرفق ١، ٢..."</summary>
    public static string PartName(int index, int total) => index == 0 ? (total > 1 ? "الكتاب" : "") : $"مرفق {index}";

    void BuildPartsBar()
    {
        PartsPanel.Children.Clear();
        PartsBar.Visibility = _parts.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (_parts.Count <= 1) return;
        PartsPanel.Children.Add(new TextBlock
        {
            Text = $"كتاب + {_parts.Count - 1} مرفقات:",
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 0, 8, 0),
        });
        for (int i = 0; i < _parts.Count; i++)
        {
            var (first, count) = _parts[i];
            var b = new Button
            {
                Content = PartName(i, _parts.Count) + (count > 1 ? $" ({count} ص)" : ""),
                Tag = first,
                Margin = new Thickness(2),
                Padding = new Thickness(8, 2, 8, 2),
                MinHeight = 26,
                ToolTip = i == 0 ? "الكتاب نفسه" : $"المرفق رقم {i}",
            };
            b.Click += async (_, _) => { _current = (int)b.Tag; await ShowAsync(); };
            PartsPanel.Children.Add(b);
        }
    }

    void HighlightPart()
    {
        if (_parts.Count <= 1) return;
        int part = _parts.FindLastIndex(p => p.FirstPage <= _current);
        int i = 0;
        foreach (var child in PartsPanel.Children)
            if (child is Button b)
            {
                bool on = i++ == part;
                b.Style = (Style)(on ? FindResource("PrimaryButton") : FindResource(typeof(Button)));
                b.MinHeight = 26;
                b.Padding = new Thickness(8, 2, 8, 2);
            }
        var label = PartName(part, _parts.Count);
        if (label.Length > 0) PageText.Text = $"{label} — {PageText.Text}";
    }

    void FitToWidth()
    {
        if (PageImage.Source is not BitmapSource b || Scroller.ActualWidth < 50) return;
        bool sideways = Rotation % 180 != 0;
        double w = sideways ? b.Height : b.Width;
        double s = (Scroller.ActualWidth - 56) / Math.Max(1, w);
        Scale.ScaleX = Scale.ScaleY = Math.Clamp(s, 0.05, 8);
    }

    void Zoom(double factor)
    {
        _fit = false;
        Scale.ScaleX = Scale.ScaleY = Math.Clamp(Scale.ScaleX * factor, 0.05, 8);
    }

    public async void NextPage() { if (_current < _pages.Count - 1) { _current++; await ShowAsync(); } }
    public async void PrevPage() { if (_current > 0) { _current--; await ShowAsync(); } }

    public void RotateBy(int deg)
    {
        Rotation = ((Rotation + deg) % 360 + 360) % 360;
        Rotate.Angle = Rotation;
        if (_fit) FitToWidth();
    }

    void Prev_Click(object s, RoutedEventArgs e) => PrevPage();
    void Next_Click(object s, RoutedEventArgs e) => NextPage();
    void ZoomIn_Click(object s, RoutedEventArgs e) => Zoom(1.2);
    void ZoomOut_Click(object s, RoutedEventArgs e) => Zoom(1 / 1.2);
    void Fit_Click(object s, RoutedEventArgs e) { _fit = true; FitToWidth(); }
    void RotateRight_Click(object s, RoutedEventArgs e) => RotateBy(90);
    void RotateLeft_Click(object s, RoutedEventArgs e) => RotateBy(-90);

    void Scroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        Zoom(e.Delta > 0 ? 1.1 : 1 / 1.1);
        e.Handled = true;
    }

    void Scroller_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fit) FitToWidth();
    }

    /// <summary>طباعة الصفحة الحالية.</summary>
    public void PrintCurrent()
    {
        if (PageImage.Source is not BitmapSource b) return;
        var dlg = new PrintDialog();
        if (dlg.ShowDialog() != true) return;
        var img = new Image { Source = b, Stretch = System.Windows.Media.Stretch.Uniform };
        var size = new Size(dlg.PrintableAreaWidth, dlg.PrintableAreaHeight);
        img.Measure(size);
        img.Arrange(new Rect(size));
        dlg.PrintVisual(img, "Doc Scan Tara");
    }
}
