using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using DocScanTara.Archive;
using DocScanTara.Core;
using DocScanTara.DocuWare;
using DocScanTara.Imaging;
using Microsoft.Win32;

namespace DocScanTara.Views;

/// <summary>
/// استيراد وفرز: تختار بارتشن أو مجلد من الشجرة ← البرنامج يقرا كل الكتب (مع المجلدات الفرعية)
/// ← يفرزها: غير مؤرشفة / مؤرشفة / بالسلة ← تبحث بيها ← ترسل غير المؤرشفة للوارد أو الصادر.
/// </summary>
public partial class ImportView : UserControl, IPage
{
    readonly ObservableCollection<ThumbItem> _items = new();
    ICollectionView _view = null!;
    CancellationTokenSource? _cts;
    bool _ready;
    int _pending;
    string _search = "";
    const int MaxFiles = 30000;
    const int ThumbModeLimit = 400;

    public ImportView()
    {
        InitializeComponent();
        _view = CollectionViewSource.GetDefaultView(_items);
        _view.Filter = o => o is ThumbItem t && PassesFilter(t);
        FilesList.ItemsSource = _view;
        ApplyViewMode();
        Loaded += (_, _) => Init();
    }

    void Init()
    {
        if (_ready || AppServices.Settings == null) return;
        _ready = true;
        MoveBox.IsChecked = AppServices.Settings.MoveImportedFiles;
        BuildTree();
        BuildDropTargets();
        BuildContextMenu();
        var last = AppServices.Settings.LastImportFolder;
        if (Directory.Exists(last)) FolderBox.Text = last;
        UpdateStatus();
    }

    public void OnShown() => Init();

    // ------------------------------------------------------------------ شجرة البارتشنات والمجلدات
    static readonly object Dummy = new();

    void BuildTree()
    {
        FolderTree.Items.Clear();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network))
        {
            string label;
            try { label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name : $"{d.Name}  {d.VolumeLabel}"; }
            catch { label = d.Name; }
            FolderTree.Items.Add(MakeNode(d.RootDirectory.FullName, label, "\uEDA2"));
        }
    }

    TreeViewItem MakeNode(string path, string text, string glyph = "\uE8B7")
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), FontSize = 14, Margin = new Thickness(0, 0, 6, 0), Foreground = (Brush)FindResource("Warning") });
        sp.Children.Add(new TextBlock { Text = text, FlowDirection = FlowDirection.LeftToRight });
        var node = new TreeViewItem { Header = sp, Tag = path, Padding = new Thickness(2, 3, 2, 3) };
        node.Items.Add(Dummy);
        node.Expanded += Node_Expanded;
        return node;
    }

    void Node_Expanded(object sender, RoutedEventArgs e)
    {
        if (sender is not TreeViewItem node || node.Items.Count != 1 || node.Items[0] != Dummy) return;
        node.Items.Clear();
        try
        {
            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            foreach (var dir in Directory.EnumerateDirectories((string)node.Tag, "*", opts).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
                if (!IsSkippedFolder(dir)) node.Items.Add(MakeNode(dir, Path.GetFileName(dir)));
        }
        catch { /* بدون صلاحية */ }
        e.Handled = true;
    }

    void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (FolderTree.SelectedItem is TreeViewItem { Tag: string path })
        {
            FolderBox.Text = path;
            LoadFiles();
        }
    }

    /// <summary>مجلدات النظام والبرامج ما بيها كتب، نتخطاها حتى يصير الفحص أسرع.</summary>
    static readonly HashSet<string> SkippedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "AppData", "$Recycle.Bin",
        "System Volume Information", "Recovery", "PerfLogs", "MSOCache", "node_modules", ".git",
    };

    static bool IsSkippedFolder(string dir) => SkippedNames.Contains(Path.GetFileName(dir.TrimEnd('\\')));

    // ------------------------------------------------------------------ اختيار المكان
    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "اختر البارتشن أو مجلد الكتب" };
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
    void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    // ------------------------------------------------------------------ القراءة والفرز
    async void LoadFiles()
    {
        var folder = FolderBox.Text.Trim();
        if (!Directory.Exists(folder))
        {
            if (folder.Length > 0) MessageBox.Show("المجلد غير موجود.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        AppServices.Settings.LastImportFolder = folder;
        AppServices.Settings.Save();

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _items.Clear();
        _dwBasketDirs.Clear();
        _pending = 0;
        Preview.Clear();
        SetBusy(true);

        bool recursive = RecursiveBox.IsChecked == true;
        // نستبعد مجلد بيانات البرنامج فقط (أرشيفه وسلاله الداخلية). سلال DocuWare تنقرا عادي.
        var st = AppServices.Settings;
        var exclude = new[] { st.ArchiveRoot, st.DefaultBasketRoot, AppServices.TempFolder }
            .Select(p => Path.GetFullPath(p).TrimEnd('\\') + "\\")
            .ToList();

        try
        {
            var progress = new Progress<int>(n => StatusText.Text = $"جاري قراءة المجلدات... لكيت {n:N0} ملف");
            var seen = new int[2]; // [0] كل الملفات، [1] المجلدات
            var files = await Task.Run(() => EnumerateFiles(folder, recursive, exclude, progress, ct, seen), ct);
            if (ct.IsCancellationRequested) return;

            // مجلد كبير = قائمة (أسرع). مجلد صغير = صور مصغرة
            if (files.Count > ThumbModeLimit) ViewList.IsChecked = true;
            else ViewThumbs.IsChecked = true;

            var root = folder.TrimEnd('\\');
            var items = files.Select(f =>
            {
                var dir = Path.GetDirectoryName(f.FullName) ?? "";
                var rel = dir.Length > root.Length ? dir[(root.Length + 1)..] : "";
                return new ThumbItem
                {
                    FilePath = f.FullName,
                    Title = f.Name,
                    Folder = rel.Length == 0 ? "(المجلد الرئيسي)" : rel,
                    Modified = f.LastWriteTime,
                    SubTitle = $"{f.LastWriteTime:yyyy/MM/dd}  •  {f.Length / 1024:N0} KB",
                };
            }).ToList();

            _pending = items.Count;
            LoadProgress.Maximum = Math.Max(1, items.Count);
            LoadProgress.Value = 0;
            if (items.Count == 0)
                EmptyText.Text = $"ما لكيت صور أو PDF بهذا المكان\n(فحصت {seen[0]:N0} ملف بـ {seen[1]:N0} مجلد" +
                                 (recursive ? ")" : " — فعّل \"مع المجلدات الفرعية\")");
            UpdateStatus();
            await CheckStatusesAsync(items, ct);
            if (files.Count >= MaxFiles)
                StatusText.Text += $"   •   (أول {MaxFiles:N0} ملف فقط — اختر مجلد أصغر)";
        }
        catch (OperationCanceledException) { StatusText.Text = "تم الإيقاف."; }
        catch (Exception ex)
        {
            AppServices.Log(ex);
            StatusText.Text = "خطأ بالقراءة: " + ex.Message;
        }
        finally
        {
            if (!ct.IsCancellationRequested) SetBusy(false);
            else if (_cts?.Token == ct) SetBusy(false);
        }
    }

    void SetBusy(bool busy)
    {
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        LoadProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>يقرا كل الصور و PDF بالمكان (ومجلداته الفرعية)، ويتخطى مجلدات النظام.</summary>
    static List<FileInfo> EnumerateFiles(string folder, bool recursive, List<string> exclude, IProgress<int> progress, CancellationToken ct, int[] seen)
    {
        var result = new List<FileInfo>();
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        var stack = new Stack<string>();
        stack.Push(folder);
        while (stack.Count > 0 && result.Count < MaxFiles)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            seen[1]++;
            var full = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
            if (exclude.Any(x => full.StartsWith(x, StringComparison.OrdinalIgnoreCase))) continue;
            try
            {
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opts))
                {
                    seen[0]++;
                    var ext = f.Extension.ToLowerInvariant();
                    if (!DwBasket.SupportedExt.Contains(ext))
                    {
                        // امتداد غريب (مثل ملفات DocuWare): نفحص المحتوى، إلا الأنواع الواضحة إنها مو كتب
                        if (NotDocs.Contains(ext) || f.Length < 200 || f.Name.StartsWith("DOCU", StringComparison.OrdinalIgnoreCase)) continue;
                        if (ImageTools.Sniff(f.FullName) == null) continue;
                    }
                    result.Add(f);
                    if (result.Count % 200 == 0) progress.Report(result.Count);
                    if (result.Count >= MaxFiles) break;
                }
                if (recursive)
                    foreach (var sub in Directory.EnumerateDirectories(dir, "*", opts).OrderByDescending(x => x))
                        if (!IsSkippedFolder(sub)) stack.Push(sub);
            }
            catch { /* مجلد بدون صلاحية */ }
        }
        progress.Report(result.Count);
        return result.OrderBy(f => f.DirectoryName, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.LastWriteTime).ToList();
    }

    static readonly HashSet<string> NotDocs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".sys", ".ini", ".inf", ".lnk", ".log", ".txt", ".xml", ".json", ".db", ".mdb", ".ldb",
        ".js", ".css", ".htm", ".html", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".zip", ".rar", ".7z",
        ".mp3", ".mp4", ".avi", ".mkv", ".wav", ".msi", ".iso", ".cab", ".bat", ".cmd", ".ps1", ".tmp", ".bak",
        ".frm", ".myd", ".myi", ".ibd", ".dwxml", ".cfg", ".config",
    };

    // ------------------------------------------------------------------ مجلدات DocuWare
    /// <summary>مجلد حفظ خزانة DocuWare، مثل "File_cab.000001" أو "وارد.000001".</summary>
    static readonly System.Text.RegularExpressions.Regex DwStorageFolder = new(@"\.\d{6}$");

    static string? DocuWareStorageOf(string path)
    {
        var dir = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(dir))
        {
            var name = Path.GetFileName(dir);
            if (DwStorageFolder.IsMatch(name)) return name;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    readonly Dictionary<string, bool> _dwBasketDirs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>هل الملف داخل سلة DocuWare (مجلد بيه BASKET.INI)؟</summary>
    bool InDocuWareBasket(string path)
    {
        var dir = Path.GetDirectoryName(path) ?? "";
        if (!_dwBasketDirs.TryGetValue(dir, out var yes))
            _dwBasketDirs[dir] = yes = File.Exists(Path.Combine(dir, "BASKET.INI"));
        return yes;
    }

    /// <summary>
    /// يحسب بصمة كل ملف (ويتذكرها حتى المرة الجاية تكون فورية)، ويقارنها بالأرشيف والسلال،
    /// ويجيب بيانات الكتب المؤرشفة حتى تكدر تبحث بيها.
    /// </summary>
    async Task CheckStatusesAsync(List<ThumbItem> items, CancellationToken ct)
    {
        var db = AppServices.Store.Db;
        foreach (var batch in items.Chunk(150))
        {
            ct.ThrowIfCancellationRequested();
            var (statuses, docs) = await Task.Run(() =>
            {
                var infos = batch.Select(b => new FileInfo(b.FilePath)).ToList();
                var keys = infos.Select(fi => (fi.FullName, fi.Exists ? fi.Length : 0L, fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0L)).ToList();
                var cached = db.CachedHashes(keys);
                var fresh = new List<(string, long, long, string)>();
                foreach (var (it, key) in batch.Zip(keys))
                {
                    if (ct.IsCancellationRequested) break;
                    if (cached.TryGetValue(it.FilePath, out var h)) { it.Hash = h; continue; }
                    it.Hash = FileHash.TryCompute(it.FilePath);
                    if (it.Hash != null) fresh.Add((key.Item1, key.Item2, key.Item3, it.Hash));
                }
                if (fresh.Count > 0) db.CacheHashes(fresh);
                var st = AppServices.Store.StatusOf(batch.Where(b => b.Hash != null).Select(b => b.Hash!));
                var ids = st.Values.Where(v => v.State == FileState.Archived && v.DocId != null).Select(v => v.DocId!.Value);
                return (st, db.GetMany(ids));
            }, ct);
            ct.ThrowIfCancellationRequested();

            foreach (var it in batch)
            {
                ApplyStatus(it, statuses, docs);
                _items.Add(it);
            }
            _pending -= batch.Length;
            LoadProgress.Value += batch.Length;
            UpdateStatus();
            if (ViewThumbs.IsChecked == true) _ = ThumbItem.LoadThumbsAsync(batch.Where(PassesFilter), ct);
        }
    }

    void ApplyStatus(ThumbItem it, Dictionary<string, FileStatus> statuses, Dictionary<long, ArchivedDocument> docs)
    {
        it.Status = it.Hash != null && statuses.TryGetValue(it.Hash, out var st) ? st : new FileStatus(FileState.New, null, null);
        it.Info = "";
        if (it.Status.State == FileState.New)
        {
            if (DocuWareStorageOf(it.FilePath) is { } storage)
            {
                it.Status = new FileStatus(FileState.DocuWareArchived, null, null);
                it.Info = $"بخزانة DocuWare: {storage}";
            }
            else if (InDocuWareBasket(it.FilePath))
            {
                it.Info = $"من سلة DocuWare: {Path.GetFileName(Path.GetDirectoryName(it.FilePath))} (بعده ما مؤرشف)";
            }
        }
        if (it.Status is { State: FileState.Archived, DocId: long id } && docs.TryGetValue(id, out var doc))
        {
            var cab = AppServices.Cabinets.FirstOrDefault(c => c.Id == doc.CabinetId);
            it.Info = cab == null ? "" : string.Join("  •  ", cab.Fields
                .Where(f => f.Type != FieldType.Memo && doc[f.Key].Length > 0)
                .Take(4)
                .Select(f => f.Type == FieldType.Date ? ArabicText.DisplayFromStorage(doc[f.Key]) : doc[f.Key]));
        }
        it.SearchKey = ArabicText.Normalize($"{it.Title} {it.Folder} {it.Info}");
    }

    /// <summary>بعد الإرسال أو الحفظ: نعيد فحص حالة الكتب المحددة حتى تنتقل للتبويب الصح.</summary>
    async Task RecheckAsync(List<ThumbItem> items)
    {
        var gone = items.Where(i => !File.Exists(i.FilePath)).ToList();
        foreach (var g in gone) _items.Remove(g);
        var left = items.Except(gone).Where(i => i.Hash != null).ToList();
        if (left.Count == 0) { UpdateStatus(); return; }
        var (statuses, docs) = await Task.Run(() =>
        {
            var st = AppServices.Store.StatusOf(left.Select(i => i.Hash!));
            var ids = st.Values.Where(v => v.State == FileState.Archived && v.DocId != null).Select(v => v.DocId!.Value);
            return (st, AppServices.Store.Db.GetMany(ids));
        });
        foreach (var it in left) ApplyStatus(it, statuses, docs);
        _view.Refresh();
        UpdateStatus();
    }

    // ------------------------------------------------------------------ التبويبات والبحث والعرض
    bool PassesFilter(ThumbItem t)
    {
        if (_search.Length > 0 && !t.SearchKey.Contains(_search)) return false;
        if (TabAll?.IsChecked == true) return true;
        if (TabArchived?.IsChecked == true) return t.Status.State is FileState.Archived or FileState.DocuWareArchived;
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
        LoadVisibleThumbs();
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _search = ArabicText.Normalize(SearchBox.Text);
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_view == null) return;
        _view.Refresh();
        UpdateStatus();
        LoadVisibleThumbs();
    }

    void View_Checked(object sender, RoutedEventArgs e)
    {
        if (FilesList == null) return;
        ApplyViewMode();
        LoadVisibleThumbs();
    }

    void ApplyViewMode()
    {
        bool thumbs = ViewThumbs.IsChecked == true;
        FilesList.ItemTemplate = (DataTemplate)FindResource(thumbs ? "ThumbTemplate" : "RowTemplate");
        FilesList.ItemContainerStyle = (Style)FindResource(thumbs ? "ThumbItemStyle" : "RowItemStyle");
        FilesList.ItemsPanel = (ItemsPanelTemplate)FindResource(thumbs ? "WrapPanelTemplate" : "ListPanel");
        ScrollViewer.SetCanContentScroll(FilesList, !thumbs);
    }

    void LoadVisibleThumbs()
    {
        if (ViewThumbs?.IsChecked != true || _cts == null) return;
        var visible = _items.Where(i => i.Thumb == null && PassesFilter(i)).Take(ThumbModeLimit).ToList();
        _ = ThumbItem.LoadThumbsAsync(visible, _cts.Token);
    }

    async void FilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateStatus();
        if (FilesList.SelectedItems.Count > 0 && FilesList.SelectedItems[FilesList.SelectedItems.Count - 1] is ThumbItem it)
            await Preview.LoadAsync(new[] { it.FilePath });
    }

    void UpdateStatus()
    {
        if (StatusText == null || FilesList == null || TabAll == null) return;
        int archived = _items.Count(i => i.Status.State is FileState.Archived or FileState.DocuWareArchived);
        int fresh = _items.Count(i => i.Status.State == FileState.New);
        int basket = _items.Count(i => i.Status.State == FileState.InBasket);
        TabNew.Content = $"غير مؤرشفة ({fresh:N0})";
        TabArchived.Content = $"مؤرشفة ({archived:N0})";
        TabBasket.Content = $"بالسلة ({basket:N0})";
        TabAll.Content = $"الكل ({_items.Count:N0})";
        int shown = _view?.Cast<object>().Count() ?? 0;
        EmptyPanel.Visibility = shown == 0 && _pending == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_items.Count > 0 && shown == 0 && _pending == 0)
            EmptyText.Text = _search.Length > 0 ? "ما لكيت كتاب يطابق البحث بهذا التبويب" : "ما كو كتب بهذا التبويب";
        StatusText.Text = (_pending > 0 ? $"جاري الفرز... باقي {_pending:N0}   •   " : "") +
                          $"المعروض: {shown:N0}   •   المحدد: {FilesList.SelectedItems.Count:N0}";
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

        int already = selected.Count(s => s.Status.State is FileState.Archived or FileState.InBasket or FileState.DocuWareArchived);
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
        Preview.Clear();
        await RecheckAsync(selected);

        Workflow.AskAndOpenStore(cab, docs, errors);
        await RecheckAsync(selected); // بعد الحفظ تنتقل لتبويب "مؤرشفة"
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
