using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocScanTara.Archive;
using DocScanTara.Core;
using DocScanTara.Imaging;

namespace DocScanTara.Views;

/// <summary>عنصر صورة مصغرة في القوائم (ملف من مجلد، أو وثيقة في السلة).</summary>
public sealed class ThumbItem : INotifyPropertyChanged
{
    public string FilePath { get; init; } = "";
    public BasketDocument? BasketDoc { get; init; }
    public string Title { get; init; } = "";
    public string SubTitle { get; init; } = "";
    /// <summary>المجلد (نسبة للمكان المختار) — يظهر بوضع القائمة.</summary>
    public string Folder { get; init; } = "";
    public DateTime Modified { get; init; }
    public string ModifiedText => Modified == default ? "" : Modified.ToString("yyyy/MM/dd");

    string _info = "";
    /// <summary>بيانات الكتاب المؤرشف (رقم الكتاب، الموضوع...).</summary>
    public string Info
    {
        get => _info;
        set { _info = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Info))); }
    }

    /// <summary>ملفات الكتاب (صفحاته). كتاب من ملف واحد = نفسه.</summary>
    public List<ThumbItem> Parts { get; set; } = new();
    public IReadOnlyList<string> Files => Parts.Count == 0 ? new[] { FilePath } : Parts.Select(p => p.FilePath).ToList();

    string? _cabinetId;
    /// <summary>الخزانة اللي ينتمي إلها الكتاب (وارد أو صادر)، حسب أرشفته أو اسم مجلده.</summary>
    public string? CabinetId
    {
        get => _cabinetId;
        set
        {
            _cabinetId = value;
            foreach (var n in new[] { nameof(CabinetId), nameof(KindText), nameof(KindVisibility) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }
    }
    public string KindText => _cabinetId == null ? "" : CabName(_cabinetId);
    public Visibility KindVisibility => _cabinetId == null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>نص البحث (موحّد): اسم الملف + المجلد + بيانات الكتاب.</summary>
    public string SearchKey { get; set; } = "";
    public Visibility PdfBadge => ImageTools.IsPdf(FilePath) ? Visibility.Visible : Visibility.Collapsed;

    BitmapSource? _thumb;
    public BitmapSource? Thumb
    {
        get => _thumb;
        set { _thumb = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb))); }
    }

    // ---------------------------------------------------- حالة الملف (جديد / بالسلة / مؤرشف)
    public string? Hash { get; set; }
    FileStatus _status = new(FileState.Unknown, null, null);
    public FileStatus Status
    {
        get => _status;
        set
        {
            _status = value;
            foreach (var n in new[] { nameof(Status), nameof(StatusText), nameof(StatusBrush), nameof(StatusVisibility) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }
    }

    public string StatusText => Status.State switch
    {
        FileState.Archived => $"مؤرشف ✓ {CabName(Status.CabinetId)} #{Status.DocId}",
        FileState.DocuWareArchived => "مؤرشف بـ DocuWare ✓",
        FileState.InBasket => $"بالسلة: {CabName(Status.CabinetId)}",
        FileState.New => "غير مؤرشف",
        _ => "",
    };

    public Brush StatusBrush => Status.State switch
    {
        FileState.Archived or FileState.DocuWareArchived => (Brush)Application.Current.FindResource("Success"),
        FileState.InBasket => (Brush)Application.Current.FindResource("Warning"),
        _ => (Brush)Application.Current.FindResource("Muted"),
    };

    public Visibility StatusVisibility => Status.State == FileState.Unknown ? Visibility.Collapsed : Visibility.Visible;

    static string CabName(string? id) => AppServices.Cabinets.FirstOrDefault(c => c.Id == id)?.Name ?? id ?? "";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>تحميل الصور المصغرة بالخلفية حتى ما تتجمد الواجهة.</summary>
    public static async Task LoadThumbsAsync(IEnumerable<ThumbItem> items, CancellationToken ct)
    {
        foreach (var it in items.ToList())
        {
            if (ct.IsCancellationRequested) return;
            if (string.IsNullOrEmpty(it.FilePath)) continue;
            try
            {
                it.Thumb = await Task.Run(() => ImageTools.LoadThumbnail(it.FilePath, 160), ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException) { return; }
        }
    }
}
