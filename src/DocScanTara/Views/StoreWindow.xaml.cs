using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DocScanTara.Archive;
using DocScanTara.Core;
using DocScanTara.DocuWare;
using DocScanTara.Imaging;

namespace DocScanTara.Views;

/// <summary>
/// شاشة الحفظ (مثل Store Dialog في DocuWare): الكتاب على جهة والحقول على جهة،
/// وتمشي كتاب كتاب: املأ ← حفظ والتالي.
/// </summary>
public partial class StoreWindow : Window
{
    readonly CabinetDefinition _cab;
    readonly List<BasketDocument> _docs;
    readonly DwBasket _basket;
    readonly Dictionary<string, Control> _editors = new();
    readonly Dictionary<Control, FieldDefinition> _fieldOf = new();
    int _index;
    bool _busy;

    public int SavedCount { get; private set; }

    public StoreWindow(CabinetDefinition cabinet, List<BasketDocument> docs, DwBasket basket)
    {
        InitializeComponent();
        _cab = cabinet;
        _docs = docs;
        _basket = basket;
        Title = $"حفظ الكتب — {cabinet.Name}";

        var s = AppServices.Settings;
        KeepEntriesBox.IsChecked = s.KeepEntries;
        DeleteFromBasketBox.IsChecked = s.DeleteFromBasket;
        IncrementBox.IsChecked = s.IncrementAutomatically;

        FieldsColumn.Width = new GridLength(Math.Clamp(s.StoreFieldsWidth, 260, 700));
        BuildFields();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => UpdateClock();
        timer.Start();
        UpdateClock();

        Loaded += async (_, _) =>
        {
            if (IncrementBox.IsChecked == true) FillAutoNumbersFromDb();
            await ShowDocAsync();
        };
    }

    void UpdateClock() =>
        StorageTimeText.Text = $"تاريخ الحفظ: {DateTime.Now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}    الوقت: {DateTime.Now:hh:mm tt}";

    // ------------------------------------------------------------------ بناء الحقول
    void BuildFields()
    {
        var db = AppServices.Store.Db;
        int row = 0;
        foreach (var f in _cab.Fields)
        {
            FieldsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var label = new TextBlock
            {
                Text = f.Label + (f.Required ? " *" : ""),
                VerticalAlignment = f.Type == FieldType.Memo ? VerticalAlignment.Top : VerticalAlignment.Center,
                Margin = new Thickness(0, 7, 8, 0),
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetRow(label, row);
            FieldsGrid.Children.Add(label);

            Control editor;
            if (f.Type == FieldType.Memo)
            {
                editor = new TextBox
                {
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    Height = 64,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalContentAlignment = VerticalAlignment.Top,
                };
            }
            else if (f.IsMulti)
            {
                // أكثر من قيمة: كل الاقتراحات مفرّدة (الاسم وحده، المرفق وحده)
                var single = db.Suggestions(_cab.Id, f.Key).SelectMany(v => FieldDefinition.SplitMulti(v)).Distinct().ToList();
                editor = new MultiValueBox(single);
            }
            else if (f.Suggest)
            {
                editor = new ComboBox
                {
                    IsEditable = true,
                    IsTextSearchEnabled = true,
                    StaysOpenOnEdit = true,
                    ItemsSource = new ObservableCollection<string>(db.Suggestions(_cab.Id, f.Key)),
                };
            }
            else
            {
                var tb = new TextBox();
                if (f.Type is FieldType.Date or FieldType.Number)
                {
                    tb.FlowDirection = FlowDirection.LeftToRight;
                    tb.TextAlignment = TextAlignment.Right;
                }
                if (f.Type == FieldType.Date)
                {
                    tb.ToolTip = "يوم/شهر/سنة — مثلاً 12/2/26 تصير 12/02/2026 — F2 لتاريخ اليوم";
                    DateBoxes.AutoFormat(tb);
                }
                editor = tb;
            }
            editor.Margin = new Thickness(0, 4, 0, 0);
            editor.MinHeight = 28;
            Grid.SetRow(editor, row);
            Grid.SetColumn(editor, 1);
            FieldsGrid.Children.Add(editor);

            _editors[f.Key] = editor;
            _fieldOf[editor] = f;
            row++;
        }
    }

    static string GetValue(Control c)
    {
        switch (c)
        {
            case TextBox t: return t.Text;
            case ComboBox cb: return cb.Text;
            case MultiValueBox mv:
                if (mv.HasPending) mv.AddPending(); // اللي مكتوب وما انضاف، نضيفه
                return mv.Value;
            default: return "";
        }
    }

    static void SetValue(Control c, string v)
    {
        if (c is TextBox t) t.Text = v;
        else if (c is ComboBox cb) cb.Text = v;
        else if (c is MultiValueBox mv) mv.Value = v;
    }

    static void FocusEditor(Control c)
    {
        if (c is MultiValueBox mv) mv.FocusInput();
        else c.Focus();
    }

    void FocusFirst()
    {
        var first = _cab.Fields.FirstOrDefault();
        if (first != null) Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => FocusEditor(_editors[first.Key])));
    }

    // ------------------------------------------------------------------ عرض الكتاب الحالي
    async Task ShowDocAsync()
    {
        if (_index >= _docs.Count)
        {
            Finish();
            return;
        }
        var doc = _docs[_index];
        CounterText.Text = $"{_cab.Name}  —  الكتاب {_index + 1} من {_docs.Count}";
        DocNameText.Text = doc.DescriptorName;
        Progress.Maximum = _docs.Count;
        Progress.Value = _index;
        await Viewer.LoadAsync(doc.ImageFiles);
        FocusFirst();
    }

    /// <summary>خلصت الكتب: نسد الشاشة مباشرة بدون رسالة.</summary>
    void Finish()
    {
        Progress.Value = _docs.Count;
        Close();
    }

    // ------------------------------------------------------------------ الحفظ
    async void SaveAndNext()
    {
        if (_busy || _index >= _docs.Count) return;
        _busy = true;
        SaveButton.IsEnabled = false;
        try
        {
            var values = CollectValues();
            if (values == null) return;

            // فحص التكرار (رقم الكتاب + التاريخ ...)
            var keys = _cab.Fields.Where(f => f.DuplicateKey).ToDictionary(f => f.Key, f => values[f.Key]);
            if (keys.Count > 0 && keys.Values.All(v => v.Length > 0))
            {
                var dup = AppServices.Store.Db.FindDuplicate(_cab.Id, keys);
                if (dup != null)
                {
                    var r = MessageBox.Show(this,
                        $"يوجد كتاب محفوظ سابقاً بنفس البيانات (رقم الأرشفة {dup}).\nهل تريد الحفظ على أي حال؟",
                        "كتاب مكرر", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                    if (r != MessageBoxResult.Yes) return;
                }
            }

            var doc = _docs[_index];
            if (Viewer.Rotation != 0)
                foreach (var f in doc.ImageFiles) ImageTools.RotateFile(f, Viewer.Rotation);

            // نقرا قيمة الخيار هنا على خيط الواجهة (قراءتها داخل Task.Run كانت سبب خطأ "different thread owns it")
            bool deleteFromBasket = DeleteFromBasketBox.IsChecked == true;
            var cab = _cab;
            var basket = _basket;
            await Task.Run(() => AppServices.Store.Store(cab, doc, values, deleteFromBasket, basket));
            SavedCount++;
            SavedText.Text = $"✓ انحفظ {SavedCount} كتاب بهاي الجلسة";

            AddToSuggestions(values);
            PrepareNext(values);
            AppServices.NotifyBasketsChanged();
            _index++;
            await ShowDocAsync();
        }
        catch (Exception ex)
        {
            AppServices.Log(ex);
            MessageBox.Show(this, "تعذر الحفظ:\n" + ex.Message, "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            SaveButton.IsEnabled = true;
        }
    }

    /// <summary>يجمع القيم ويتحقق منها. يرجع null إذا في خطأ (ويركز على الحقل).</summary>
    Dictionary<string, string>? CollectValues()
    {
        var values = new Dictionary<string, string>();
        foreach (var f in _cab.Fields)
        {
            var editor = _editors[f.Key];
            var raw = GetValue(editor).Trim();

            if (f.Required && raw.Length == 0)
                return Fail(editor, $"الحقل \"{f.Label}\" مطلوب.");

            if (f.Type == FieldType.Date && raw.Length > 0)
            {
                if (!ArabicText.TryParseDate(raw, out var d))
                    return Fail(editor, $"التاريخ في \"{f.Label}\" غير صحيح. اكتبه هيج: 02/12/2026");
                raw = ArabicText.ToStorageDate(d);
            }
            if (f.Type == FieldType.Number && raw.Length > 0 && !decimal.TryParse(ArabicText.Normalize(raw), NumberStyles.Number, CultureInfo.InvariantCulture, out _))
                return Fail(editor, $"الحقل \"{f.Label}\" لازم يكون رقم.");

            values[f.Key] = raw;
        }
        return values;
    }

    Dictionary<string, string>? Fail(Control editor, string msg)
    {
        MessageBox.Show(this, msg, "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
        FocusEditor(editor);
        return null;
    }

    void AddToSuggestions(Dictionary<string, string> values)
    {
        foreach (var f in _cab.Fields)
        {
            if (_editors[f.Key] is MultiValueBox mv)
            {
                foreach (var one in FieldDefinition.SplitMulti(values[f.Key]))
                    if (!mv.Suggestions.Contains(one)) mv.Suggestions.Insert(0, one);
                continue;
            }
            if (_editors[f.Key] is not ComboBox cb || cb.ItemsSource is not ObservableCollection<string> list) continue;
            var v = values[f.Key];
            if (v.Length > 0 && !list.Contains(v))
            {
                var text = cb.Text;
                list.Insert(0, v);
                cb.Text = text;
            }
        }
    }

    /// <summary>تجهيز الحقول للكتاب التالي حسب "الاحتفاظ بالقيم" و"الترقيم التلقائي".</summary>
    void PrepareNext(Dictionary<string, string> saved)
    {
        bool keep = KeepEntriesBox.IsChecked == true;
        bool inc = IncrementBox.IsChecked == true;
        foreach (var f in _cab.Fields)
        {
            var editor = _editors[f.Key];
            if (inc && f.AutoIncrement && long.TryParse(ArabicText.Normalize(saved[f.Key]), out var n))
                SetValue(editor, (n + 1).ToString());
            else if (!keep)
                SetValue(editor, "");
        }
    }

    void FillAutoNumbersFromDb()
    {
        foreach (var f in _cab.Fields.Where(f => f.AutoIncrement))
        {
            var ed = _editors[f.Key];
            if (GetValue(ed).Length > 0) continue;
            var max = AppServices.Store.Db.MaxNumber(_cab.Id, f.Key);
            if (max > 0) SetValue(ed, (max + 1).ToString());
        }
    }

    async void Skip()
    {
        if (_busy || _index >= _docs.Count) return;
        _index++;
        await ShowDocAsync();
    }

    // ------------------------------------------------------------------ لوحة المفاتيح
    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        if ((key == Key.Enter && mods == ModifierKeys.Control) || (key == Key.S && mods == ModifierKeys.Control) || key == Key.F10)
        {
            e.Handled = true;
            SaveAndNext();
            return;
        }
        if (key == Key.PageDown && mods == ModifierKeys.None) { e.Handled = true; Skip(); return; }
        if (key == Key.PageDown && mods == ModifierKeys.Control) { e.Handled = true; Viewer.NextPage(); return; }
        if (key == Key.PageUp && mods == ModifierKeys.Control) { e.Handled = true; Viewer.PrevPage(); return; }

        var field = FindField(e.OriginalSource as DependencyObject);
        if (field == null) return;

        if (key == Key.F2 && field.Type == FieldType.Date)
        {
            SetValue(_editors[field.Key], ArabicText.ToDisplayDate(DateTime.Today));
            e.Handled = true;
            return;
        }
        if (key == Key.Enter && mods == ModifierKeys.None && _editors[field.Key] is MultiValueBox mvb && mvb.HasPending)
        {
            // Enter بحقل متعدد: يضيف القيمة ويبقى بنفس الحقل حتى تضيف غيرها
            mvb.AddPending();
            mvb.FocusInput();
            e.Handled = true;
            return;
        }
        if (key == Key.Enter && mods == ModifierKeys.None && field.Type != FieldType.Memo)
        {
            if (_editors[field.Key] is ComboBox cb && cb.IsDropDownOpen) cb.IsDropDownOpen = false;
            e.Handled = true;
            MoveNext(field);
        }
    }

    FieldDefinition? FindField(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is Control c && _fieldOf.TryGetValue(c, out var f)) return f;
            d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    void MoveNext(FieldDefinition field)
    {
        int i = _cab.Fields.IndexOf(field);
        if (i >= 0 && i < _cab.Fields.Count - 1) FocusEditor(_editors[_cab.Fields[i + 1].Key]);
        else SaveButton.Focus();
    }

    // ------------------------------------------------------------------ الأزرار
    void Save_Click(object sender, RoutedEventArgs e) => SaveAndNext();
    void Skip_Click(object sender, RoutedEventArgs e) => Skip();
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var ed in _editors.Values) SetValue(ed, "");
        FocusFirst();
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var s = AppServices.Settings;
        s.KeepEntries = KeepEntriesBox.IsChecked == true;
        s.DeleteFromBasket = DeleteFromBasketBox.IsChecked == true;
        s.IncrementAutomatically = IncrementBox.IsChecked == true;
        s.StoreFieldsWidth = FieldsColumn.ActualWidth;
        s.Save();
    }
}
