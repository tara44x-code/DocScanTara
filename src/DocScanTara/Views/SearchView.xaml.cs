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
    public string StoredSort => Doc.StoredAt.ToString("yyyyMMddHHmm");
    public int Pages => Doc.Pages;
    public Dictionary<string, string> Display { get; init; } = new();
    /// <summary>قيم الترتيب: الأرقام مملوءة بأصفار والتواريخ بصيغة سنة-شهر-يوم حتى يصير الترتيب صحيح.</summary>
    public Dictionary<string, string> Sort { get; init; } = new();
}

/// <summary>
/// البحث مثل DocuWare: نافذة حقول (ووية التاريخ من – إلى)، و/أو، قائمة نتائج،
/// والكتاب يبين جنبها. النطاق: الوارد وحده، الصادر وحده، أو الاثنين.
/// </summary>
public partial class SearchView : UserControl, IPage
{
    const string AllId = "*", CabKey = "__CAB", SrcKey = "__SRC";
    readonly Dictionary<string, TextBox> _filters = new();
    readonly Dictionary<string, (TextBox From, TextBox To)> _ranges = new();
    TextBox? _storedFrom, _storedTo;
    List<SearchRow> _rows = new();
    List<CabinetDefinition> _scopes = new();
    CabinetDefinition? _cab;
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
        _scopes = new List<CabinetDefinition>(AppServices.Cabinets);
        if (AppServices.Cabinets.Count > 1)
        {
            // "الاثنين": حقول كل الخزائن (الحقل المشترك مثل رقم الكتاب ينبحث بيه بالصادر والوارد سوية)
            _scopes.Add(new CabinetDefinition
            {
                Id = AllId,
                Name = "الاثنين معاً",
                // الجهة الوارد منها والجهة الصادر منها = حقل واحد "الجهة" يدور بالاثنين
                Fields = AppServices.Cabinets.SelectMany(c => c.Fields).GroupBy(f => Role(f.Key)).Select(g => g.Count() > 1 && g.Select(f => f.Key).Distinct().Count() > 1
                    ? new FieldDefinition { Key = g.Key, Label = "الجهة (الوارد منها / الصادر منها)", Type = g.First().Type }
                    : g.First()).ToList(),
            });
        }
        ScopePanel.Children.Clear();
        foreach (var c in _scopes)
        {
            var rb = new RadioButton { Content = c.Name, Tag = c, GroupName = "Scope", Style = (Style)FindResource("ScopeTab") };
            rb.Checked += (_, _) => SetScope(c);
            ScopePanel.Children.Add(rb);
        }
        ((RadioButton)ScopePanel.Children[ScopePanel.Children.Count - 1]).IsChecked = true; // الافتراضي: الاثنين
    }

    /// <summary>من القائمة الجانبية: اختيار خزانة معينة أو "*" للاثنين.</summary>
    public void SelectCabinet(string? id)
    {
        Init();
        if (id == null) return;
        foreach (var child in ScopePanel.Children)
            if (child is RadioButton { Tag: CabinetDefinition c } rb && c.Id == id) rb.IsChecked = true;
    }

    CabinetDefinition? Cab => _cab;

    /// <summary>دور الحقل: كل حقول الجهة (الوارد منها/الصادر منها/الموجه إليها) دورها "ENTITY".</summary>
    static string Role(string key) => key.EndsWith("ENTITY", StringComparison.OrdinalIgnoreCase) ? "ENTITY" : key;

    /// <summary>اسم الحقل بخزانة معينة لنفس الدور (مثلاً ENTITY ← FROM_ENTITY بالوارد و TO_ENTITY بالصادر).</summary>
    static string? KeyIn(CabinetDefinition cab, string key) =>
        cab.Fields.FirstOrDefault(f => f.Key == key)?.Key ?? cab.Fields.FirstOrDefault(f => Role(f.Key) == Role(key))?.Key;
    bool IsAll => _cab?.Id == AllId;
    static string CabName(string id) => AppServices.Cabinets.FirstOrDefault(c => c.Id == id)?.Name ?? id;

    // ------------------------------------------------------------------ الحقول (نافذة البحث)
    void SetScope(CabinetDefinition cab)
    {
        // نحتفظ باللي مكتوب حتى ما يضيع لما تبدل بين الوارد والصادر
        var keep = _filters.ToDictionary(kv => kv.Key, kv => kv.Value.Text);
        var keepRanges = _ranges.ToDictionary(kv => kv.Key, kv => (kv.Value.From.Text, kv.Value.To.Text));
        var keepStored = (_storedFrom?.Text ?? "", _storedTo?.Text ?? "");
        _cab = cab;

        FieldsGrid.Children.Clear();
        FieldsGrid.RowDefinitions.Clear();
        _filters.Clear();
        _ranges.Clear();
        int row = 0;
        foreach (var f in cab.Fields.Where(f => f.Type != FieldType.Memo))
        {
            AddLabel(f.Label, row);
            if (f.Type == FieldType.Date)
            {
                var (from, to) = AddRange(row, keepRanges.TryGetValue(f.Key, out var r) ? r : ("", ""));
                _ranges[f.Key] = (from, to);
            }
            else
            {
                var tb = new TextBox { Text = keep.GetValueOrDefault(f.Key) ?? "" };
                if (f.IsMulti) tb.ToolTip = "يدور بأي اسم من الأسماء المحفوظة";
                tb.KeyDown += Input_KeyDown;
                Grid.SetRow(tb, row);
                Grid.SetColumn(tb, 1);
                FieldsGrid.Children.Add(tb);
                _filters[f.Key] = tb;
            }
            row++;
        }
        AddLabel("تاريخ الحفظ", row);
        (_storedFrom, _storedTo) = AddRange(row, keepStored);

        // أعمدة النتائج بنفس ترتيب DocuWare
        ResultsGrid.Columns.Clear();
        if (IsAll)
            ResultsGrid.Columns.Add(new DataGridTextColumn { Header = "الخزانة", Binding = new Binding($"Display[{CabKey}]"), SortMemberPath = $"Sort[{CabKey}]", FontWeight = FontWeights.SemiBold });
        foreach (var f in cab.Fields)
            ResultsGrid.Columns.Add(new DataGridTextColumn
            {
                Header = f.Label,
                Binding = new Binding($"Display[{f.Key}]"),
                SortMemberPath = $"Sort[{f.Key}]",
                MaxWidth = f.Type == FieldType.Memo ? 300 : 280,
            });
        ResultsGrid.Columns.Add(new DataGridTextColumn { Header = "الصفحات", Binding = new Binding(nameof(SearchRow.Pages)) });
        ResultsGrid.Columns.Add(new DataGridTextColumn { Header = "تاريخ الحفظ", Binding = new Binding(nameof(SearchRow.StoredAt)), SortMemberPath = nameof(SearchRow.StoredSort) });
        ResultsGrid.Columns.Add(new DataGridTextColumn { Header = "محفوظ بـ", Binding = new Binding($"Display[{SrcKey}]"), SortMemberPath = $"Sort[{SrcKey}]" });
        ResultsGrid.Columns.Add(new DataGridTextColumn { Header = "رقم الأرشفة", Binding = new Binding(nameof(SearchRow.Id)) });
        RunSearch();
    }

    void AddLabel(string text, int row)
    {
        FieldsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l = new TextBlock { Text = text, Margin = new Thickness(0, 9, 8, 0), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        Grid.SetRow(l, row);
        FieldsGrid.Children.Add(l);
    }

    /// <summary>حقل تاريخ من – إلى (مثل DocuWare). تكتب 1/12/26 ويترتب وحده.</summary>
    (TextBox From, TextBox To) AddRange(int row, (string From, string To) keep)
    {
        var from = new TextBox { Text = keep.From, FlowDirection = FlowDirection.LeftToRight, ToolTip = "من تاريخ — مثلاً 1/12/26" };
        var to = new TextBox { Text = keep.To, FlowDirection = FlowDirection.LeftToRight, ToolTip = "إلى تاريخ (اتركه فارغ = نفس اليوم)" };
        DateBoxes.AutoFormat(from);
        DateBoxes.AutoFormat(to);
        from.KeyDown += Input_KeyDown;
        to.KeyDown += Input_KeyDown;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var dash = new TextBlock { Text = "–", Margin = new Thickness(4, 6, 4, 0) };
        Grid.SetColumn(dash, 1);
        Grid.SetColumn(to, 2);
        g.Children.Add(from);
        g.Children.Add(dash);
        g.Children.Add(to);
        Grid.SetRow(g, row);
        Grid.SetColumn(g, 1);
        FieldsGrid.Children.Add(g);
        return (from, to);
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
        foreach (var (f, t) in _ranges.Values) { f.Text = ""; t.Text = ""; }
        if (_storedFrom != null) _storedFrom.Text = "";
        if (_storedTo != null) _storedTo.Text = "";
        RunSearch();
    }

    static DateTime? ParseDate(TextBox? tb) => tb != null && ArabicText.TryParseDate(tb.Text, out var d) ? d : null;

    // ------------------------------------------------------------------ تنفيذ البحث
    void RunSearch()
    {
        if (Cab is not { } cab) return;

        var filters = new Dictionary<string, string>();
        foreach (var (k, tb) in _filters)
        {
            var v = tb.Text.Trim();
            if (v.Length > 0) filters[k] = v;
        }
        var ranges = new Dictionary<string, (DateTime? From, DateTime? To)>();
        foreach (var (k, (f, t)) in _ranges)
        {
            var from = ParseDate(f);
            var to = ParseDate(t) ?? from; // تاريخ واحد بس = نفس اليوم
            if (from.HasValue || to.HasValue) ranges[k] = (from, to);
        }
        var storedFrom = ParseDate(_storedFrom);
        var storedTo = ParseDate(_storedTo) ?? storedFrom;
        bool or = OrRadio.IsChecked == true;

        // الاثنين = نبحث بكل خزانة ونجمع النتائج
        var targets = IsAll ? AppServices.Cabinets : new List<CabinetDefinition> { cab };
        var docs = new List<ArchivedDocument>();
        bool truncated = false;
        foreach (var t in targets)
        {
            // بـ "و": إذا مليت حقل ما موجود بهاي الخزانة نتخطاها. بـ "أو": نبحث بالحقول الموجودة بس
            if (!or && filters.Keys.Concat(ranges.Keys).Any(k => KeyIn(t, k) == null)) continue;
            var q = new ArchiveDb.SearchQuery { Cabinet = t.Id, FreeText = FreeTextBox.Text, Or = or, StoredFrom = storedFrom, StoredTo = storedTo };
            foreach (var kv in filters) if (KeyIn(t, kv.Key) is { } fk) q.Contains[fk] = kv.Value;
            // رقم الكتاب يندور هم بالمرفقات: يطلع الكتاب نفسه + الكتب اللي هو مرفق بيها
            if (AttachBox.IsChecked == true && q.Contains.ContainsKey("DOC_NO") && t.Fields.Any(f => f.Key == "ATTACHMENTS"))
                q.AlsoIn["DOC_NO"] = new[] { "ATTACHMENTS" };
            foreach (var kv in ranges) if (KeyIn(t, kv.Key) is { } rk) q.DateRanges[rk] = kv.Value;
            if (or && filters.Count + ranges.Count > 0 && q.Contains.Count + q.DateRanges.Count == 0) continue;
            var found = AppServices.Store.Db.Search(q);
            truncated |= found.Count >= q.Limit;
            docs.AddRange(found);
        }
        docs = docs.OrderByDescending(d => d.StoredAt).ToList();

        _rows = docs.Select(d =>
        {
            var display = new Dictionary<string, string>();
            var sort = new Dictionary<string, string>();
            foreach (var f in cab.Fields)
            {
                var dc = AppServices.Cabinets.FirstOrDefault(c => c.Id == d.CabinetId);
                var raw = d[(dc != null ? KeyIn(dc, f.Key) : null) ?? f.Key];
                display[f.Key] = f.Type == FieldType.Date ? ArabicText.DisplayFromStorage(raw) : raw;
                var norm = ArabicText.Normalize(raw);
                sort[f.Key] = norm.Length > 0 && norm.All(char.IsDigit) ? norm.PadLeft(15, '0') : norm;
            }
            display[CabKey] = sort[CabKey] = CabName(d.CabinetId);
            display[SrcKey] = sort[SrcKey] = d.IsDocuWare ? "DocuWare" : "البرنامج";
            return new SearchRow { Doc = d, Display = display, Sort = sort };
        }).ToList();
        ResultsGrid.ItemsSource = _rows;
        Preview.Clear();

        var summary = IsAll
            ? "  (" + string.Join("، ", AppServices.Cabinets.Select(c => $"{c.Name}: {docs.Count(d => d.CabinetId == c.Id):N0}")) + ")"
            : "";
        StatusText.Text = truncated
            ? $"النتائج: أول {docs.Count:N0}{summary} — ضيّق البحث لنتائج أدق"
            : $"النتائج: {docs.Count:N0} كتاب{summary}";
    }

    async void Results_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is SearchRow row)
            await Preview.LoadAsync(ArchiveStore.Files(row.Doc).Where(File.Exists).ToList());
    }

    void OpenSelected_Click(object sender, RoutedEventArgs e) => Results_MouseDoubleClick(sender, null!);

    void Results_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not SearchRow row) return;
        var cab = AppServices.Cabinets.FirstOrDefault(c => c.Id == row.Doc.CabinetId);
        if (cab == null) return;
        var w = new DocumentWindow(cab, row.Doc.Id) { Owner = Window.GetWindow(this) };
        w.ShowDialog();
        RunSearch();
    }

    // ------------------------------------------------------------------ حذف
    void Delete_Click(object sender, RoutedEventArgs e)
    {
        var rows = ResultsGrid.SelectedItems.OfType<SearchRow>().ToList();
        if (rows.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this), "حدد الكتب اللي تريد تحذفها من النتائج أول.", "حذف", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var mine = rows.Where(r => !r.Doc.IsDocuWare).ToList();
        int dw = rows.Count - mine.Count;
        if (mine.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this), "هاي الكتب محفوظة بـ DocuWare. البرنامج يقراها بس وما يحذف منها.", "حذف", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var msg = $"حذف {mine.Count} كتاب من الأرشيف؟\nما تطلع بالبحث بعد، وترجع \"غير مؤرشفة\" بالاستيراد.\n(الصور تبقى محفوظة بمجلد الأرشيف احتياط)";
        if (dw > 0) msg += $"\n\n{dw} كتاب من DocuWare راح يبقى (البرنامج ما يحذف من DocuWare).";
        if (MessageBox.Show(Window.GetWindow(this), msg, "حذف", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        foreach (var r in mine)
        {
            AppServices.Store.Db.MarkDeleted(r.Doc.Id);
            var cab = AppServices.Cabinets.FirstOrDefault(c => c.Id == r.Doc.CabinetId);
            AppServices.Store.Db.Audit("حذف", r.Doc.CabinetId, r.Doc.Id, cab != null ? ArchiveStore.Summary(cab, r.Doc.Fields) : null);
        }
        RunSearch();
        StatusText.Text = $"انحذف {mine.Count} كتاب. " + StatusText.Text;
    }

    void Results_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) { Delete_Click(sender, e); e.Handled = true; }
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
