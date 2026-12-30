using DocScanTara.Archive;
using DocScanTara.Core;
using DocScanTara.DocuWare;

namespace DocScanTara;

/// <summary>الخدمات المشتركة بين كل الشاشات.</summary>
public static class AppServices
{
    public static AppSettings Settings { get; private set; } = null!;
    public static List<CabinetDefinition> Cabinets { get; private set; } = new();
    public static ArchiveStore Store { get; private set; } = null!;

    /// <summary>ينطلق لما تتغير السلال (إضافة/حفظ/حذف) حتى تتحدث الشاشات.</summary>
    public static event Action? BasketsChanged;
    public static void NotifyBasketsChanged() => BasketsChanged?.Invoke();

    public static void Init()
    {
        Settings = AppSettings.Load();
        Directory.CreateDirectory(Settings.DataRoot);
        Cabinets = Settings.LoadCabinets();
        Store = new ArchiveStore(Settings);
        Settings.Save();
        var store = Store;
        Task.Run(() =>
        {
            try { store.BackfillHashes(); } catch (Exception ex) { Log(ex); }
        });
    }

    public static void ReloadCabinets() => Cabinets = Settings.LoadCabinets();

    // ------------------------------------------------------------------ أرشيف DocuWare
    /// <summary>ينطلق لما ينتهي تحديث فهرس DocuWare (حتى البحث يتحدث).</summary>
    public static event Action<string>? DocuWareIndexed;
    public static bool DocuWareIndexing { get; private set; }

    /// <summary>
    /// يقرا أرشيف DocuWare بالخلفية. أول مرة يقرا الكل، وبعدها الجديد بس.
    /// </summary>
    public static async Task IndexDocuWareAsync(IProgress<string>? progress = null)
    {
        if (DocuWareIndexing) return;
        DocuWareIndexing = true;
        string msg;
        try
        {
            // كل تشغيل ندور على مجلدات جديدة (سريع: أسماء المجلدات بس، بدون عد الملفات)
            var found = await Task.Run(() => DocuWare.DwArchiveIndexer.DetectRoots());
            bool changed = false;
            foreach (var f in found)
                if (!Settings.DocuWareRoots.Contains(f, StringComparer.OrdinalIgnoreCase)) { Settings.DocuWareRoots.Add(f); changed = true; }
            Settings.DocuWareRootsDetected = true;
            // نسخة 0.8: تصليح ربط حقل الأسماء والمرفقات = نعيد قراءة كتب DocuWare مرة وحدة
            if (Settings.DocuWareMapVersion < 2)
            {
                Store.Db.ResetAllExternal();
                Settings.DocuWareMapVersion = 2;
                changed = true;
            }
            if (changed) Settings.Save();
            if (Settings.DocuWareRoots.Count == 0)
                msg = "ما لكيت مجلدات أرشيف DocuWare. حددها من الإعدادات.";
            else
            {
                var roots = Settings.DocuWareRoots.ToList();
                var r = await Task.Run(() => DocuWare.DwArchiveIndexer.Run(roots, progress, CancellationToken.None));
                var counts = Store.Db.ExternalCountByCabinet();
                msg = "أرشيف DocuWare: " + string.Join(" • ", Cabinets.Select(c => $"{c.Name} {counts.GetValueOrDefault(c.Id):N0}")) +
                      (r.Added > 0 ? $" (جديد: {r.Added:N0})" : "");
                var missing = Cabinets.Where(c => counts.GetValueOrDefault(c.Id) == 0).Select(c => c.Name).ToList();
                if (missing.Count > 0)
                    msg += $"\nما لكيت كتب {string.Join(" و", missing)} بـ DocuWare. حدد مجلدها من الإعدادات ← أرشيف DocuWare ← إضافة.";
                if (r.Problems.Count > 0) msg += "\n" + string.Join("\n", r.Problems);
            }
        }
        catch (Exception ex)
        {
            Log(ex);
            msg = "تعذرت قراءة أرشيف DocuWare: " + ex.Message;
        }
        finally { DocuWareIndexing = false; }
        DocuWareIndexed?.Invoke(msg);
    }

    public static DwBasket BasketFor(CabinetDefinition c, bool old = false) => new(Settings.BasketPathFor(c, old));

    /// <summary>اسم السلة للعرض: "الوارد" أو "الوارد القديم".</summary>
    public static string BasketName(CabinetDefinition c, bool old) => old ? $"{c.Name} القديم" : c.Name;

    /// <summary>عدد الكتب بانتظار الحفظ بسلة.</summary>
    public static int BasketCount(CabinetDefinition c, bool old)
    {
        try { return BasketFor(c, old).List().Count; } catch { return 0; }
    }

    public static string TempFolder => Path.Combine(Settings.DataRoot, "Temp");

    public static void Log(Exception ex)
    {
        try
        {
            var dir = Path.Combine(AppSettings.SettingsDir, "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, $"{DateTime.Now:yyyy-MM-dd}.log"), $"[{DateTime.Now:HH:mm:ss}] {ex}\r\n\r\n");
        }
        catch { }
    }
}
