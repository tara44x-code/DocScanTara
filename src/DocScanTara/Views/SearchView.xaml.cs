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
        CabinetBox.ItemsSource = AppServices.Cabinets;
        CabinetBox.SelectedIndex = 0;
    }

    CabinetDefinition? Cab => CabinetBox.SelectedItem as CabinetDefinition;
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
        var q = new ArchiveDb.SearchQuery { Cabinet = cab.Id, FreeText = FreeTextBox.Text };
        foreach (var (k, tb) in _filters)
        {
            var v = tb.Text.Trim();
            var f = cab.Fields.First(x => x.Key == k);
            // التاريخ: نحول dd/MM/yyyy إلى صيغة التخزين حتى يطابق
            if (f.Type == FieldType.Date && ArabicText.TryParseDate(v, out var d)) v = ArabicText.ToStorageDate(d);
            q.Contains[k] = v;
        }
        q.DateField = DateField?.Key;
        q.From = FromDate.SelectedDate;
        q.To = ToDate.SelectedDate;

        var docs = AppServices.Store.Db.Search(q);
        _rows = docs.Select(d => new SearchRow
        {
            Doc = d,
            Display = cab.Fields.ToDictionary(f => f.Key,
                f => f.Type == FieldType.Date ? ArabicText.DisplayFromStorage(d[f.Key]) : d[f.Key]),
        }).ToList();
        ResultsGrid.ItemsSource = _rows;
        StatusText.Text = docs.Count >= q.Limit
            ? $"النتائج: أول {docs.Count} (ضيّق البحث لنتائج أدق)"
            : $"النتائج: {docs.Count}";
    }

    void Results_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not SearchRow row || Cab is not { } cab) return;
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
        sb.AppendLine(string.Join(",", new[] { "رقم الأرشفة" }.Concat(cab.Fields.Select(f => f.Label)).Append("تاريخ الأرشفة").Select(Csv)));
        foreach (var r in _rows)
            sb.AppendLine(string.Join(",", new[] { r.Id.ToString() }.Concat(cab.Fields.Select(f => r.Display[f.Key])).Append(r.StoredAt).Select(Csv)));
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true)); // BOM حتى Excel يقرا العربي
        StatusText.Text = "تم التصدير: " + dlg.FileName;
    }

    static string Csv(string s) => "\"" + (s ?? "").Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";

    /// <summary>طباعة النتائج بشكل سجل (دفتر وارد/صادر).</summary>
    void PrintList_Click(object sender, RoutedEventArgs e)
    {
        if (Cab is not { } cab || _rows.Count == 0) return;
        var dlg = new PrintDialog();
        if (dlg.ShowDialog() != true) return;

        var fields = cab.Fields.Where(f => f.Type != FieldType.Memo).Take(7).ToList();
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
