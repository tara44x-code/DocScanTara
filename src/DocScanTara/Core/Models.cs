using System.Text.Json.Serialization;

namespace DocScanTara.Core;

public enum FieldType { Text, Date, Number, Memo }

/// <summary>تعريف حقل فهرسة داخل خزانة.</summary>
public sealed class FieldDefinition
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public FieldType Type { get; set; } = FieldType.Text;
    public bool Required { get; set; }
    /// <summary>يظهر قائمة اقتراحات من القيم السابقة.</summary>
    public bool Suggest { get; set; }
    /// <summary>يدخل في فحص التكرار (مثل رقم الكتاب + التاريخ).</summary>
    public bool DuplicateKey { get; set; }
    /// <summary>يزداد تلقائياً عند تفعيل "الترقيم التلقائي".</summary>
    public bool AutoIncrement { get; set; }
    /// <summary>يقبل أكثر من قيمة (مثل الأسماء والمرفقات) — مثل زر &gt;&gt; بـ DocuWare.</summary>
    public bool? Multi { get; set; }

    [JsonIgnore] public bool IsMulti => Multi == true;

    /// <summary>فاصل القيم المتعددة عند التخزين.</summary>
    public const string MultiSeparator = " ؛ ";

    public static List<string> SplitMulti(string? v) =>
        (v ?? "").Split('؛', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
}

/// <summary>خزانة (مثل الوارد أو الصادر).</summary>
public sealed class CabinetDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>مجلد السلة. فارغ = سلة البرنامج الافتراضية. يمكن ربطه بمجلد سلة DocuWare نفسه.</summary>
    public string BasketPath { get; set; } = "";
    /// <summary>سلة "القديم": الكتب القديمة المستوردة من الهارد، معزولة عن الجديدة لحد ما تتصفى.</summary>
    public string OldBasketPath { get; set; } = "";
    public List<FieldDefinition> Fields { get; set; } = new();

    public override string ToString() => Name;
}

public sealed class CabinetsFile
{
    public List<CabinetDefinition> Cabinets { get; set; } = new();
}

/// <summary>وثيقة موجودة في السلة (بانتظار الفهرسة).</summary>
public sealed class BasketDocument
{
    public string DescriptorPath { get; set; } = "";   // DOCUnnnn.eee
    public string DescriptorName => Path.GetFileName(DescriptorPath);
    public List<string> ImageFiles { get; set; } = new();
    public string? FirstImage => ImageFiles.FirstOrDefault();
    public DateTime Created { get; set; }
    public int Order { get; set; }
    public override string ToString() => DescriptorName;
}

/// <summary>وثيقة مؤرشفة.</summary>
public sealed class ArchivedDocument
{
    public long Id { get; set; }
    public string CabinetId { get; set; } = "";
    public DateTime StoredAt { get; set; }
    public string StoredBy { get; set; } = "";
    public string FilePath { get; set; } = "";
    public int Pages { get; set; }
    /// <summary>"docuware" = مقروء من أرشيف DocuWare (للقراءة فقط). فارغ = مؤرشف ببرنامجنا.</summary>
    public string Source { get; set; } = "";
    public bool IsDocuWare => Source == "docuware";
    public Dictionary<string, string> Fields { get; set; } = new();

    [JsonIgnore]
    public string this[string key] => Fields.TryGetValue(key, out var v) ? v : "";
}

public enum ColorMode { Color, Grayscale, BlackAndWhite }
public enum ScanSource { Flatbed, Feeder, Duplex }
public enum ScanDriverKind { Wia, Twain }
public enum BatchSplit { AllInOne, EveryNPages, EachPage }

/// <summary>ملف إعدادات سكنر جاهز.</summary>
public sealed class ScanProfile
{
    public string Name { get; set; } = "كتاب رسمي - أبيض وأسود";
    public ScanDriverKind Driver { get; set; } = ScanDriverKind.Twain;
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }
    public ScanSource Source { get; set; } = ScanSource.Feeder;
    public ColorMode Color { get; set; } = ColorMode.BlackAndWhite;
    public int Dpi { get; set; } = 200;
    public bool AutoDeskew { get; set; } = true;
    public bool ExcludeBlankPages { get; set; } = true;
    public int Brightness { get; set; }
    public int Contrast { get; set; }
    public BatchSplit Split { get; set; } = BatchSplit.AllInOne;
    public int PagesPerDocument { get; set; } = 1;
    public bool ShowScannerUi { get; set; }

    public override string ToString() => Name;
}
