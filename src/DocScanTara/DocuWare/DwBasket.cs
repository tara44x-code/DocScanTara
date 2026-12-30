using System.IO.Hashing;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DocScanTara.Core;
using DocScanTara.Imaging;

namespace DocScanTara.DocuWare;

/// <summary>
/// سلة بنمط DocuWare 5: BASKET.INI + بطاقات DOCUnnnn.eee + صور Dnnnneee.ext
/// راجع docs/DOCUWARE_FORMAT.md
/// </summary>
public sealed partial class DwBasket
{
    public string Folder { get; }
    string IniPath => Path.Combine(Folder, "BASKET.INI");

    public DwBasket(string folder)
    {
        Folder = folder;
        Directory.CreateDirectory(folder);
        if (!File.Exists(IniPath)) CreateIni();
    }

    [GeneratedRegex(@"^DOCU(\d{4})\.(\d{3})$", RegexOptions.IgnoreCase)]
    private static partial Regex DescriptorRegex();

    static readonly string[] RasterExt = { ".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff", ".dwtiff", ".gif" };
    public static readonly string[] SupportedExt = RasterExt.Append(".pdf").ToArray();

    // ----------------------------------------------------------------- القراءة
    public List<BasketDocument> List()
    {
        var ini = IniFile.Load(IniPath);
        var order = ini.Items("ORDER")
            .Where(kv => kv.Key != "NOORDER")
            .Select(kv => kv.Value.Split('|')[0])
            .ToList();

        var descriptors = Directory.EnumerateFiles(Folder, "DOCU*.*")
            .Where(p => DescriptorRegex().IsMatch(Path.GetFileName(p)))
            .ToList();

        var result = new List<BasketDocument>();
        foreach (var path in descriptors)
        {
            var doc = TryParse(path);
            if (doc == null) continue;
            var idx = order.FindIndex(o => string.Equals(o, doc.DescriptorName, StringComparison.OrdinalIgnoreCase));
            doc.Order = idx < 0 ? int.MaxValue : idx;
            result.Add(doc);
        }
        return result.OrderBy(d => d.Order).ThenBy(d => d.Created).ToList();
    }

    public BasketDocument? TryParse(string descriptorPath)
    {
        try
        {
            var x = XDocument.Load(descriptorPath);
            var images = x.Descendants("ImageInfos").Descendants("FileInfo")
                .Select(fi => (string?)fi.Attribute("dwFileName") ?? Path.GetFileName((string?)fi.Attribute("fileName") ?? ""))
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => Path.Combine(Folder, n))
                .Where(File.Exists)
                .ToList();
            return new BasketDocument
            {
                DescriptorPath = descriptorPath,
                ImageFiles = images,
                Created = File.GetLastWriteTime(descriptorPath),
            };
        }
        catch
        {
            return null; // بطاقة تالفة: نتجاهلها ولا نوقف البرنامج
        }
    }

    // ----------------------------------------------------------------- الإضافة
    /// <summary>يضيف وثيقة واحدة للسلة من ملف أو أكثر (أكثر من ملف = تُدمج كصفحات TIFF).</summary>
    public BasketDocument Add(IReadOnlyList<string> sourceFiles, bool moveSource) => Add(sourceFiles, moveSource, mergeIntoOne: true);

    /// <summary>
    /// يضيف كتاب واحد للسلة.
    /// mergeIntoOne = true: الملفات صفحات كتاب واحد (مسح ضوئي) وتندمج بملف TIFF واحد.
    /// mergeIntoOne = false: الملف الأول هو الكتاب والباقي مرفقاته، وكل واحد يبقى ملف مستقل
    /// (حتى لما تفتح الكتاب بعدين تعرف وين الكتاب ووين مرفقاته، ويقبل PDF ويا الصور).
    /// </summary>
    public BasketDocument Add(IReadOnlyList<string> sourceFiles, bool moveSource, bool mergeIntoOne)
    {
        if (sourceFiles.Count == 0) throw new ArgumentException("لا توجد ملفات");
        var (n, e) = NextNumber();
        string baseName = $"D{n:D4}{e:D3}";
        string descriptorName = $"DOCU{n:D4}.{e:D3}";
        var images = new List<string>();

        if (sourceFiles.Count == 1 || !mergeIntoOne || sourceFiles.Any(ImageTools.IsPdf))
        {
            for (int i = 0; i < sourceFiles.Count; i++)
            {
                var src = sourceFiles[i];
                var ext = ImageTools.HasKnownExtension(src) ? Path.GetExtension(src) : ImageTools.Sniff(src) ?? Path.GetExtension(src);
                var dst = Path.Combine(Folder, baseName + (i == 0 ? "" : $"_{i + 1}") + MapExtension(ext));
                if (moveSource) File.Move(src, dst); else File.Copy(src, dst);
                images.Add(dst);
            }
        }
        else
        {
            var dst = Path.Combine(Folder, baseName + ".DWTiff");
            ImageTools.SaveMultiPageTiff(sourceFiles, dst);
            if (moveSource) foreach (var f in sourceFiles) TryDelete(f);
            images.Add(dst);
        }

        var descriptorPath = Path.Combine(Folder, descriptorName);
        WriteDescriptor(descriptorPath, descriptorName, images, fields: null);
        AppendOrder(descriptorName);

        return new BasketDocument
        {
            DescriptorPath = descriptorPath,
            ImageFiles = images,
            Created = DateTime.Now,
        };
    }

    /// <summary>يحذف الوثيقة من السلة (البطاقة + الصور) ويحدّث BASKET.INI.</summary>
    public void Remove(BasketDocument doc)
    {
        foreach (var f in doc.ImageFiles) TryDelete(f);
        TryDelete(doc.DescriptorPath);
        var ini = IniFile.Load(IniPath);
        var kept = ini.Items("ORDER")
            .Where(kv => kv.Key != "NOORDER")
            .Where(kv => !string.Equals(kv.Value.Split('|')[0], doc.DescriptorName, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Value)
            .ToList();
        WriteOrder(ini, kept);
        ini.Save(IniPath);
    }

    // ----------------------------------------------------------------- البطاقة XML
    /// <summary>
    /// يكتب بطاقة DWDocument بنفس هيكل DocuWare. إذا fields ليست null تنكتب داخل FieldProperties
    /// (نستخدمها في الأرشيف حتى تكون كل وثيقة مؤرشفة قابلة للنقل لاحقاً).
    /// </summary>
    public static void WriteDescriptor(string descriptorPath, string basketFileName, IReadOnlyList<string> imagePaths,
        IEnumerable<(string Name, string Value)>? fields)
    {
        // كل ملف = جزء: الأول الكتاب، والباقي مرفقاته
        var infos = imagePaths.Select(p => new FileInfo(p)).ToList();
        var pageCounts = imagePaths.Select(p => Math.Max(1, ImageTools.PageCount(p))).ToList();
        string thumbHex = "";
        try
        {
            var px = ImageTools.MakeThumbnailBgr24(imagePaths[0], 64, out var tw, out var th);
            var header = new int[] { 32, tw, th, 24, (int)Crc32.HashToUInt32(px), 0, (int)Crc32.HashToUInt32(px), px.Length };
            var all = new byte[32 + px.Length];
            Buffer.BlockCopy(header, 0, all, 0, 32);
            Buffer.BlockCopy(px, 0, all, 32, px.Length);
            thumbHex = Convert.ToHexString(all).ToLowerInvariant();
        }
        catch { /* بدون صورة مصغرة (مثلاً PDF) */ }

        var now = DateTime.Now;
        uint dwDate = (uint)((now.Year << 16) | (now.Month << 8) | now.Day);
        uint dwTime = (uint)((now.Hour << 24) | (now.Minute << 16) | (now.Second << 8) | (now.Millisecond / 10));

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\r\n",
            OmitXmlDeclaration = true,
            Encoding = new UTF8Encoding(false),
        };
        using var w = XmlWriter.Create(descriptorPath, settings);
        w.WriteStartElement("DWDocument");
        w.WriteAttributeString("DW5BasketFileName", basketFileName);

        w.WriteStartElement("FileInfos");
        w.WriteStartElement("ImageInfos");
        for (int i = 0; i < infos.Count; i++)
        {
            w.WriteStartElement("ImageInfo");
            w.WriteAttributeString("id", $"{i},0,0");
            w.WriteAttributeString("nPages", pageCounts[i] > 1 ? pageCounts[i].ToString() : "0");
            w.WriteStartElement("FileInfo");
            w.WriteAttributeString("fileName", infos[i].FullName);
            w.WriteAttributeString("dwFileName", infos[i].Name);
            w.WriteAttributeString("type", "normal");
            w.WriteAttributeString("length", infos[i].Length.ToString());
            w.WriteEndElement(); w.WriteEndElement();
        }
        w.WriteEndElement(); // ImageInfos

        if (thumbHex.Length > 0)
        {
            w.WriteStartElement("ThumbnailInfos");
            w.WriteStartElement("ImageInfo");
            w.WriteAttributeString("id", "0,0,3");
            w.WriteAttributeString("nPages", "0");
            w.WriteStartElement("FileInfo");
            w.WriteAttributeString("fileName", "thumbnail");
            w.WriteAttributeString("dwFileName", "thumbnail");
            w.WriteAttributeString("type", "embedded");
            w.WriteAttributeString("length", "0");
            w.WriteEndElement(); w.WriteEndElement(); w.WriteEndElement();
        }
        w.WriteEndElement(); // FileInfos

        if (thumbHex.Length > 0)
        {
            w.WriteStartElement("FileDatas");
            w.WriteStartElement("FileDataEntry");
            w.WriteAttributeString("DictionaryEntryKey", "0,0,3");
            w.WriteString(thumbHex);
            w.WriteEndElement(); w.WriteEndElement();
        }

        w.WriteStartElement("Section");
        w.WriteAttributeString("dwguid", Guid.NewGuid().ToString());
        w.WriteAttributeString("number", "0");
        w.WriteAttributeString("startPage", "0");
        w.WriteStartElement("Metadata");
        w.WriteAttributeString("version", "0");
        w.WriteStartElement("SystemProperties");
        w.WriteElementString("Flags", "2");
        w.WriteEndElement();
        w.WriteStartElement("FieldProperties");
        if (fields != null)
            foreach (var (name, value) in fields)
            {
                w.WriteStartElement("Field");
                w.WriteAttributeString("name", name);
                w.WriteString(value);
                w.WriteEndElement();
            }
        w.WriteEndElement(); // FieldProperties
        w.WriteEndElement(); // Metadata

        int pageNo = 0;
        for (int i = 0; i < infos.Count; i++)
        {
            uint checksum = Crc32.HashToUInt32(File.ReadAllBytes(infos[i].FullName));
            for (int p = 0; p < pageCounts[i]; p++, pageNo++)
            {
                w.WriteStartElement("Page");
                w.WriteAttributeString("number", pageNo.ToString());
                w.WriteStartElement("Rendition");
                w.WriteAttributeString("type", "original");
                w.WriteStartElement("Content");
                w.WriteAttributeString("id", $"{i},0,0");
                w.WriteAttributeString("pageNumberInFile", p.ToString());
                w.WriteEndElement();
                if (p == 0)
                {
                    w.WriteStartElement("Annotation");
                    w.WriteAttributeString("UpdateStatus", "Inserted");
                    w.WriteStartElement("DW4CheckSum");
                    w.WriteAttributeString("dwCheckSum", checksum.ToString());
                    w.WriteAttributeString("dwDate", dwDate.ToString());
                    w.WriteAttributeString("dwTime", dwTime.ToString());
                    w.WriteAttributeString("dwImageSize", infos[i].Length.ToString());
                    w.WriteAttributeString("dwSource", "0");
                    w.WriteAttributeString("source", "");
                    w.WriteEndElement(); w.WriteEndElement();
                }
                w.WriteEndElement(); // Rendition original
                if (pageNo == 0 && thumbHex.Length > 0)
                {
                    w.WriteStartElement("Rendition");
                    w.WriteAttributeString("type", "thumbnail");
                    w.WriteStartElement("Content");
                    w.WriteAttributeString("id", "0,0,3");
                    w.WriteAttributeString("pageNumberInFile", "0");
                    w.WriteEndElement(); w.WriteEndElement();
                }
                w.WriteEndElement(); // Page
            }
        }
        w.WriteEndElement(); // Section
        w.WriteEndElement(); // DWDocument
    }

    // ----------------------------------------------------------------- أدوات داخلية
    (int n, int e) NextNumber()
    {
        var used = new HashSet<(int, int)>();
        foreach (var p in Directory.EnumerateFiles(Folder, "DOCU*.*"))
        {
            var m = DescriptorRegex().Match(Path.GetFileName(p));
            if (m.Success) used.Add((int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)));
        }
        int max = used.Count == 0 ? 0 : used.Max(u => u.Item1);
        if (max < 9999 && !ImageExists(max + 1, 1)) return (max + 1, 1);
        for (int e = 1; e <= 999; e++)
            for (int n = 1; n <= 9999; n++)
                if (!used.Contains((n, e)) && !ImageExists(n, e)) return (n, e);
        throw new InvalidOperationException("السلة ممتلئة");
    }

    bool ImageExists(int n, int e) => Directory.EnumerateFiles(Folder, $"D{n:D4}{e:D3}*").Any();

    static string MapExtension(string ext) => ext.ToLowerInvariant() switch
    {
        ".tif" or ".tiff" or ".dwtiff" => ".DWTiff",
        ".jpeg" => ".jpg",
        var x => x,
    };

    void CreateIni()
    {
        var ini = new IniFile();
        ini.Set("SETTINGS", "COLOR", "3");
        ini.Set("SETTINGS", "DW5", "1");
        ini.Set("SETTINGS", "FILLCOUNT", "999");
        ini.Set("SETTINGS", "TEMPLATE", "");
        ini.Set("SETTINGS", "STAMPNAME", "");
        ini.Set("SETTINGS", "STAMPINDEX", "0");
        ini.Set("SETTINGS", "STAMPPUBLIC", "0");
        ini.Set("SETTINGS", "VERIFY_DOCUMENT", "0");
        ini.Set("SETTINGS", "DISPLAY_DOCUMENT_COUNT", "10");
        ini.Set("SETTINGS", "UNIQUEID", "1");
        ini.Set("ORDER", "NOORDER", "0");
        ini.Save(IniPath);
    }

    void AppendOrder(string descriptorName)
    {
        var ini = IniFile.Load(IniPath);
        var entries = ini.Items("ORDER").Where(kv => kv.Key != "NOORDER").Select(kv => kv.Value).ToList();

        long maxKey = entries.Select(v => v.Split('|')).Where(a => a.Length > 1 && long.TryParse(a[1], out _))
                             .Select(a => long.Parse(a[1])).DefaultIfEmpty(0).Max();
        long key = Math.Max(maxKey + 1, (long)(DateTime.Now - new DateTime(1967, 1, 1)).TotalMinutes);
        uint rnd = (uint)Random.Shared.NextInt64(0, uint.MaxValue);
        entries.Add($"{descriptorName}|{key}|{rnd}");
        WriteOrder(ini, entries);

        if (long.TryParse(ini.Get("SETTINGS", "UNIQUEID"), out var uid))
            ini.Set("SETTINGS", "UNIQUEID", (uid + 1).ToString());
        ini.Save(IniPath);
    }

    static void WriteOrder(IniFile ini, List<string> entries)
    {
        var items = new List<KeyValuePair<string, string>> { new("NOORDER", ini.Get("ORDER", "NOORDER") ?? "0") };
        for (int i = 0; i < entries.Count; i++) items.Add(new((i + 1).ToString(), entries[i]));
        ini.ReplaceSection("ORDER", items);
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
