using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using DocScanTara.Archive;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
    ICollectionView _view = null!;
    CancellationTokenSource? _thumbCts;
    bool _ready;

    public ImportView()
    {
        InitializeComponent();
        _view = CollectionViewSource.GetDefaultView(_items);
        _view.Filter = o => o is ThumbItem t && PassesFilter(t);
        FilesList.ItemsSource = _view;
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

        BuildDropTargets();
        BuildContextMenu();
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
        _pending = 0;
        Preview.Clear();
        StatusText.Text = "جاري القراءة...";

        bool recursive = RecursiveBox.IsChecked == true;
        // نستبعد مجلدات السلال والأرشيف حتى ما نستورد ملفاتنا نفسها
        var exclude = new[] { AppServices.Settings.DataRoot }
            .Concat(AppServices.Cabinets.Select(AppServices.Settings.BasketPathFor))
            .Select(p => Path.GetFullPath(p).TrimEnd('\\') + "\\")
            .ToList();

        var files = await Task.Run(() => EnumerateFiles(folder, recursive, exclude));
        var items = files.Select(f =>
        {
            var fi = new FileInfo(f);
            return new ThumbItem
            {
                FilePath = f,
                Title = fi.Name,
                SubTitle = $"{fi.LastWriteTime:yyyy/MM/dd}  •  {fi.Length / 1024:N0} KB",
            };
        }).ToList();
        _pending = items.Count;
        UpdateStatus();
        _thumbCts = new CancellationTokenSource();
        await CheckStatusesAsync(items, _thumbCts.Token);
    }

    int _pending; // ملفات بعدها ما انفحصت

    // ------------------------------------------------------------------ هل الملف مؤرشف؟
    /// <summary>يحسب بصمة كل ملف ويقارنها بالأرشيف والسلال.</summary>
    async Task CheckStatusesAsync(List<ThumbItem> items, CancellationToken ct)
    {
        foreach (var batch in items.Chunk(40))
        {
            if (ct.IsCancellationRequested) return;
            var results = await Task.Run(() =>
            {
                foreach (var it in batch) it.Hash ??= FileHash.TryCompute(it.FilePath);
                return AppServices.Store.StatusOf(batch.Where(b => b.Hash != null).Select(b => b.Hash!));
            });
            if (ct.IsCancellationRequested) return;
            // نضيف الكتاب للقائمة بعد ما نعرف حالته، حتى المؤرشف ما يطلع بتبويب "غير مؤرشفة" ولا لحظة
            foreach (var it in batch)
            {
                it.Status = it.Hash != null && results.TryGetValue(it.Hash, out var st) ? st : new FileStatus(FileState.New, null, null);
                _items.Add(it);
            }
            _pending -= batch.Length;
            UpdateStatus();
            _ = ThumbItem.LoadThumbsAsync(batch.Where(PassesFilter), ct);
        }
    }

    bool PassesFilter(ThumbItem t)
    {
        if (TabAll?.IsChecked == true) return true;
        if (TabArchived?.IsChecked == true) return t.Status.State == FileState.Archived;
        if (TabBasket?.IsChecked == true) return t.Status.State == FileState.InBasket;
        return t.Status.State == FileState.New;
    }

    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (_view == null || FilesList == null) return;
        FilesList.UnselectAll();
        _view.Refresh();
        Preview.Clear();
        UpdateStatus();
        // الصور المصغرة للي صاروا ظاهرين
        if (_thumbCts != null)
            _ = ThumbItem.LoadThumbsAsync(_items.Where(i => i.Thumb == null && PassesFilter(i)), _thumbCts.Token);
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

    void UpdateStatus()
    {
        if (StatusText == null || FilesList == null || TabAll == null) return;
        int archived = _items.Count(i => i.Status.State == FileState.Archived);
        int fresh = _items.Count(i => i.Status.State == FileState.New);
        int basket = _items.Count(i => i.Status.State == FileState.InBasket);
        TabNew.Content = $"غير مؤرشفة ({fresh})";
        TabArchived.Content = $"مؤرشفة ({archived})";
        TabBasket.Content = $"بالسلة ({basket})";
        TabAll.Content = $"الكل ({_items.Count})";
        StatusText.Text = (_pending > 0 ? $"جاري فحص الملفات... باقي {_pending}   •   " : "") + $"المحدد: {FilesList.SelectedItems.Count}";
    }

    // ------------------------------------------------------------------ الإرسال
    async Task SendSelectedAsync(CabinetDefinition cab)
    {
        // نحافظ على ترتيب العرض مو ترتيب الضغط
        var selected = _items.Where(i => FilesList.SelectedItems.Contains(i)).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("حدد كتاب واحد على الأقل.", cab.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int already = selected.Count(s => s.Status.State is FileState.Archived or FileState.InBasket);
        if (already > 0 && MessageBox.Show($"{already} من الكتب المحددة مؤرشفة أو موجودة بالسلة سابقاً.\nترسلها مرة ثانية؟",
                "كتب مكررة", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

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

    // ------------------------------------------------------------------ مربعات الوارد / الصادر
    static readonly string[] TileGlyphs = { "\uE896", "\uE898" }; // سهم داخل / سهم خارج

    void BuildDropTargets()
    {
        DropTargets.Children.Clear();
        int i = 0;
        foreach (var cab in AppServices.Cabinets)
        {
            var glyph = new TextBlock
            {
                Text = TileGlyphs[i++ % TileGlyphs.Length],
                Style = (Style)FindResource("Glyph"),
                FontSize = 26,
                Foreground = (Brush)FindResource("Primary"),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var title = new TextBlock { Text = cab.Name, FontSize = 18, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            var hint = new TextBlock { Text = "اسحب الكتب هنا\nأو اضغط لإرسال المحدد", Style = (Style)FindResource("Hint"), TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(glyph);
            panel.Children.Add(title);
            panel.Children.Add(hint);

            var tile = new Border
            {
                Tag = cab,
                Child = panel,
                AllowDrop = true,
                Cursor = Cursors.Hand,
                MinHeight = 120,
                Margin = new Thickness(4),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(2),
                BorderBrush = (Brush)FindResource("BorderStrong"),
                Background = (Brush)FindResource("Surface"),
                ToolTip = $"إرسال الكتب المحددة إلى {cab.Name}",
            };
            tile.MouseEnter += (_, _) => Highlight(tile, true);
            tile.MouseLeave += (_, _) => Highlight(tile, false);
            tile.MouseLeftButtonUp += async (_, _) => await SendSelectedAsync(cab);
            tile.DragEnter += (_, e) => { e.Effects = AcceptsDrop(e) ? DragDropEffects.Move : DragDropEffects.None; Highlight(tile, true); e.Handled = true; };
            tile.DragOver += (_, e) => { e.Effects = AcceptsDrop(e) ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
            tile.DragLeave += (_, _) => Highlight(tile, false);
            tile.Drop += async (_, e) =>
            {
                Highlight(tile, false);
                if (e.Data.GetDataPresent(DragFormat)) await SendSelectedAsync(cab);
                else if (e.Data.GetData(DataFormats.FileDrop) is string[] files) await SendExternalAsync(cab, files);
            };
            DropTargets.Children.Add(tile);
        }
    }

    void Highlight(Border tile, bool on)
    {
        tile.BorderBrush = (Brush)FindResource(on ? "Primary" : "BorderStrong");
        tile.Background = (Brush)FindResource(on ? "AccentSoft" : "Surface");
    }

    const string DragFormat = "DocScanTaraItems";

    static bool AcceptsDrop(DragEventArgs e) =>
        e.Data.GetDataPresent(DragFormat) || e.Data.GetDataPresent(DataFormats.FileDrop);

    /// <summary>ملفات مسحوبة من مستكشف ويندوز مباشرة على مربع الوارد أو الصادر.</summary>
    async Task SendExternalAsync(CabinetDefinition cab, string[] files)
    {
        var list = files.Where(f => File.Exists(f) && DwBasket.SupportedExt.Contains(Path.GetExtension(f).ToLowerInvariant())).ToList();
        if (list.Count == 0) return;
        var groups = MergeBox.IsChecked == true ? new List<List<string>> { list } : list.Select(f => new List<string> { f }).ToList();
        var (docs, errors) = await Workflow.SendToBasketAsync(cab, groups, moveSource: false);
        Workflow.AskAndOpenStore(cab, docs, errors);
    }

    // ------------------------------------------------------------------ السحب من القائمة
    Point? _dragStart;
    ListBoxItem? _pressedSelected;

    void FilesList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _pressedSelected = null;
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (ItemsControl.ContainerFromElement(FilesList, e.OriginalSource as DependencyObject) is not ListBoxItem item) return;
        _dragStart = e.GetPosition(FilesList);
        if (item.IsSelected)
        {
            // الضغط على كتاب محدد: لا نلغي باقي التحديد حتى نكدر نسحبهم كلهم
            _pressedSelected = item;
            e.Handled = true;
        }
    }

    void FilesList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var d = e.GetPosition(FilesList) - start;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance * 2 &&
            Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
        if (_pressedSelected == null) return; // السحب من كتاب غير محدد = تحديد بالماوس (السلوك العادي)
        _dragStart = null;
        _pressedSelected = null;
        if (FilesList.SelectedItems.Count == 0) return;
        DragDrop.DoDragDrop(FilesList, new DataObject(DragFormat, FilesList.SelectedItems.Count), DragDropEffects.Move);
    }

    void FilesList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // ضغطة بدون سحب على كتاب محدد = نحدده وحده
        if (_pressedSelected != null)
        {
            FilesList.SelectedItems.Clear();
            _pressedSelected.IsSelected = true;
        }
        _dragStart = null;
        _pressedSelected = null;
    }

    // ------------------------------------------------------------------ كليك يمين
    void BuildContextMenu()
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft };
        foreach (var cab in AppServices.Cabinets)
        {
            var mi = new MenuItem { Header = $"إرسال المحدد إلى {cab.Name}", FontWeight = FontWeights.SemiBold };
            mi.Click += async (_, _) => await SendSelectedAsync(cab);
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var all = new MenuItem { Header = "تحديد الكل  (Ctrl+A)" };
        all.Click += (_, _) => FilesList.SelectAll();
        menu.Items.Add(all);
        var none = new MenuItem { Header = "إلغاء التحديد" };
        none.Click += (_, _) => FilesList.UnselectAll();
        menu.Items.Add(none);
        FilesList.ContextMenu = menu;
    }
}
