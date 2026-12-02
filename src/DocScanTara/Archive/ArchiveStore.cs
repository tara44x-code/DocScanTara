using DocScanTara.Core;
using DocScanTara.DocuWare;
using DocScanTara.Imaging;

namespace DocScanTara.Archive;

/// <summary>
/// الحفظ النهائي في الأرشيف: ينسخ ملف الكتاب لمجلد الأرشيف، يسجل الحقول في قاعدة البيانات،
/// ويكتب بطاقة DWDocument بجانب الملف (حقول مملوءة) حتى يبقى الأرشيف قابل للنقل.
/// هيكل المجلدات: Archive\{الخزانة}\{السنة}\{الشهر}\{رقم 8 مراتب}.ext
/// </summary>
public sealed class ArchiveStore
{
    readonly AppSettings _settings;
    public ArchiveDb Db { get; }

    public ArchiveStore(AppSettings settings)
    {
        _settings = settings;
        Db = new ArchiveDb(settings.DatabasePath);
    }

    public long Store(CabinetDefinition cabinet, BasketDocument doc, IDictionary<string, string> fields,
        bool deleteFromBasket, DwBasket basket)
    {
        if (doc.ImageFiles.Count == 0) throw new InvalidOperationException("الوثيقة بدون ملف صورة");

        int pages = doc.ImageFiles.Sum(ImageTools.PageCount);
        long id = Db.Insert(cabinet.Id, fields, pages);
        try
        {
            var now = DateTime.Now;
            var folder = Path.Combine(_settings.ArchiveRoot, cabinet.Id, now.ToString("yyyy"), now.ToString("MM"));
            Directory.CreateDirectory(folder);
            var baseName = id.ToString("D8");

            string primary;
            var stored = new List<string>();
            bool allRaster = doc.ImageFiles.All(f => !ImageTools.IsPdf(f));
            if (doc.ImageFiles.Count > 1 && allRaster)
            {
                primary = Path.Combine(folder, baseName + ".tif");
                ImageTools.SaveMultiPageTiff(doc.ImageFiles, primary);
                stored.Add(primary);
            }
            else
            {
                for (int i = 0; i < doc.ImageFiles.Count; i++)
                {
                    var src = doc.ImageFiles[i];
                    var ext = Path.GetExtension(src);
                    if (ext.Equals(".DWTiff", StringComparison.OrdinalIgnoreCase)) ext = ".tif";
                    var dst = Path.Combine(folder, baseName + (i == 0 ? "" : $"_{i + 1}") + ext);
                    File.Copy(src, dst, overwrite: true);
                    stored.Add(dst);
                }
                primary = stored[0];
            }

            Db.SetFilePath(id, string.Join("|", stored));

            // البصمات: ملفات المصدر (من وقت الإرسال للسلة) + الملفات النهائية بالأرشيف
            Db.MarkBasketArchived(doc.DescriptorPath, id, cabinet.Id);
            foreach (var f in stored)
                if (FileHash.TryCompute(f) is { } h) Db.AddHash(h, cabinet.Id, ArchiveDb.StArchived, id, f);

            // بطاقة بنمط DocuWare مع الحقول
            var named = cabinet.Fields.Select(f => (f.Label, fields.TryGetValue(f.Key, out var v) ? v : ""));
            DwBasket.WriteDescriptor(Path.Combine(folder, baseName + ".dwxml"), baseName, primary, pages, named);

            Db.Audit("حفظ", cabinet.Id, id, Summary(cabinet, fields));
        }
        catch
        {
            Db.HardDelete(id);
            throw;
        }

        if (deleteFromBasket)
        {
            basket.Remove(doc);
            Db.RemoveBasketRef(doc.DescriptorPath);
        }
        return id;
    }

    /// <summary>يحسب بصمات الوثائق القديمة (مرة وحدة بالخلفية).</summary>
    public void BackfillHashes()
    {
        foreach (var (id, cab, paths) in Db.DocsWithoutHashes())
            foreach (var f in paths.Split('|', StringSplitOptions.RemoveEmptyEntries))
                if (FileHash.TryCompute(f) is { } h) Db.AddHash(h, cab, ArchiveDb.StArchived, id, f);
    }

    /// <summary>حالة ملفات (جديد / بالسلة / مؤرشف) حسب بصمتها.</summary>
    public Dictionary<string, FileStatus> StatusOf(IEnumerable<string> hashes) => Db.Lookup(hashes);

    public static string Summary(CabinetDefinition cabinet, IDictionary<string, string> fields) =>
        string.Join(" | ", cabinet.Fields.Take(3).Select(f => $"{f.Label}: {(fields.TryGetValue(f.Key, out var v) ? v : "")}"));

    public static IReadOnlyList<string> Files(ArchivedDocument d) =>
        d.FilePath.Split('|', StringSplitOptions.RemoveEmptyEntries);
}
