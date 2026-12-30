using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using DocScanTara.Archive;
using DocScanTara.Core;
using Microsoft.Win32;

namespace DocScanTara.Views;

/// <summary>عرض كتاب مؤرشف، تعديل حقوله، طباعته أو حذفه.</summary>
public partial class DocumentWindow : Window
{
    readonly CabinetDefinition _cab;
    readonly ArchivedDocument _doc;
    readonly Dictionary<string, TextBox> _editors = new();

    public DocumentWindow(CabinetDefinition cab, long id)
    {
        InitializeComponent();
        _cab = cab;
        _doc = AppServices.Store.Db.Get(id) ?? throw new InvalidOperationException("الكتاب غير موجود");
        HeaderText.Text = $"{cab.Name} — رقم الأرشفة {_doc.Id}";
        InfoText.Text = $"أُرشف بتاريخ {_doc.StoredAt:yyyy/MM/dd HH:mm} بواسطة {_doc.StoredBy} — {_doc.Pages} صفحة";
        Title = HeaderText.Text;
        if (_doc.IsDocuWare)
        {
            // كتب DocuWare للقراءة فقط: ما نغيّر أرشيفهم
            HeaderText.Text = $"{cab.Name} — من أرشيف DocuWare";
            InfoText.Text = $"انحفظ بـ DocuWare بتاريخ {_doc.StoredAt:yyyy/MM/dd HH:mm} — {_doc.StoredBy.Replace("DocuWare: ", "")} — {_doc.Pages} صفحة — للقراءة فقط";
            Loaded += (_, _) =>
            {
                foreach (var b in FindButtons(this))
                    if (b.Content is string t && (t.Contains("حفظ التعديلات") || t == "حذف")) b.Visibility = Visibility.Collapsed;
                foreach (var tb in _editors.Values) tb.IsReadOnly = true;
            };
        }

        int row = 0;
        foreach (var f in cab.Fields)
        {
            FieldsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = f.Label, Margin = new Thickness(0, 7, 8, 0), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(label, row);
            FieldsGrid.Children.Add(label);

            var value = _doc[f.Key];
            if (f.Type == FieldType.Date) value = ArabicText.DisplayFromStorage(value);
            var tb = new TextBox { Text = value, Margin = new Thickness(0, 4, 0, 0) };
            if (f.IsMulti) tb.ToolTip = "أكثر من قيمة: افصل بينها بـ ؛";
            if (f.Type == FieldType.Date) DateBoxes.AutoFormat(tb);
            if (f.Type == FieldType.Memo)
            {
                tb.AcceptsReturn = true;
                tb.TextWrapping = TextWrapping.Wrap;
                tb.Height = 64;
                tb.VerticalContentAlignment = VerticalAlignment.Top;
            }
            Grid.SetRow(tb, row);
            Grid.SetColumn(tb, 1);
            FieldsGrid.Children.Add(tb);
            _editors[f.Key] = tb;
            row++;
        }

        Loaded += async (_, _) =>
        {
            var files = ArchiveStore.Files(_doc).Where(File.Exists).ToList();
            if (files.Count == 0)
                MessageBox.Show(this, "ملف الكتاب غير موجود بمكانه:\n" + _doc.FilePath, "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            await Viewer.LoadAsync(files);
        };
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var values = new Dictionary<string, string>();
        foreach (var f in _cab.Fields)
        {
            var v = _editors[f.Key].Text.Trim();
            if (f.Required && v.Length == 0)
            {
                MessageBox.Show(this, $"الحقل \"{f.Label}\" مطلوب.");
                return;
            }
            if (f.Type == FieldType.Date && v.Length > 0)
            {
                if (!ArabicText.TryParseDate(v, out var d))
                {
                    MessageBox.Show(this, $"التاريخ في \"{f.Label}\" غير صحيح.");
                    return;
                }
                v = ArabicText.ToStorageDate(d);
            }
            values[f.Key] = v;
        }
        var changes = _cab.Fields.Where(f => _doc[f.Key] != values[f.Key])
            .Select(f => $"{f.Label}: {_doc[f.Key]} ← {values[f.Key]}").ToList();
        if (changes.Count == 0) { Close(); return; }

        AppServices.Store.Db.UpdateFields(_doc.Id, values);
        AppServices.Store.Db.Audit("تعديل", _cab.Id, _doc.Id, string.Join(" | ", changes));
        foreach (var (k, v) in values) _doc.Fields[k] = v;
        MessageBox.Show(this, "تم حفظ التعديلات.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void Print_Click(object sender, RoutedEventArgs e) => Viewer.PrintCurrent();

    void Open_Click(object sender, RoutedEventArgs e)
    {
        var f = ArchiveStore.Files(_doc).FirstOrDefault(File.Exists);
        if (f != null) Process.Start(new ProcessStartInfo(f) { UseShellExecute = true });
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var src = ArchiveStore.Files(_doc).FirstOrDefault(File.Exists);
        if (src == null) return;
        var name = string.Join("_", new[] { _cab.Name, _doc["DOC_NO"], _doc["DOC_DATE"] }.Where(s => s.Length > 0));
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
        var dlg = new SaveFileDialog { FileName = name + Path.GetExtension(src), Filter = "كل الملفات|*.*" };
        if (dlg.ShowDialog(this) == true)
        {
            File.Copy(src, dlg.FileName, overwrite: true);
            AppServices.Store.Db.Audit("تصدير نسخة", _cab.Id, _doc.Id, dlg.FileName);
        }
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "حذف هذا الكتاب من الأرشيف؟\n(الملف يبقى محفوظ بمجلد الأرشيف، بس ما يظهر بالبحث)",
                "حذف", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        AppServices.Store.Db.MarkDeleted(_doc.Id);
        AppServices.Store.Db.Audit("حذف", _cab.Id, _doc.Id, ArchiveStore.Summary(_cab, _doc.Fields));
        Close();
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    static IEnumerable<Button> FindButtons(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is Button b) yield return b;
            foreach (var x in FindButtons(child)) yield return x;
        }
    }
}
