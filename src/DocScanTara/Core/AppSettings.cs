using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace DocScanTara.Core;

/// <summary>إعدادات البرنامج العامة. تُحفظ في %AppData%\DocScanTara\settings.json</summary>
public sealed class AppSettings
{
    public string DataRoot { get; set; } = DefaultDataRoot();
    public bool KeepEntries { get; set; }
    public bool DeleteFromBasket { get; set; } = true;
    public bool IncrementAutomatically { get; set; }
    public bool MoveImportedFiles { get; set; }
    public string LastImportFolder { get; set; } = "";
    public string BackupFolder { get; set; } = "";
    public double StoreFieldsWidth { get; set; } = 360;
    public int ImportGroupMode { get; set; }
    public bool DarkTheme { get; set; }
    /// <summary>مجلدات حفظ خزائن DocuWare (مثل D:\منظومة الارشفة\وارد.000001) اللي البرنامج يقرا منها.</summary>
    public List<string> DocuWareRoots { get; set; } = new();
    public bool DocuWareRootsDetected { get; set; }
    /// <summary>نسخة طريقة ربط حقول DocuWare؛ لما تتغير نعيد قراءة الأرشيف مرة وحدة.</summary>
    public int DocuWareMapVersion { get; set; }
    /// <summary>آخر مكان انفتح بالاستيراد وانفحص (يرجع يفتحه من الذاكرة بدون عد).</summary>
    public List<string> ScannedFolders { get; set; } = new();
    /// <summary>مجلدات حددها المستخدم: المسار ← الخزانة (وارد أو صادر).</summary>
    public Dictionary<string, string> FolderCabinets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int LastProfileIndex { get; set; }
    public List<ScanProfile> Profiles { get; set; } = new()
    {
        new ScanProfile(),
        new ScanProfile { Name = "وثيقة ملونة", Color = ColorMode.Color, Dpi = 200, Source = ScanSource.Flatbed },
        new ScanProfile { Name = "رزمة وجهين - رمادي", Color = ColorMode.Grayscale, Source = ScanSource.Duplex },
    };

    // ---------------------------------------------------------------
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string SettingsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DocScanTara");
    static string SettingsPath => Path.Combine(SettingsDir, "settings.json");

    [JsonIgnore] public string CabinetsPath => Path.Combine(DataRoot, "cabinets.json");
    [JsonIgnore] public string DatabasePath => Path.Combine(DataRoot, "archive.db");
    [JsonIgnore] public string ArchiveRoot => Path.Combine(DataRoot, "Archive");
    [JsonIgnore] public string DefaultBasketRoot => Path.Combine(DataRoot, "Baskets");

    static string DefaultDataRoot()
    {
        // نفضل بارتشن D إذا موجود، مثل ما تشتغل منظومة الأرشفة الحالية
        if (Directory.Exists(@"D:\")) return @"D:\DocScanTara";
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DocScanTara");
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), Json) ?? new AppSettings();
        }
        catch { /* ملف تالف: نرجع للافتراضي */ }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(SettingsDir);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, Json));
    }

    // ---------------------------------------------------------------
    public List<CabinetDefinition> LoadCabinets()
    {
        Directory.CreateDirectory(DataRoot);
        if (!File.Exists(CabinetsPath))
        {
            var src = Path.Combine(AppContext.BaseDirectory, "cabinets.default.json");
            File.Copy(src, CabinetsPath);
        }
        var file = JsonSerializer.Deserialize<CabinetsFile>(File.ReadAllText(CabinetsPath), Json) ?? new CabinetsFile();
        // الملفات القديمة: الأسماء والمرفقات تصير متعددة القيم إذا ما محدد غير هيج
        foreach (var f in file.Cabinets.SelectMany(c => c.Fields))
            if (f.Multi == null && f.Key is "PERSON" or "ATTACHMENTS") f.Multi = true;
        // الصادر: نفس حقول DocuWare (الجهة الصادر منها الكتاب + مجلس تحقيقي + جولات تفتيشية)
        if (file.Cabinets.FirstOrDefault(c => c.Id == "outgoing") is { } outCab)
        {
            bool changed = false;
            var to = outCab.Fields.FirstOrDefault(f => f.Key == "TO_ENTITY");
            if (to != null && to.Label == "الجهة المرسل إليها الكتاب") { to.Label = "الجهة الصادر منها الكتاب"; changed = true; }
            int at = outCab.Fields.FindIndex(f => f.Key == "ATTACHMENTS") + 1;
            if (at <= 0) at = outCab.Fields.Count;
            foreach (var (key, label) in new[] { ("INVESTIGATION", "مجلس تحقيقي"), ("INSPECTION", "جولات تفتيشية") })
                if (outCab.Fields.All(f => f.Key != key))
                {
                    outCab.Fields.Insert(Math.Min(at++, outCab.Fields.Count), new FieldDefinition { Key = key, Label = label, Suggest = true });
                    changed = true;
                }
            if (changed) File.WriteAllText(CabinetsPath, JsonSerializer.Serialize(new CabinetsFile { Cabinets = file.Cabinets }, Json));
        }
        return file.Cabinets;
    }

    public void SaveCabinets(List<CabinetDefinition> cabinets)
    {
        File.WriteAllText(CabinetsPath, JsonSerializer.Serialize(new CabinetsFile { Cabinets = cabinets }, Json));
    }

    public string BasketPathFor(CabinetDefinition c) =>
        string.IsNullOrWhiteSpace(c.BasketPath) ? Path.Combine(DefaultBasketRoot, c.Id) : c.BasketPath;

    public string OldBasketPathFor(CabinetDefinition c) =>
        string.IsNullOrWhiteSpace(c.OldBasketPath) ? Path.Combine(DefaultBasketRoot, c.Id + "_old") : c.OldBasketPath;

    public string BasketPathFor(CabinetDefinition c, bool old) => old ? OldBasketPathFor(c) : BasketPathFor(c);
}
