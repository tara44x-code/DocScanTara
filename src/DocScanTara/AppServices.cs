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

    public static DwBasket BasketFor(CabinetDefinition c) => new(Settings.BasketPathFor(c));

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
