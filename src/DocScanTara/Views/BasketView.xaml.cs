using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DocScanTara.Core;
using DocScanTara.Imaging;

namespace DocScanTara.Views;

/// <summary>عرض سلة كل خزانة (تقرأ سلال DocuWare أيضاً إذا ربطت المسار بالإعدادات).</summary>
/// <summary>سلة وحدة: خزانة + (جديد أو قديم).</summary>
public sealed record BasketChoice(CabinetDefinition Cab, bool Old)
{
    public override string ToString() => "سلة " + AppServices.BasketName(Cab, Old);
}

public partial class BasketView : UserControl, IPage
{
    readonly ObservableCollection<ThumbItem> _items = new();
    CancellationTokenSource? _cts;
    bool _ready;

    public BasketView()
    {
        InitializeComponent();
        DocsList.ItemsSource = _items;
        Loaded += (_, _) => Init();
        AppServices.BasketsChanged += () => Dispatcher.BeginInvoke(new Action(() => { if (IsVisible) Reload(); }));
    }

    public void OnShown()
    {
        Init();
        Reload();
    }

    void Init()
    {
        if (_ready || AppServices.Settings == null) return;
        _ready = true;
        CabinetBox.ItemsSource = AppServices.Cabinets
            .SelectMany(c => new[] { new BasketChoice(c, false), new BasketChoice(c, true) }).ToList();
        CabinetBox.SelectedIndex = 0;
    }

    /// <summary>من القائمة الجانبية: سلة خزانة معينة.</summary>
    public void SelectCabinet(string? id, bool old = false)
    {
        Init();
        if (CabinetBox.ItemsSource is not IEnumerable<BasketChoice> items) return;
        var target = items.FirstOrDefault(b => b.Cab.Id == id && b.Old == old);
        if (target != null && !ReferenceEquals(CabinetBox.SelectedItem, target)) CabinetBox.SelectedItem = target;
    }

    BasketChoice? Choice => CabinetBox.SelectedItem as BasketChoice;
    CabinetDefinition? Cab => Choice?.Cab;
    bool Old => Choice?.Old == true;

    void Cabinet_SelectionChanged(object sender, SelectionChangedEventArgs e) => Reload();
    void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

    async void Reload()
    {
        if (Cab is not { } cab) return;
        _cts?.Cancel();
        _items.Clear();
        Preview.Clear();
        var basket = AppServices.BasketFor(cab, Old);
        PathText.Text = basket.Folder;
        var docs = await Task.Run(() => basket.List());
        foreach (var d in docs)
            _items.Add(new ThumbItem
            {
                BasketDoc = d,
                FilePath = d.FirstImage ?? "",
                Title = d.DescriptorName,
                SubTitle = d.Created.ToString("yyyy/MM/dd HH:mm"),
            });
        StatusText.Text = $"عدد الكتب بالسلة: {_items.Count}";
        _cts = new CancellationTokenSource();
        await ThumbItem.LoadThumbsAsync(_items, _cts.Token);
    }

    List<BasketDocument> Selected() =>
        _items.Where(i => DocsList.SelectedItems.Contains(i) && i.BasketDoc != null).Select(i => i.BasketDoc!).ToList();

    async void DocsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        StatusText.Text = $"عدد الكتب بالسلة: {_items.Count}   •   المحدد: {DocsList.SelectedItems.Count}";
        if (DocsList.SelectedItems.Count > 0 && DocsList.SelectedItems[DocsList.SelectedItems.Count - 1] is ThumbItem { BasketDoc: { } d })
            await Preview.LoadAsync(d.ImageFiles);
    }

    void DocsList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => StoreSelected_Click(sender, e);

    void StoreSelected_Click(object sender, RoutedEventArgs e)
    {
        if (Cab is not { } cab) return;
        var docs = Selected();
        if (docs.Count == 0) { MessageBox.Show("حدد كتاب أو أكثر."); return; }
        Workflow.OpenStore(cab, docs, Old);
        Reload();
    }

    void StoreAll_Click(object sender, RoutedEventArgs e)
    {
        if (Cab is not { } cab) return;
        var docs = _items.Where(i => i.BasketDoc != null).Select(i => i.BasketDoc!).ToList();
        Workflow.OpenStore(cab, docs, Old);
        Reload();
    }

    async void Rotate_Click(object sender, RoutedEventArgs e)
    {
        var docs = Selected();
        if (docs.Count == 0) return;
        await Task.Run(() =>
        {
            foreach (var d in docs)
                foreach (var f in d.ImageFiles) ImageTools.RotateFile(f, 90);
        });
        Reload();
    }

    async void Merge_Click(object sender, RoutedEventArgs e)
    {
        if (Cab is not { } cab) return;
        var docs = Selected();
        if (docs.Count < 2) { MessageBox.Show("حدد كتابين أو أكثر حتى تدمجهم."); return; }
        var basket = AppServices.BasketFor(cab, Old);
        try
        {
            var files = docs.SelectMany(d => d.ImageFiles).ToList();
            var temp = Path.Combine(AppServices.TempFolder, "merge_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var copies = files.Select((f, i) =>
            {
                var c = Path.Combine(temp, $"{i:D4}{Path.GetExtension(f)}");
                File.Copy(f, c);
                return c;
            }).ToList();
            var merged = await Task.Run(() => basket.Add(copies, moveSource: true, mergeIntoOne: false));
            foreach (var d in docs)
            {
                AppServices.Store.Db.RetargetBasketRef(d.DescriptorPath, merged.DescriptorPath);
                basket.Remove(d);
            }
            try { Directory.Delete(temp, true); } catch { }
        }
        catch (Exception ex)
        {
            MessageBox.Show("تعذر الدمج:\n" + ex.Message, "دمج", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        AppServices.NotifyBasketsChanged();
        Reload();
    }

    async void MoveTo_Click(object sender, RoutedEventArgs e)
    {
        if (Cab is not { } cab) return;
        var docs = Selected();
        var target = AppServices.Cabinets.FirstOrDefault(c => c != cab);
        if (docs.Count == 0 || target == null) return;
        if (AppServices.Cabinets.Count > 2)
        {
            var name = InputBox.Ask("اسم الخزانة المطلوبة:", "نقل", target.Name);
            target = AppServices.Cabinets.FirstOrDefault(c => c.Name == name?.Trim());
            if (target == null) return;
        }
        if (MessageBox.Show($"نقل {docs.Count} كتاب إلى {target.Name}؟", "نقل", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        var from = AppServices.BasketFor(cab, Old);
        var groups = docs.Select(d => d.ImageFiles.ToList()).ToList();
        var (_, errors) = await Workflow.SendToBasketAsync(target, groups, moveSource: false, old: Old, mergeIntoOne: false);
        if (errors.Count == 0)
            foreach (var d in docs)
            {
                from.Remove(d);
                AppServices.Store.Db.RemoveBasketRef(d.DescriptorPath);
            }
        AppServices.NotifyBasketsChanged();
        Reload();
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Cab is not { } cab) return;
        var docs = Selected();
        if (docs.Count == 0) return;
        if (MessageBox.Show($"حذف {docs.Count} كتاب من السلة نهائياً؟", "حذف", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        var basket = AppServices.BasketFor(cab, Old);
        foreach (var d in docs)
        {
            basket.Remove(d);
            AppServices.Store.Db.RemoveBasketRef(d.DescriptorPath);
        }
        AppServices.Store.Db.Audit("حذف من السلة", cab.Id, null, string.Join(", ", docs.Select(d => d.DescriptorName)));
        AppServices.NotifyBasketsChanged();
        Reload();
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Cab is { } cab) Process.Start(new ProcessStartInfo("explorer.exe", AppServices.BasketFor(cab, Old).Folder) { UseShellExecute = true });
    }
}
