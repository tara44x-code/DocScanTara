using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Xml.Linq;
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
    /// <summary>كل الملفات (صفحة صفحة). القائمة المعروضة (_items) هي الكتب بعد التجميع.</summary>
    readonly List<ThumbItem> _files = new();
    /// <summary>كتب جمعتها إنت يدوياً: الأول الكتاب، والباقي مرفقاته.</summary>
    readonly List<List<ThumbItem>> _manual = new();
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
        GroupBox.SelectedIndex = Math.Clamp(AppServices.Settings.ImportGroupMode, 0, 2);
        BuildTree();
        BuildDropTargets();
        BuildContextMenu();
        BuildKindFilters();
        BuildTreeMenu();
        var last = AppServices.Settings.LastImportFolder;
        if (Directory.Exists(last))
        {
            FolderBox.Text = last;
            // آخر مكان انفحص قبل: يفتح من الذاكرة مباشرة
            if (AppServices.Settings.ScannedFolders.Contains(last, StringComparer.OrdinalIgnoreCase)) LoadFiles();
        }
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

    void Load_Click(object sender, RoutedEventArgs e) => LoadFiles(rescan: true);
    void Recursive_Click(object sender, RoutedEventArgs e) => LoadFiles();
    void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    // ------------------------------------------------------------------ القراءة والفرز
    /// <summary>
    /// يفتح المكان. أول مرة يعد ويفحص الملفات، وبعدها يفتحه من الذاكرة مباشرة (بدون عد).
    /// زر "تحديث" (rescan) يعيد العد حتى يلكى الملفات الجديدة.
    /// </summary>
    async void LoadFiles(bool rescan = false)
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
        _files.Clear();
        _manual.Clear();
        _dwBasketDirs.Clear();
        _dwDocs.Clear();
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
            StatusText.ClearValue(TextBlock.ForegroundProperty);
            var progress = new Progress<int>(n => StatusText.Text = $"جاري قراءة المجلدات... لكيت {n:N0} ملف");
            var seen = new int[2]; // [0] كل الملفات، [1] المجلدات
            bool fromMemory = !rescan && st.ScannedFolders.Contains(folder, StringComparer.OrdinalIgnoreCase);
            List<FileRec> files;
            if (fromMemory)
            {
                StatusText.Text = "فتح من الذاكرة...";
                files = await Task.Run(() => FromMemory(folder, recursive, exclude), ct);
            }
            else
            {
                files = await Task.Run(() => EnumerateFiles(folder, recursive, exclude, progress, ct, seen)
                    .Select(f => new FileRec(f.FullName, f.Name, f.LastWriteTime, f.Length)).ToList(), ct);
            }
            if (ct.IsCancellationRequested) return;

            // مجلد كبير = قائمة (أسرع). مجلد صغير = صور مصغرة
            if (files.Count > ThumbModeLimit) ViewList.IsChecked = true;
            else ViewThumbs.IsChecked = true;

            var root = folder.TrimEnd('\\');
            var items = files.Select(f =>
            {
                var dir = Path.GetDirectoryName(f.Path) ?? "";
                var rel = dir.Length > root.Length ? dir[(root.Length + 1)..] : "";
                return new ThumbItem
                {
                    FilePath = f.Path,
                    Title = f.Name,
                    Folder = rel.Length == 0 ? "(المجلد الرئيسي)" : rel,
                    Modified = f.Modified,
                    SubTitle = $"{f.Modified:yyyy/MM/dd}  •  {f.Size / 1024:N0} KB",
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
            if (!fromMemory && !ct.IsCancellationRequested && !st.ScannedFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
            {
                st.ScannedFolders.Add(folder);
                st.Save();
            }
            if (fromMemory) StatusText.Text += "   •   (من الذاكرة — اضغط \"تحديث\" حتى يلكى الملفات الجديدة)";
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

    sealed record FileRec(string Path, string Name, DateTime Modified, long Size);

    /// <summary>الملفات اللي انفحصت قبل تحت هذا المكان (من ذاكرة البصمات)، بدون عد المجلدات.</summary>
    static List<FileRec> FromMemory(string folder, bool recursive, List<string> exclude)
    {
        var root = folder.TrimEnd('\\');
        return AppServices.Store.Db.CachedUnder(folder)
            .Where(r => recursive || string.Equals(Path.GetDirectoryName(r.Path), root, StringComparison.OrdinalIgnoreCase))
            .Where(r => !exclude.Any(x => r.Path.StartsWith(x, StringComparison.OrdinalIgnoreCase)))
            .Where(r => File.Exists(r.Path))
            .Select(r => new FileRec(r.Path, Path.GetFileName(r.Path), new DateTime(r.MTime, DateTimeKind.Utc).ToLocalTime(), r.Size))
            .OrderBy(r => Path.GetDirectoryName(r.Path), StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Modified)
            .Take(MaxFiles)
            .ToList();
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
        int round = 0;
        foreach (var batch in items.Chunk(150))
        {
            ct.ThrowIfCancellationRequested();
            var (statuses, docs, dwByPath) = await Task.Run(() =>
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
                // كتب أرشيف DocuWare: نعرفها من مسار ملفها
                var byPath = db.DocsByFiles(batch.Select(b => b.FilePath));
                return (st, db.GetMany(ids.Concat(byPath.Values)), byPath);
            }, ct);
            ct.ThrowIfCancellationRequested();

            foreach (var it in batch)
            {
                ApplyStatus(it, statuses, docs, dwByPath);
                _files.Add(it);
            }
            _pending -= batch.Length;
            LoadProgress.Value += batch.Length;
            if (++round % 10 == 0 || _pending <= 0) RebuildGroups();
            else UpdateStatus();
        }
        RebuildGroups();
    }

    // ------------------------------------------------------------------ تجميع الصفحات بكتب
    /// <summary>كتاب DocuWare: صفحاته (ملفاته) + بياناته إذا لكيناها (رقم الكتاب، التاريخ...).</summary>
    sealed record DwDoc(List<string> Images, string Fields);

    readonly Dictionary<string, List<DwDoc>> _dwDocs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// يدور بالمجلد على بطاقات DocuWare (ملفات XML تبدي بـ DWDocument)، بالسلة أو بمجلد حفظ الخزانة.
    /// كل بطاقة = كتاب واحد بكل صفحاته، ونقرا منها بيانات الكتاب إذا موجودة.
    /// </summary>
    List<DwDoc> DocuWareDocsIn(string dir)
    {
        if (_dwDocs.TryGetValue(dir, out var list)) return list;
        list = new();
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                var fi = new FileInfo(f);
                if (fi.Length < 20 || fi.Length > 8_000_000 || !LooksLikeDwXml(f)) continue;
                try
                {
                    var x = System.Xml.Linq.XDocument.Load(f);
                    var images = x.Descendants("ImageInfos").Descendants("FileInfo")
                        .Select(e => (string?)e.Attribute("dwFileName") ?? Path.GetFileName((string?)e.Attribute("fileName") ?? ""))
                        .Where(n => !string.IsNullOrEmpty(n))
                        .Select(n => Path.Combine(dir, n))
                        .Where(File.Exists)
                        .ToList();
                    var fields = x.Descendants("FieldProperties").Descendants()
                        .Where(e => !e.HasElements && e.Value.Trim().Length > 0)
                        .Select(e => e.Value.Trim())
                        .Distinct()
                        .ToList();
                    if (images.Count > 0) list.Add(new DwDoc(images, string.Join("  •  ", fields)));
                }
                catch { /* بطاقة تالفة */ }
            }
        }
        catch { }
        return _dwDocs[dir] = list;
    }

    static bool LooksLikeDwXml(string path)
    {
        try
        {
            var buf = new byte[96];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 128);
            int n = fs.Read(buf, 0, buf.Length);
            return System.Text.Encoding.UTF8.GetString(buf, 0, n).Contains("<DWDocument", StringComparison.Ordinal);
        }
        catch { return false; }
    }

    void Group_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        AppServices.Settings.ImportGroupMode = GroupBox.SelectedIndex;
        AppServices.Settings.Save();
        RebuildGroups();
    }

    /// <summary>يبني الكتب من الملفات: سلال DocuWare حسب بطاقاتها، والباقي حسب طريقة التجميع المختارة.</summary>
    void RebuildGroups()
    {
        var groups = new List<List<ThumbItem>>();
        var used = new HashSet<ThumbItem>();

        // ٠) الكتب اللي جمعتها يدوياً (كتاب + مرفقاته)
        var alive = new HashSet<ThumbItem>(_files);
        _manual.RemoveAll(g => g.Count(alive.Contains) < 2);
        foreach (var g in _manual)
        {
            var parts = g.Where(p => alive.Contains(p) && !used.Contains(p)).ToList();
            if (parts.Count == 0) continue;
            groups.Add(parts);
            used.UnionWith(parts);
        }

        // ١) مجلدات DocuWare (السلة ومكان حفظ الخزانة): كل بطاقة = كتاب واحد بكل صفحاته، ووياه بياناته
        foreach (var dirGroup in _files.GroupBy(f => Path.GetDirectoryName(f.FilePath) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var sample = dirGroup.First().FilePath;
            if (!InDocuWareBasket(sample) && DocuWareStorageOf(sample) == null) continue;
            var byPath = dirGroup.ToDictionary(f => f.FilePath, StringComparer.OrdinalIgnoreCase);
            foreach (var doc in DocuWareDocsIn(dirGroup.Key))
            {
                var parts = doc.Images.Select(p => byPath.GetValueOrDefault(p)).OfType<ThumbItem>().Where(p => !used.Contains(p)).ToList();
                if (parts.Count == 0) continue;
                if (doc.Fields.Length > 0)
                    foreach (var p in parts)
                    {
                        p.Info = "DocuWare: " + doc.Fields;
                        p.SearchKey = ArabicText.Normalize($"{p.Title} {p.Folder} {p.Info}");
                    }
                groups.Add(parts);
                used.UnionWith(parts);
            }
        }

        // ٢) الباقي
        var rest = _files.Where(f => !used.Contains(f));
        int mode = GroupBox.SelectedIndex;
        if (mode == 1)
        {
            foreach (var g in rest.GroupBy(f => Path.GetDirectoryName(f.FilePath) ?? "", StringComparer.OrdinalIgnoreCase))
                groups.Add(g.OrderBy(f => f.Title, NaturalComparer.Instance).ToList());
        }
        else if (mode == 2)
        {
            // صفحات بنفس المجلد انمسحت ورا بعض (الفرق أقل من دقيقتين) = كتاب واحد
            foreach (var g in rest.GroupBy(f => Path.GetDirectoryName(f.FilePath) ?? "", StringComparer.OrdinalIgnoreCase))
            {
                List<ThumbItem>? cur = null;
                DateTime last = default;
                foreach (var f in g.OrderBy(f => f.Modified).ThenBy(f => f.Title, NaturalComparer.Instance))
                {
                    if (cur == null || (f.Modified - last).TotalMinutes > 2)
                    {
                        cur = new List<ThumbItem>();
                        groups.Add(cur);
                    }
                    cur.Add(f);
                    last = f.Modified;
                }
            }
        }
        else
        {
            groups.AddRange(rest.Select(f => new List<ThumbItem> { f }));
        }

        FilesList.UnselectAll();
        _items.Clear();
        foreach (var g in groups.OrderBy(g => Path.GetDirectoryName(g[0].FilePath), StringComparer.OrdinalIgnoreCase).ThenBy(g => g[0].Modified))
            _items.Add(MakeBook(g));
        UpdateStatus();
        LoadVisibleThumbs();
    }

    /// <summary>كتاب للعرض من صفحة أو أكثر. الحالة: إذا أي صفحة غير مؤرشفة فالكتاب غير مؤرشف.</summary>
    static ThumbItem MakeBook(List<ThumbItem> parts)
    {
        if (parts.Count == 1)
        {
            parts[0].Parts = parts;
            return parts[0];
        }
        var first = parts[0];
        var book = new ThumbItem
        {
            FilePath = first.FilePath,
            Title = $"{first.Title}  + {parts.Count - 1} مرفق",
            Folder = first.Folder,
            Modified = first.Modified,
            SubTitle = $"كتاب + {parts.Count - 1} مرفقات  •  {first.Modified:yyyy/MM/dd}",
            Parts = parts,
        };
        book.Status = parts.FirstOrDefault(p => p.Status.State == FileState.New)?.Status
                      ?? parts.FirstOrDefault(p => p.Status.State == FileState.InBasket)?.Status
                      ?? first.Status;
        var info = parts.Select(p => p.Info).FirstOrDefault(i => i.Length > 0) ?? "";
        book.Info = $"كتاب + {parts.Count - 1} مرفقات" + (info.Length > 0 ? "  •  " + info : "");
        book.SearchKey = string.Join(" ", parts.Select(p => p.SearchKey));
        book.CabinetId = parts.Select(p => p.CabinetId).FirstOrDefault(c => c != null);
        return book;
    }

    void ApplyStatus(ThumbItem it, Dictionary<string, FileStatus> statuses, Dictionary<long, ArchivedDocument> docs,
        Dictionary<string, long>? dwByPath = null)
    {
        it.Status = it.Hash != null && statuses.TryGetValue(it.Hash, out var st) ? st : new FileStatus(FileState.New, null, null);
        // كتاب بأرشيف DocuWare (انقرى فهرسه): مؤرشف، ووياه بياناته
        if (dwByPath != null && dwByPath.TryGetValue(it.FilePath, out var dwId) && docs.TryGetValue(dwId, out var dwDoc))
            it.Status = new FileStatus(FileState.Archived, dwDoc.CabinetId, dwId);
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
            it.Info = cab == null ? "" : (doc.IsDocuWare ? "DocuWare  •  " : "") + string.Join("  •  ", cab.Fields
                .Where(f => f.Type != FieldType.Memo && doc[f.Key].Length > 0)
                .Take(4)
                .Select(f => f.Type == FieldType.Date ? ArabicText.DisplayFromStorage(doc[f.Key]) : doc[f.Key]));
        }
        it.CabinetId = GuessCabinet(it);
        it.SearchKey = ArabicText.Normalize($"{it.Title} {it.Folder} {it.Info} {it.KindText}");
    }

    /// <summary>بعد الإرسال أو الحفظ: نعيد فحص حالة الكتب المحددة حتى تنتقل للتبويب الصح.</summary>
    async Task RecheckAsync(List<ThumbItem> items)
    {
        var gone = items.Where(i => !File.Exists(i.FilePath)).ToList();
        foreach (var g in gone) _files.Remove(g);
        var left = items.Except(gone).Where(i => i.Hash != null).ToList();
        if (left.Count == 0) { RebuildGroups(); return; }
        var (statuses, docs, dwByPath) = await Task.Run(() =>
        {
            var st = AppServices.Store.StatusOf(left.Select(i => i.Hash!));
            var ids = st.Values.Where(v => v.State == FileState.Archived && v.DocId != null).Select(v => v.DocId!.Value);
            var byPath = AppServices.Store.Db.DocsByFiles(left.Select(i => i.FilePath));
            return (st, AppServices.Store.Db.GetMany(ids.Concat(byPath.Values)), byPath);
        });
        foreach (var it in left) ApplyStatus(it, statuses, docs, dwByPath);
        RebuildGroups();
    }

    // ------------------------------------------------------------------ التبويبات والبحث والعرض
    bool PassesFilter(ThumbItem t)
    {
        if (_search.Length > 0 && !t.SearchKey.Contains(_search)) return false;
        if (_hiddenKinds.Contains(t.CabinetId ?? "")) return false;
        if (TabAll?.IsChecked == true) return true;
        if (TabArchived?.IsChecked == true) return t.Status.State is FileState.Archived or FileState.DocuWareArchived;
        if (TabBasket?.IsChecked == true) return t.Status.State == FileState.InBasket;
        return t.Status.State == FileState.New;
    }

    // ------------------------------------------------------------------ وارد أو صادر
    readonly HashSet<string> _hiddenKinds = new();
    readonly List<(string Key, CheckBox Box)> _kindBoxes = new();

    /// <summary>
    /// الكتاب وارد لو صادر:
    /// ١) إذا مؤرشف ببرنامجنا: خزانته. ٢) إذا مجلده محدد يدوياً (كليك يمين بالشجرة). ٣) من اسم المجلد
    /// (أقرب مجلد اسمه بيه "وارد" أو "صادر"). وإلا "غير محدد".
    /// </summary>
    static string? GuessCabinet(ThumbItem it)
    {
        if (it.Status is { State: FileState.Archived or FileState.InBasket, CabinetId: { } id }) return id;
        var dir = Path.GetDirectoryName(it.FilePath) ?? "";

        string? best = null;
        int bestLen = -1;
        foreach (var (path, cab) in AppServices.Settings.FolderCabinets)
        {
            var p = path.TrimEnd('\\') + "\\";
            if ((dir + "\\").StartsWith(p, StringComparison.OrdinalIgnoreCase) && p.Length > bestLen) { best = cab; bestLen = p.Length; }
        }
        if (best != null) return best;

        // من الأعمق للأعلى: أول مجلد اسمه بيه اسم خزانة
        var keys = AppServices.Cabinets.Select(c => (c.Id, Key: StripAl(ArabicText.Normalize(c.Name)))).Where(k => k.Key.Length > 1).ToList();
        for (var d = dir; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
        {
            var name = ArabicText.Normalize(Path.GetFileName(d));
            var hits = keys.Where(k => name.Contains(k.Key)).ToList();
            if (hits.Count == 1) return hits[0].Id;
        }
        return null;
    }

    static string StripAl(string s) => s.StartsWith("ال") ? s[2..] : s;

    void BuildKindFilters()
    {
        KindPanel.Children.Clear();
        _kindBoxes.Clear();
        foreach (var key in AppServices.Cabinets.Select(c => c.Id).Append(""))
        {
            var box = new CheckBox { IsChecked = true, Tag = key, Margin = new Thickness(0, 2, 14, 2), FontWeight = FontWeights.SemiBold };
            box.Click += (_, _) =>
            {
                if (box.IsChecked == true) _hiddenKinds.Remove(key); else _hiddenKinds.Add(key);
                FilesList.UnselectAll();
                _view.Refresh();
                UpdateStatus();
                LoadVisibleThumbs();
            };
            KindPanel.Children.Add(box);
            _kindBoxes.Add((key, box));
        }
    }

    /// <summary>كليك يمين على مجلد بالشجرة: "هذا المجلد وارد / صادر".</summary>
    void BuildTreeMenu()
    {
        TreeViewItem? target = null;
        FolderTree.PreviewMouseRightButtonDown += (_, e) =>
        {
            var d = e.OriginalSource as DependencyObject;
            while (d != null && d is not TreeViewItem) d = System.Windows.Media.VisualTreeHelper.GetParent(d);
            target = d as TreeViewItem;
        };
        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft };
        foreach (var cab in AppServices.Cabinets)
        {
            var mi = new MenuItem { Header = $"هذا المجلد: {cab.Name}", FontWeight = FontWeights.SemiBold };
            mi.Click += (_, _) => SetFolderKind(target, cab.Id);
            menu.Items.Add(mi);
        }
        var clear = new MenuItem { Header = "إلغاء التحديد (يتعرف من الاسم)" };
        clear.Click += (_, _) => SetFolderKind(target, null);
        menu.Items.Add(clear);
        FolderTree.ContextMenu = menu;
    }

    void SetFolderKind(TreeViewItem? node, string? cabinetId)
    {
        if (node?.Tag is not string path) return;
        var map = AppServices.Settings.FolderCabinets;
        if (cabinetId == null) map.Remove(path); else map[path] = cabinetId;
        AppServices.Settings.Save();
        foreach (var f in _files) f.CabinetId = GuessCabinet(f);
        RebuildGroups();
        var name = cabinetId == null ? "يتعرف من الاسم" : AppServices.Cabinets.First(c => c.Id == cabinetId).Name;
        StatusText.Text = $"المجلد {Path.GetFileName(path.TrimEnd('\\'))}: {name}";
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
        ClearSearchButton.Visibility = SearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        // البحث يدور بكل الكتب: نروح لتبويب "الكل" حتى ما يضيع كتاب مؤرشف
        if (SearchBox.Text.Length > 0 && TabAll.IsChecked != true && _searchAutoAll) { _searchAutoAll = false; TabAll.IsChecked = true; }
        if (SearchBox.Text.Length == 0) _searchAutoAll = true;
        if (_view == null) return;
        _view.Refresh();
        UpdateStatus();
        LoadVisibleThumbs();
    }

    bool _searchAutoAll = true;

    // ------------------------------------------------------------------ كتاب + مرفقاته (تجميع يدوي)
    /// <summary>المحدد يصير كتاب واحد: أول واحد ضغطت عليه هو الكتاب، والباقي مرفقاته بنفس ترتيب الضغط.</summary>
    void Attach_Click(object sender, RoutedEventArgs e)
    {
        var picked = FilesList.SelectedItems.Cast<ThumbItem>().ToList(); // بترتيب الضغط
        var parts = picked.SelectMany(b => b.Parts.Count > 0 ? b.Parts : new List<ThumbItem> { b }).Distinct().ToList();
        if (parts.Count < 2)
        {
            MessageBox.Show("اضغط على الكتاب أولاً، بعدها اضغط Ctrl ويا كل مرفق من مرفقاته، وبعدها اضغط \"كتاب + مرفقاته\".",
                "كتاب + مرفقاته", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        foreach (var g in _manual) g.RemoveAll(parts.Contains);
        _manual.Add(parts);
        RebuildGroups();
        var book = _items.FirstOrDefault(i => i.Parts.Count > 0 && i.Parts[0] == parts[0]);
        if (book != null)
        {
            FilesList.SelectedItem = book;
            FilesList.ScrollIntoView(book);
        }
    }

    void Detach_Click(object sender, RoutedEventArgs e)
    {
        var picked = FilesList.SelectedItems.Cast<ThumbItem>().SelectMany(b => b.Parts).ToHashSet();
        if (picked.Count == 0) return;
        _manual.RemoveAll(g => g.Any(picked.Contains));
        RebuildGroups();
    }

    void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus();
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
            await Preview.LoadAsync(it.Files);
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
        foreach (var (key, box) in _kindBoxes)
        {
            int n = _items.Count(i => (i.CabinetId ?? "") == key);
            box.Content = $"{(key.Length == 0 ? "غير محدد" : AppServices.Cabinets.FirstOrDefault(c => c.Id == key)?.Name ?? key)} ({n:N0})";
        }
        int shown = _view?.Cast<object>().Count() ?? 0;
        EmptyPanel.Visibility = shown == 0 && _pending == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_items.Count > 0 && shown == 0 && _pending == 0)
            EmptyText.Text = _search.Length > 0 ? "ما لكيت كتاب يطابق البحث بهذا التبويب" : "ما كو كتب بهذا التبويب";
        StatusText.Text = (_pending > 0 ? $"جاري الفرز... باقي {_pending:N0}   •   " : "") +
                          $"المعروض: {shown:N0}   •   المحدد: {FilesList.SelectedItems.Count:N0}";
    }

    // ------------------------------------------------------------------ الإرسال
    async Task SendSelectedAsync(CabinetDefinition cab, bool old)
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

        // كل كتاب = كل ملفاته (صفحاته) سوية
        var groups = selected.Select(s => s.Files.ToList()).ToList();
        var files = selected.SelectMany(s => s.Parts.Count > 0 ? s.Parts : new List<ThumbItem> { s }).ToList();

        IsEnabled = false;
        StatusText.Text = "جاري الإرسال...";
        var (docs, errors) = await Workflow.SendToBasketAsync(cab, groups, move, old, mergeIntoOne: false);
        IsEnabled = true;
        Preview.Clear();
        await RecheckAsync(files);

        ReportQueued(cab, docs, errors, old);
    }

    // ------------------------------------------------------------------ مربعات الوارد / الصادر
    static readonly string[] TileGlyphs = { "\uE896", "\uE898" }; // سهم داخل / سهم خارج

    /// <summary>
    /// مربعات الإرسال: الصف الأول "القديم" (للكتب القديمة من الهارد، معزولة لحد ما تتصفى)،
    /// والصف الثاني الجديد.
    /// </summary>
    void BuildDropTargets()
    {
        DropTargets.Children.Clear();
        DropTargets.Columns = Math.Max(1, AppServices.Cabinets.Count);
        foreach (var old in new[] { true, false })
        {
        int i = 0;
        foreach (var cab in AppServices.Cabinets)
        {
            var glyph = new TextBlock
            {
                Text = old ? "\uE81C" : TileGlyphs[i++ % TileGlyphs.Length],
                Style = (Style)FindResource("Glyph"),
                FontSize = 22,
                Foreground = (Brush)FindResource(old ? "Warning" : "Primary"),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var name = AppServices.BasketName(cab, old);
            var title = new TextBlock { Text = name, FontSize = 16, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
            var hint = new TextBlock { Text = old ? "للكتب القديمة من الهارد" : "اسحب الكتب هنا أو اضغط", Style = (Style)FindResource("Hint"), FontSize = 11.5, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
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
                MinHeight = 88,
                Margin = new Thickness(4),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(2),
                BorderBrush = (Brush)FindResource("BorderStrong"),
                Background = (Brush)FindResource("Surface"),
                ToolTip = $"إرسال الكتب المحددة إلى سلة {name}",
            };
            tile.MouseEnter += (_, _) => Highlight(tile, true);
            tile.MouseLeave += (_, _) => Highlight(tile, false);
            tile.MouseLeftButtonUp += async (_, _) => await SendSelectedAsync(cab, old);
            tile.DragEnter += (_, e) => { e.Effects = AcceptsDrop(e) ? DragDropEffects.Move : DragDropEffects.None; Highlight(tile, true); e.Handled = true; };
            tile.DragOver += (_, e) => { e.Effects = AcceptsDrop(e) ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
            tile.DragLeave += (_, _) => Highlight(tile, false);
            tile.Drop += async (_, e) =>
            {
                Highlight(tile, false);
                if (e.Data.GetDataPresent(DragFormat)) await SendSelectedAsync(cab, old);
                else if (e.Data.GetData(DataFormats.FileDrop) is string[] files) await SendExternalAsync(cab, files, old);
            };
            DropTargets.Children.Add(tile);
        }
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
    async Task SendExternalAsync(CabinetDefinition cab, string[] files, bool old)
    {
        var list = files.Where(f => File.Exists(f) && (DwBasket.SupportedExt.Contains(Path.GetExtension(f).ToLowerInvariant()) || ImageTools.Sniff(f) != null)).ToList();
        if (list.Count == 0) return;
        var groups = list.Select(f => new List<string> { f }).ToList();
        var (docs, errors) = await Workflow.SendToBasketAsync(cab, groups, moveSource: false, old, mergeIntoOne: false);
        ReportQueued(cab, docs, errors, old);
    }

    /// <summary>
    /// بعد السحب للسلة ما نفتح نافذة الحفظ: تكدر تفرز وتسحب كتب ثانية للوارد/الصادر/القديم،
    /// ولما تخلص تضغط "حفظ الكتب" أو تفتح السلة.
    /// </summary>
    void ReportQueued(CabinetDefinition cab, List<BasketDocument> docs, List<string> errors, bool old)
    {
        if (errors.Count > 0)
            MessageBox.Show(Window.GetWindow(this), "بعض الملفات ما انضافت:\n" + string.Join("\n", errors.Take(15)), "تنبيه",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        if (docs.Count == 0) return;
        var name = AppServices.BasketName(cab, old);
        StatusText.Text = $"✓ انضاف {docs.Count} كتاب لسلة {name} (بالسلة هسه: {AppServices.BasketCount(cab, old)}). كمّل الفرز، ولما تخلص اضغط \"حفظ الكتب\".";
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Success");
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
        if (e.ClickCount == 2 && item.DataContext is ThumbItem book)
        {
            // ضغطتين: يفتح الكتاب بنافذة (مؤرشف أو غير مؤرشف)
            e.Handled = true;
            OpenBook(book);
            return;
        }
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

    /// <summary>المؤرشف ببرنامجنا يفتح ببياناته، والباقي (غير مؤرشف أو بـ DocuWare) يفتح بالعارض.</summary>
    void OpenBook(ThumbItem book)
    {
        var owner = Window.GetWindow(this);
        if (book.Status is { State: FileState.Archived, DocId: long id, CabinetId: { } cabId }
            && AppServices.Cabinets.FirstOrDefault(c => c.Id == cabId) is { } cab)
        {
            new DocumentWindow(cab, id) { Owner = owner }.ShowDialog();
            return;
        }
        new ViewerWindow(book) { Owner = owner }.Show();
    }

    // ------------------------------------------------------------------ كليك يمين
    void BuildContextMenu()
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft };
        foreach (var old in new[] { true, false })
            foreach (var cab in AppServices.Cabinets)
            {
                var mi = new MenuItem { Header = $"إرسال المحدد إلى سلة {AppServices.BasketName(cab, old)}", FontWeight = FontWeights.SemiBold };
                mi.Click += async (_, _) => await SendSelectedAsync(cab, old);
                menu.Items.Add(mi);
            }
        var open = new MenuItem { Header = "فتح الكتاب  (ضغطتين)", FontWeight = FontWeights.SemiBold };
        open.Click += (_, _) => { if (FilesList.SelectedItem is ThumbItem t) OpenBook(t); };
        menu.Items.Insert(0, open);
        menu.Items.Insert(1, new Separator());
        menu.Items.Add(new Separator());
        var attach = new MenuItem { Header = "اجمع المحدد: كتاب + مرفقاته" };
        attach.Click += (s, e) => Attach_Click(s, e);
        menu.Items.Add(attach);
        var detach = new MenuItem { Header = "فك الكتاب عن مرفقاته" };
        detach.Click += (s, e) => Detach_Click(s, e);
        menu.Items.Add(detach);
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
