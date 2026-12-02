using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Imaging;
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
    public Visibility PdfBadge => ImageTools.IsPdf(FilePath) ? Visibility.Visible : Visibility.Collapsed;

    BitmapSource? _thumb;
    public BitmapSource? Thumb
    {
        get => _thumb;
        set { _thumb = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb))); }
    }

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
