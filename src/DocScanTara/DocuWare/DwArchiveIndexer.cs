using System.Globalization;
using System.Xml.Linq;
using DocScanTara.Archive;
using DocScanTara.Core;

namespace DocScanTara.DocuWare;

/// <summary>
/// يقرا أرشيف DocuWare 5 مباشرة من مجلدات الحفظ (بدون سيرفر، قراءة فقط):
/// كل كتاب = مجلد بيه صوره (f0.jpg، f1.jpg...) وملف XML (مثل 0000000002.xml) بيه كل بياناته:
///   رقم الإضبارة، رقم الكتاب، التاريخ، الموضوع، الجهة، الأسماء (Keywords)، تاريخ الحفظ والمستخدم.
/// البيانات تندخل بفهرس البرنامج حتى البحث يلكاها، والملفات تبقى بمكانها بدون أي تغيير.
/// راجع docs/DOCUWARE_FORMAT.md
/// </summary>
public static class DwArchiveIndexer
{
    /// <summary>مكان حفظ خزانة DocuWare، مثل "File_cab.000001" أو "وارد.000001".</summary>
    public static bool IsStorageFolderName(string name) =>
        name.Length > 7 && name[^7] == '.' && name[^6..].All(char.IsDigit);

    /// <summary>يدور على مجلدات حفظ DocuWare بالبارتشنات (مستويين من الجذر).</summary>
    public static List<string> DetectRoots()
    {
        var found = new List<string>();
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed))
        {
            try
            {
                foreach (var l1 in Directory.EnumerateDirectories(d.RootDirectory.FullName, "*", opts))
                {
                    if (IsStorageFolderName(Path.GetFileName(l1))) { found.Add(l1); continue; }
                    try
                    {
                        foreach (var l2 in Directory.EnumerateDirectories(l1, "*", opts))
                            if (IsStorageFolderName(Path.GetFileName(l2))) found.Add(l2);
                    }
                    catch { }
                }
            }
            catch { }
        }
        return found;
    }

    /// <summary>الخزانة (وارد/صادر) لمجلد حفظ DocuWare: تحديد المستخدم، أو اسم المجلد.</summary>
    public static string? CabinetFor(string root)
    {
        var s = AppServices.Settings;
        foreach (var (path, cab) in s.FolderCabinets)
            if ((root.TrimEnd('\\') + "\\").StartsWith(path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return cab;
        var name = ArabicText.Normalize(Path.GetFileName(root.TrimEnd('\\')));
        foreach (var c in AppServices.Cabinets)
        {
            var key = ArabicText.Normalize(c.Name);
            if (key.StartsWith("ال")) key = key[2..];
            if (key.Length > 1 && name.Contains(key)) return c.Id;
        }
        // "File_cab" = الخزانة الثانية بـ DocuWare (عندكم الصادر)
        if (name.StartsWith("file_cab", StringComparison.OrdinalIgnoreCase))
            return AppServices.Cabinets.FirstOrDefault(c => c.Id == "outgoing")?.Id;
        return null;
    }

    // ------------------------------------------------------------------ قراءة ملف XML واحد
    sealed record RawField(string Tag, string Name, long Id, string Value);

    sealed record RawDoc(string Xml, long MTime, DateTime Stored, string User, List<string> Files, int Pages, List<RawField> Fields);

    static RawDoc? Parse(string xmlPath)
    {
        try
        {
            var x = XDocument.Load(xmlPath);
            if (x.Root?.Name.LocalName != "DWDocument") return null;
            var dir = Path.GetDirectoryName(xmlPath)!;
            var files = x.Descendants("ImageInfos").Descendants("FileInfo")
                .Select(e => (string?)e.Attribute("dwFileName"))
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => Path.Combine(dir, n!))
                .Where(File.Exists)
                .ToList();
            var sys = x.Descendants("SystemProperties").FirstOrDefault();
            DateTime.TryParse((string?)sys?.Element("StoreDateTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var stored);
            var user = (string?)sys?.Element("StoreUser") ?? "";
            int.TryParse((string?)sys?.Element("PageCount"), out var pages);

            var fields = new List<RawField>();
            foreach (var e in x.Descendants("FieldProperties").Elements())
            {
                var tag = e.Name.LocalName;
                var name = (string?)e.Attribute("field") ?? (string?)e.Attribute("name") ?? "";
                long.TryParse((string?)e.Attribute("id"), out var id);
                string value = tag == "Keywords"
                    ? string.Join(FieldDefinition.MultiSeparator, e.Elements("Keyword").Select(k => ((string?)k.Attribute("value") ?? k.Value).Trim()).Where(v => v.Length > 0))
                    : e.Value.Trim();
                if (value.Length > 0) fields.Add(new RawField(tag, name, id, value));
            }
            if (files.Count == 0 && fields.Count == 0) return null;
            return new RawDoc(xmlPath, File.GetLastWriteTimeUtc(xmlPath).Ticks,
                stored == default ? File.GetLastWriteTime(xmlPath) : stored, user, files, Math.Max(pages, files.Count), fields);
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ ربط حقول DocuWare بحقول البرنامج
    /// <summary>
    /// أسماء الحقول بملفات DocuWare تنحفظ مشوهة، فنربط بالترتيب:
    /// حقول النص حسب رقمها (id) من الأصغر: رقم الإضبارة، رقم الكتاب، الموضوع، الجهة، مجلس تحقيقي، جولات تفتيشية...
    /// حقل التاريخ ← تاريخ الكتاب. حقول الأسماء المتعددة (Keywords) بترتيب ظهورها: الشخص المعني، المرفقات.
    /// </summary>
    sealed class FieldMap
    {
        public long MinTextId = long.MaxValue;
        public List<string> KeywordNames = new();
        public List<string> DateNames = new();

        public void Learn(RawDoc d)
        {
            foreach (var f in d.Fields.Where(f => f.Tag == "TextVar" && f.Id > 0)) MinTextId = Math.Min(MinTextId, f.Id);
            foreach (var f in d.Fields.Where(f => f.Tag == "Keywords"))
                if (!KeywordNames.Contains(f.Name)) KeywordNames.Add(f.Name);
            foreach (var f in d.Fields.Where(f => f.Tag == "Date"))
                if (!DateNames.Contains(f.Name)) DateNames.Add(f.Name);
        }

        public Dictionary<string, string> Map(RawDoc d, CabinetDefinition cab)
        {
            var text = cab.Fields.Where(f => f.Type is FieldType.Text or FieldType.Number && !f.IsMulti).Select(f => f.Key).ToList();
            var memo = cab.Fields.Where(f => f.Type == FieldType.Memo).Select(f => f.Key).ToList();
            var dates = cab.Fields.Where(f => f.Type == FieldType.Date).Select(f => f.Key).ToList();
            var multi = cab.Fields.Where(f => f.IsMulti).Select(f => f.Key).ToList();
            var result = new Dictionary<string, string>();
            foreach (var f in d.Fields)
            {
                string? key = null;
                string value = f.Value;
                switch (f.Tag)
                {
                    case "TextVar" or "Text" or "Numeric" or "Decimal":
                        long idx = f.Id > 0 && MinTextId != long.MaxValue ? f.Id - MinTextId : -1;
                        if (idx >= 0 && idx < text.Count) key = text[(int)idx];
                        else if (idx >= text.Count && memo.Count > 0) key = memo[0];
                        break;
                    case "Date" or "DateTime":
                        int di = DateNames.IndexOf(f.Name);
                        if (di >= 0 && di < dates.Count) key = dates[di];
                        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                            value = ArabicText.ToStorageDate(dt);
                        break;
                    case "Keywords":
                        int ki = KeywordNames.IndexOf(f.Name);
                        if (ki >= 0 && ki < multi.Count) key = multi[ki];
                        break;
                }
                if (key == null) continue;
                result[key] = result.TryGetValue(key, out var old) && old.Length > 0 ? old + FieldDefinition.MultiSeparator + value : value;
            }
            return result;
        }
    }

    // ------------------------------------------------------------------ التشغيل
    public sealed record Result(int Total, int Added, int Skipped, List<string> Problems);

    /// <summary>
    /// يقرا كل مجلدات الحفظ. أول مرة يقرا الكل، وبعدها بس الكتب الجديدة أو المعدلة (سريع).
    /// </summary>
    public static Result Run(IEnumerable<string> roots, IProgress<string>? progress, CancellationToken ct)
    {
        var db = AppServices.Store.Db;
        var known = db.ExternalKeys();
        int total = 0, added = 0, skipped = 0;
        var problems = new List<string>();

        foreach (var root in roots.Where(Directory.Exists))
        {
            var cabId = CabinetFor(root);
            var cab = AppServices.Cabinets.FirstOrDefault(c => c.Id == cabId);
            if (cab == null)
            {
                problems.Add($"{root}: ما عرفت إذا وارد لو صادر. حدده من الإعدادات.");
                continue;
            }

            progress?.Report($"قراءة أرشيف DocuWare: {Path.GetFileName(root)}...");
            var xmls = new List<string>();
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (var f in Directory.EnumerateFiles(root, "*.xml", opts))
            {
                ct.ThrowIfCancellationRequested();
                xmls.Add(f);
            }
            total += xmls.Count;

            // نتعلم ترتيب الحقول من عينة (الكتب الجديدة + أول 500)، وبعدها نقرا الجديد بس
            var changed = xmls.Where(x => !known.TryGetValue(x, out var m) || m != File.GetLastWriteTimeUtc(x).Ticks).ToList();
            skipped += xmls.Count - changed.Count;
            if (changed.Count == 0) continue;

            var map = new FieldMap();
            foreach (var sample in xmls.Take(500).Concat(changed.Take(2000)).Distinct())
                if (Parse(sample) is { } d) map.Learn(d);

            var batch = new List<ArchiveDb.ExternalDoc>();
            int n = 0;
            foreach (var xml in changed)
            {
                ct.ThrowIfCancellationRequested();
                var d = Parse(xml);
                if (d == null) continue;
                map.Learn(d);
                batch.Add(new ArchiveDb.ExternalDoc
                {
                    Key = xml,
                    MTime = d.MTime,
                    Cabinet = cab.Id,
                    StoredAt = d.Stored,
                    StoredBy = "DocuWare: " + d.User,
                    Files = d.Files,
                    Pages = d.Pages,
                    Fields = map.Map(d, cab),
                });
                if (batch.Count >= 300)
                {
                    db.UpsertExternal(batch);
                    added += batch.Count;
                    batch.Clear();
                }
                if (++n % 200 == 0) progress?.Report($"قراءة أرشيف DocuWare ({cab.Name}): {n:N0} من {changed.Count:N0}");
            }
            if (batch.Count > 0) { db.UpsertExternal(batch); added += batch.Count; }
        }
        return new Result(total, added, skipped, problems);
    }
}
