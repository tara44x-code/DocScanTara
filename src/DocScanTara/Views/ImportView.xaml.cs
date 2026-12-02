using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DocScanTara.Core;
using DocScanTara.DocuWare;
using Microsoft.Win32;

namespace DocScanTara.Views;

/// <summary>
/// اختيار بارتشن/مجلد ← عرض الكتب كصور مصغرة ← تحديد بالماوس ← إرسال للصادر أو الوارد ← الحفظ كتاب كتاب.
/// </summary>
public partial class ImportView : UserControl, IPage
{
    readonly ObservableCollection<ThumbItem> _items = new();
    CancellationTokenSource? _thumbCts;
    bool _ready;

    public ImportView()
    {
        InitializeComponent();
        FilesList.ItemsSource = _items;
        Loaded += (_, _) => Init();
    }

    void Init()
    {
        if (_ready || AppServices.Settings == null) return;
        _ready = true;

        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network))
            DrivesBox.Items.Add(d.Name);

        FolderBox.Text = AppServices.Settings.LastImportFolder;
        MoveBox.IsChecked = AppServices.Settings.MoveImportedFiles;

        SendButtons.Children.Clear();
        foreach (var cab in AppServices.Cabinets)
        {
            var b = new Button { Content = $"إرسال المحدد إلى {cab.Name}  ⟵", Tag = cab, Style = (Style)FindResource("PrimaryButton") };
            b.Click += Send_Click;
            SendButtons.Children.Add(b);
        }
        UpdateStatus();
    }

    public void OnShown() => Init();

    // ------------------------------------------------------------------ اختيار المكان
    void Drives_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DrivesBox.SelectedItem is string d) FolderBox.Text = d;
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "اختر مجلد الكتب" };
        if (Directory.Exists(FolderBox.Text)) dlg.InitialDirectory = FolderBox.Text;
        if (dlg.ShowDialog() == true)
        {
            FolderBox.Text = dlg.FolderName;
            LoadFiles();
        }
    }

    void FolderBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) LoadFiles();
    }

    void Load_Click(object sender, RoutedEventArgs e) => LoadFiles();

    async void LoadFiles()
    {
        var folder = FolderBox.Text.Trim();
        if (!Directory.Exists(folder))
        {
            MessageBox.Show("المجلد غير موجود.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        AppServices.Settings.LastImportFolder = folder;
        AppServices.Settings.Save();

        _thumbCts?.Cancel();
        _items.Clear();
        Preview.Clear();
        StatusText.Text = "جاري القراءة...";

        bool recursive = RecursiveBox.IsChecked == true;
        // نستبعد مجلدات السلال والأرشيف حتى ما نستورد ملفاتنا نفسها
        var exclude = new[] { AppServices.Settings.DataRoot }
            .Concat(AppServices.Cabinets.Select(AppServices.Settings.BasketPathFor))
            .Select(p => Path.GetFullPath(p).TrimEnd('\\') + "\\")
            .ToList();

        var files = await Task.Run(() => EnumerateFiles(folder, recursive, exclude));
        foreach (var f in files)
        {
            var fi = new FileInfo(f);
            _items.Add(new ThumbItem
            {
                FilePath = f,
                Title = fi.Name,
                SubTitle = $"{fi.LastWriteTime:yyyy/MM/dd}  •  {fi.Length / 1024:N0} KB",
            });
        }
        UpdateStatus();
        _thumbCts = new CancellationTokenSource();
        await ThumbItem.LoadThumbsAsync(_items, _thumbCts.Token);
    }

    static List<string> EnumerateFiles(string folder, bool recursive, List<string> exclude)
    {
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System | FileAttributes.Hidden,
        };
        return Directory.EnumerateFiles(folder, "*", opts)
            .Where(f => DwBasket.SupportedExt.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Where(f => !exclude.Any(x => Path.GetFullPath(f).StartsWith(x, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => File.GetLastWriteTime(f))
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Take(5000)
            .ToList();
    }

    // ------------------------------------------------------------------ التحديد والمعاينة
    async void FilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateStatus();
        if (FilesList.SelectedItems.Count > 0 && FilesList.SelectedItems[FilesList.SelectedItems.Count - 1] is ThumbItem it)
            await Preview.LoadAsync(new[] { it.FilePath });
    }

    void UpdateStatus() =>
        StatusText.Text = $"الملفات: {_items.Count}   •   المحدد: {FilesList.SelectedItems.Count}";

    // ------------------------------------------------------------------ الإرسال
    async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not CabinetDefinition cab) return;
        // نحافظ على ترتيب العرض مو ترتيب الضغط
        var selected = _items.Where(i => FilesList.SelectedItems.Contains(i)).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("حدد كتاب واحد على الأقل.", cab.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool move = MoveBox.IsChecked == true;
        AppServices.Settings.MoveImportedFiles = move;
        AppServices.Settings.Save();

        var groups = MergeBox.IsChecked == true
            ? new List<List<string>> { selected.Select(s => s.FilePath).ToList() }
            : selected.Select(s => new List<string> { s.FilePath }).ToList();

        IsEnabled = false;
        StatusText.Text = "جاري الإرسال...";
        var (docs, errors) = await Workflow.SendToBasketAsync(cab, groups, move);
        IsEnabled = true;

        // نشيل المرسل من القائمة
        foreach (var s in selected) _items.Remove(s);
        Preview.Clear();
        UpdateStatus();

        Workflow.AskAndOpenStore(cab, docs, errors);
    }
}
