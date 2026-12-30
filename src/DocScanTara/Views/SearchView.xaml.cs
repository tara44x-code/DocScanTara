using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using DocScanTara.Archive;
using DocScanTara.Core;
using Microsoft.Win32;

namespace DocScanTara.Views;

public sealed class SearchRow
{
    public ArchivedDocument Doc { get; init; } = null!;
    public long Id => Doc.Id;
    public string StoredAt => Doc.StoredAt.ToString("yyyy/MM/dd HH:mm");
    public int Pages => Doc.Pages;
    public Dictionary<string, string> Display { get; init; } = new();
}

public partial class SearchView : UserControl, IPage
{
    const string AllId = "*", CabKey = "__CAB";
    readonly Dictionary<string, TextBox> _filters = new();
    List<SearchRow> _rows = new();
    bool _ready;

    public SearchView()
    {
        InitializeComponent();
        Loaded += (_, _) => Init();
    }

    public void OnShown()
    {
        Init();
        FreeTextBox.Focus();
    }

    void Init()
    {
        if (_ready || AppServices.Settings == null) return;
        _ready = true;
        var items = new List<CabinetDefinition>();
        if (AppServices.Cabinets.Count > 1)
        {
            // "الكل": حقول كل الخزائن (الحقل المشترك مثل رقم الكتاب ينبحث بيه بالصادر والوارد سوية)
            items.Add(new CabinetDefinition
            {
                Id = AllId,
                Name = "الكل (" + string.Join(" و", AppServices.Cabinets.Select(c => c.Name)) + ")",
                Fields = AppServices.Cabinets.SelectMany(c => c.Fields).GroupBy(f => f.Key).Select(g => g.First()).ToList(),
            });
        }
        items.AddRange(AppServices.Cabinets);
        CabinetBox.ItemsSource = items;
        CabinetBox.SelectedIndex = 0;
    }

    /// <summary>من القائمة الجانبية: اختيار خزانة معينة أو "*" للكل.</summary>
    public void SelectCabinet(string? id)
    {
        Init();
        if (id == null || CabinetBox.ItemsSource is not IEnumerable<CabinetDefinition> items) return;
        var target = items.FirstOrDefault(c => c.Id == id);
        if (target != null && !ReferenceEquals(CabinetBox.SelectedItem, target)) CabinetBox.SelectedItem = target;
    }

    CabinetDefinition? Cab => CabinetBox.SelectedItem as CabinetDefinition;
    bool IsAll => Cab?.Id == AllId;
    static string CabName(string id) => AppServices.Cabinets.FirstOrDefault(c => c.Id == id)?.Name ?? id;
    FieldDefinition? DateField => Cab?.Fields.FirstOrDefault(f => f.Type == FieldType.Date);

    void Cabinet_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Cab is not { } cab) return;
        // حقول البحث
        FiltersPanel.Children.Clear();
        _filters.Clear();
        foreach (var f in cab.Fields.Where(f => f.Type != FieldType.Memo))
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 10, 4) };
            sp.Children.Add(new TextBlock { Text = f.Label, FontSize = 12, Foreground = (System.Windows.Media.Brush)FindResource("Muted") });
            var tb = new TextBox { Width = 170 };
            tb.KeyDown += Input_KeyDown;
            if (f.Type == FieldType.Date) tb.ToolTip = "مثال: 2026 أو تاريخ كامل 02/12/2026";
            sp.Children.Add(tb);
            FiltersPanel.Children.Add(sp);
            _filters[f.Key] = tb;
        }
        DateLabel.Text = DateField != null ? DateField.Label + ":" : "";

        // أعمدة النتائج
        ResultsGrid.Columns.Clear();
        ResultsGrid.Columns.Add(new DataGridTextColumn { Header = "رقم الأرشفة", Binding = new Binding(nameof(SearchRow.Id)) });
        if (IsAll)
            ResultsGrid.Columns.Add(new DataGridTextColumn { Header = "الخزانة", Binding = new Binding($"Display[{CabKey}]"), FontWeight = FontWeights.SemiBold });
        foreach (var f in cab.Fields)
            ResultsGrid.Columns.Add(new DataGridTextColumn
            {
                Header = f.Label,
                Binding = new Binding($"Display[{f.Key}]"),
                MaxWidth = f.Type == FieldType.Memo ? 300 : 260,
            });
        ResultsGrid.Columns.Add(new DataGridTextColumn { Header = "الصفحات", Binding = new Binding(nameof(SearchRow.Pages)) });
        ResultsGrid.Columns.Add(new DataGridTextColumn { Header = "تاريخ الأرشفة", Binding = new Binding(nameof(SearchRow.StoredAt)) });
        ResultsGrid.ItemsSource = null;
        _rows.Clear();
        RunSearch();
    }

    void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) RunSearch();
    }

    void Search_Click(object sender, RoutedEventArgs e) => RunSearch();

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        FreeTextBox.Text = "";
        foreach (var tb in _filters.Values) tb.Text = "";
        FromDate.SelectedDate = ToDate.SelectedDate = null;
        RunSearch();
    }

    void RunSearch()
    {
        if (Cab is not { } cab) return;

        var filters = new Dictionary<string, string>();
        foreach (var (k, tb) in _filters)
        {
            var v = tb.Text.Trim();
            if (v.Length == 0) continue;
            var f = cab.Fields.First(x => x.Key == k);
            // التاريخ: نحول dd/MM/yyyy إلى صيغة التخزين حتى يطابق
            if (f.Type == FieldType.Date && ArabicText.TryParseDate(v, out var d)) v = ArabicText.ToStorageDate(d);
            filters[k] = v;
        }

        // الكل = نبحث بكل خزانة ونجمع النتائج
        var targets = IsAll ? AppServices.Cabinets : new List<CabinetDefinition> { cab };
        var docs = new List<ArchivedDocument>();
        bool truncated = false;
        foreach (var t in targets)
        {
            // إذا مليت حقل ما موجود بهاي الخزانة (مثل "الجهة الوارد منها" بالصادر) نتخطاها
            if (filters.Keys.Any(k => t.Fields.All(f => f.Key != k))) continue;
            var q = new ArchiveDb.SearchQuery { Cabinet = t.Id, FreeText = FreeTextBox.Text };
            foreach (var kv in filters) q.Contains[kv.Key] = kv.Value;
            q.DateField = t.Fields.FirstOrDefault(f => f.Type == FieldType.Date)?.Key;
            q.From = FromDate.SelectedDate;
            q.To = ToDate.SelectedDate;
            var found = AppServices.Store.Db.Search(q);
            truncated |= found.Count >= q.Limit;
            docs.AddRange(found);
        }
        docs = docs.OrderByDescending(d => d.StoredAt).ToList();

        _rows = docs.Select(d =>
        {
            var display = cab.Fields.ToDictionary(f => f.Key,
                f => f.Type == FieldType.Date ? ArabicText.DisplayFromStorage(d[f.Key]) : d[f.Key]);
            display[CabKey] = CabName(d.CabinetId);
            return new SearchRow { Doc = d, Display = display };
        }).ToList();
        ResultsGrid.ItemsSource = _rows;

        var summary = IsAll
            ? "  (" + string.Join("، ", AppServices.Cabinets.Select(c => $"{c.Name}: {docs.Count(d => d.CabinetId == c.Id)}")) + ")"
            : "";
        StatusText.Text = truncated
            ? $"النتائج: أول {docs.Count}{summary} — ضيّق البحث لنتائج أدق"
            : $"النتائج: {docs.Count}{summary}";
    }

    void Results_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not SearchRow row) return;
        var cab = AppServices.Cabinets.FirstOrDefault(c => c.Id == row.Doc.CabinetId);
        if (cab == null) return;
        var w = new DocumentWindow(cab, row.Doc.Id) { Owner = Window.GetWindow(this) };
        w.ShowDialog();
        RunSearch();
    }

    // ------------------------------------------------------------------ فحص ملف
    void CheckFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "اختر الملف حتى نفحصه",
            Filter = "الصور و PDF|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.dwtiff;*.gif;*.pdf|كل الملفات|*.*",
        };
        if (dlg.ShowDialog() == true) _ = CheckFileAsync(dlg.FileName);
    }

    void UserControl_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) _ = CheckFileAsync(files[0]);
    }

    /// <summary>يحسب بصمة الملف ويدور عليها بالأرشيف والسلال.</summary>
    async Task CheckFileAsync(string path)
    {
        StatusText.Text = "جاري فحص الملف...";
        var hash = await Task.Run(() => FileHash.TryCompute(path));
        if (hash == null)
        {
            StatusText.Text = "تعذر قراءة الملف.";
            return;
        }
        var st = AppServices.Store.StatusOf(new[] { hash }).GetValueOrDefault(hash);
        var cab = AppServices.Cabinets.FirstOrDefault(c => c.Id == st?.CabinetId);
        var name = Path.GetFileName(path);
        var owner = Window.GetWindow(this);

        if (st?.State == FileState.Archived && st.DocId is long id && cab != null)
        {
            StatusText.Text = $"{name}: مؤرشف بـ {cab.Name} برقم {id}";
            new DocumentWindow(cab, id) { Owner = owner }.ShowDialog();
        }
        else if (st?.State == FileState.InBasket)
        {
            StatusText.Text = $"{name}: موجود بسلة {cab?.Name}، بعده ما انحفظ.";
            MessageBox.Show(owner, $"الملف موجود بسلة \"{cab?.Name}\" وبعده ما انحفظ (ما انفهرس).\nروح لصفحة السلال حتى تكمل حفظه.",
                "فحص ملف", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            StatusText.Text = $"{name}: غير مؤرشف.";
            MessageBox.Show(owner, "هذا الملف غير مؤرشف.\n(البرنامج يتعرف على الملف حتى لو تغير اسمه أو مكانه، بس لازم يكون نفس الملف بدون تعديل)",
                "فحص ملف", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    // ------------------------------------------------------------------ تصدير وطباعة
    void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Cab is not { } cab || _rows.Count == 0) return;
        var dlg = new SaveFileDialog
        {
            Filter = "CSV (Excel)|*.csv",
            FileName = $"{cab.Name}_{DateTime.Now:yyyyMMdd_HHmm}.csv",
        };
        if (dlg.ShowDialog() != true) return;
        var sb = new StringBuilder();
        var cols = ExportFields(cab, int.MaxValue);
        sb.AppendLine(string.Join(",", new[] { "رقم الأرشفة" }.Concat(cols.Select(f => f.Label)).Append("تاريخ الأرشفة").Select(Csv)));
        foreach (var r in _rows)
            sb.AppendLine(string.Join(",", new[] { r.Id.ToString() }.Concat(cols.Select(f => r.Display[f.Key])).Append(r.StoredAt).Select(Csv)));
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true)); // BOM حتى Excel يقرا العربي
        StatusText.Text = "تم التصدير: " + dlg.FileName;
    }

    /// <summary>أعمدة التصدير والطباعة (مع عمود الخزانة بوضع "الكل").</summary>
    List<FieldDefinition> ExportFields(CabinetDefinition cab, int max)
    {
        var list = new List<FieldDefinition>();
        if (IsAll) list.Add(new FieldDefinition { Key = CabKey, Label = "الخزانة" });
        list.AddRange(cab.Fields.Where(f => f.Type != FieldType.Memo || max == int.MaxValue));
        return list.Take(max).ToList();
    }

    static string Csv(string s) => "\"" + (s ?? "").Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";

    /// <summary>طباعة النتائج بشكل سجل (دفتر وارد/صادر).</summary>
    void PrintList_Click(object sender, RoutedEventArgs e)
    {
        if (Cab is not { } cab || _rows.Count == 0) return;
        var dlg = new PrintDialog();
        if (dlg.ShowDialog() != true) return;

        var fields = ExportFields(cab, 7).Where(f => f.Type != FieldType.Memo).ToList();
        var doc = new FlowDocument
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI, Tahoma"),
            FontSize = 11,
            PagePadding = new Thickness(40),
            ColumnWidth = double.PositiveInfinity,
            PageWidth = dlg.PrintableAreaWidth,
            PageHeight = dlg.PrintableAreaHeight,
        };
        doc.Blocks.Add(new Paragraph(new Bold(new Run($"سجل {cab.Name} — {DateTime.Now:yyyy/MM/dd}"))) { FontSize = 16 });
        var table = new Table { CellSpacing = 0, BorderBrush = System.Windows.Media.Brushes.Gray, BorderThickness = new Thickness(0.5) };
        var group = new TableRowGroup();
        table.RowGroups.Add(group);
        group.Rows.Add(Row(fields.Select(f => f.Label).Prepend("ت"), header: true));
        int i = 1;
        foreach (var r in _rows) group.Rows.Add(Row(fields.Select(f => r.Display[f.Key]).Prepend((i++).ToString()), false));
        doc.Blocks.Add(table);
        dlg.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, $"سجل {cab.Name}");
    }

    static TableRow Row(IEnumerable<string> cells, bool header)
    {
        var row = new TableRow();
        if (header) row.Background = System.Windows.Media.Brushes.LightGray;
        foreach (var c in cells)
            row.Cells.Add(new TableCell(new Paragraph(new Run(c)) { Margin = new Thickness(3) })
            {
                BorderBrush = System.Windows.Media.Brushes.Gray,
                BorderThickness = new Thickness(0.5),
                FontWeight = header ? FontWeights.Bold : FontWeights.Normal,
            });
        return row;
    }
}
