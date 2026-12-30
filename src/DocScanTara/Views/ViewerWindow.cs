using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DocScanTara.Views;

/// <summary>
/// نافذة عرض كتاب (مؤرشف أو غير مؤرشف): كل صفحاته ومرفقاته، وحالته فوك.
/// </summary>
public sealed class ViewerWindow : Window
{
    readonly PageViewer _viewer = new();
    readonly IReadOnlyList<string> _files;

    public ViewerWindow(ThumbItem item)
    {
        _files = item.Files;
        Title = item.Title;
        Width = 1000;
        Height = 760;
        WindowState = WindowState.Maximized;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        FontFamily = new FontFamily("Segoe UI, Tahoma");
        FontSize = 13;
        Background = (Brush)FindResource("Back");
        Foreground = (Brush)FindResource("TextMain");
        try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/app.ico")); } catch { }

        // الشريط العلوي: الاسم + الحالة (مؤرشف / غير مؤرشف) + وارد أو صادر
        var title = new TextBlock { Text = item.Title, Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.Bold };
        var status = new TextBlock { Foreground = Brushes.White, FontSize = 13, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        status.Text = string.Join("   •   ", new[] { item.KindText, item.StatusText, item.Info, item.Folder }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var head = new StackPanel();
        head.Children.Add(title);
        head.Children.Add(status);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(MakeButton("طباعة الصفحة", (_, _) => _viewer.PrintCurrent()));
        buttons.Children.Add(MakeButton("فتح الملف", (_, _) =>
        {
            var f = _files.FirstOrDefault(File.Exists);
            if (f != null) Process.Start(new ProcessStartInfo(f) { UseShellExecute = true });
        }));
        buttons.Children.Add(MakeButton("فتح مكانه", (_, _) =>
        {
            var f = _files.FirstOrDefault(File.Exists);
            if (f != null) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{f}\"") { UseShellExecute = true });
        }));
        buttons.Children.Add(MakeButton("إغلاق", (_, _) => Close()));

        var bar = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(head);

        var top = new Border
        {
            Background = (Brush)FindResource(item.Status.State is Archive.FileState.New ? "Warning" : "Primary"),
            Padding = new Thickness(14, 8, 14, 8),
            Child = bar,
        };

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        _viewer.Margin = new Thickness(6);
        root.Children.Add(_viewer);
        Content = root;

        Loaded += async (_, _) => await _viewer.LoadAsync(_files.Where(File.Exists).ToList());
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }

    static Button MakeButton(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Margin = new Thickness(3) };
        b.Click += click;
        return b;
    }
}
