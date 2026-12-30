using System.Windows;
using DocScanTara.Archive;
using DocScanTara.Core;

namespace DocScanTara.Views;

/// <summary>الخطوات المشتركة: إرسال ملفات للسلة، وفتح شاشة الحفظ.</summary>
public static class Workflow
{
    /// <summary>كل مجموعة ملفات = كتاب واحد في سلة الخزانة.</summary>
    public static async Task<(List<BasketDocument> Docs, List<string> Errors)> SendToBasketAsync(
        CabinetDefinition cab, IEnumerable<List<string>> groups, bool moveSource, bool old = false, bool mergeIntoOne = true)
    {
        var basket = AppServices.BasketFor(cab, old);
        var docs = new List<BasketDocument>();
        var errors = new List<string>();
        foreach (var g in groups)
        {
            try
            {
                var doc = await Task.Run(() =>
                {
                    // البصمة قبل الإضافة (لأن النقل يحذف الأصل)
                    var hashes = g.Select(FileHash.TryCompute).OfType<string>().ToList();
                    var d = basket.Add(g, moveSource, mergeIntoOne);
                    foreach (var h in hashes) AppServices.Store.Db.AddHash(h, cab.Id, ArchiveDb.StBasket, null, d.DescriptorPath);
                    return d;
                });
                docs.Add(doc);
            }
            catch (Exception ex)
            {
                AppServices.Log(ex);
                errors.Add($"{Path.GetFileName(g.FirstOrDefault() ?? "")}: {ex.Message}");
            }
        }
        AppServices.NotifyBasketsChanged();
        return (docs, errors);
    }

    public static void OpenStore(CabinetDefinition cab, List<BasketDocument> docs, bool old = false)
    {
        if (docs.Count == 0) return;
        var w = new StoreWindow(cab, docs, AppServices.BasketFor(cab, old)) { Owner = Application.Current.MainWindow };
        w.ShowDialog();
        AppServices.NotifyBasketsChanged();
    }

    /// <summary>بعد الإرسال للسلة: نسأل إذا يريد يبدي الحفظ هسه.</summary>
    public static void AskAndOpenStore(CabinetDefinition cab, List<BasketDocument> docs, List<string> errors, bool old = false)
    {
        var owner = Application.Current.MainWindow;
        if (errors.Count > 0)
            MessageBox.Show(owner, "بعض الملفات ما انضافت:\n" + string.Join("\n", errors.Take(15)), "تنبيه",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        if (docs.Count == 0) return;
        var name = AppServices.BasketName(cab, old);
        var r = MessageBox.Show(owner, $"انضاف {docs.Count} كتاب إلى سلة {name}.\nتريد تبدي الحفظ (الفهرسة) هسه؟",
            name, MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r == MessageBoxResult.Yes) OpenStore(cab, docs, old);
    }
}
