using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace DocScanTara.Imaging;

/// <summary>أدوات الصور: عرض الصفحات، الصور المصغرة، دمج TIFF، التدوير، وقراءة PDF.</summary>
public static class ImageTools
{
    public static bool IsPdf(string path) =>
        path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || (!HasKnownExtension(path) && Sniff(path) == ".pdf");

    static readonly string[] KnownExt = { ".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff", ".dwtiff", ".gif", ".pdf" };
    public static bool HasKnownExtension(string path) => KnownExt.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>
    /// يتعرف على نوع الملف من محتواه (مو من امتداده)، لأن DocuWare يحفظ الصور بامتدادات غريبة.
    /// يرجع الامتداد المناسب أو null إذا مو صورة ولا PDF.
    /// </summary>
    public static string? Sniff(string path)
    {
        try
        {
            Span<byte> b = stackalloc byte[8];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 16);
            int n = fs.Read(b);
            if (n < 4) return null;
            if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return ".jpg";
            if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return ".png";
            if ((b[0] == 0x49 && b[1] == 0x49 && b[2] == 0x2A && b[3] == 0) || (b[0] == 0x4D && b[1] == 0x4D && b[2] == 0 && b[3] == 0x2A)) return ".DWTiff";
            if (b[0] == 0x25 && b[1] == 0x50 && b[2] == 0x44 && b[3] == 0x46) return ".pdf";
            if (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x38) return ".gif";
            if (b[0] == 0x42 && b[1] == 0x4D && n >= 6) return ".bmp";
            return null;
        }
        catch { return null; }
    }

    static T RunSync<T>(Func<Task<T>> f) => Task.Run(f).GetAwaiter().GetResult();

    static BitmapDecoder OpenDecoder(string path)
    {
        var ms = new MemoryStream(File.ReadAllBytes(path)); // لا نقفل الملف
        return BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.OnLoad);
    }

    // ------------------------------------------------------------------ عدد الصفحات
    public static int PageCount(string path)
    {
        try
        {
            if (IsPdf(path)) return RunSync(async () => (int)(await OpenPdf(path)).PageCount);
            return OpenDecoder(path).Frames.Count;
        }
        catch { return 1; }
    }

    // ------------------------------------------------------------------ تحميل صفحة
    /// <summary>يحمل صفحة واحدة (للعرض). آمن للاستدعاء من خيط خلفي.</summary>
    public static async Task<BitmapSource> LoadPageAsync(string path, int index)
    {
        if (IsPdf(path)) return await RenderPdfPage(path, index, 1600).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var dec = OpenDecoder(path);
            var frame = dec.Frames[Math.Clamp(index, 0, dec.Frames.Count - 1)];
            BitmapSource src = frame;
            // صور الأبيض والأسود نحولها حتى تنعرض صح
            if (frame.Format == PixelFormats.BlackWhite || frame.Format == PixelFormats.Indexed1)
                src = new FormatConvertedBitmap(frame, PixelFormats.Gray8, null, 0);
            src.Freeze();
            return src;
        }).ConfigureAwait(false);
    }

    /// <summary>صورة مصغرة للعرض في القوائم.</summary>
    public static BitmapSource? LoadThumbnail(string path, int width = 160)
    {
        try
        {
            if (IsPdf(path)) return RunSync(() => RenderPdfPage(path, 0, (uint)width));
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bi.DecodePixelWidth = width;
            bi.StreamSource = new MemoryStream(File.ReadAllBytes(path));
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ صورة DocuWare المصغرة
    /// <summary>بكسلات BGR 24 بت من الأعلى للأسفل، مثل الصورة المضمنة في بطاقة DocuWare.</summary>
    public static byte[] MakeThumbnailBgr24(string path, int width, out int w, out int h)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.DecodePixelWidth = width;
        bi.StreamSource = new MemoryStream(File.ReadAllBytes(path));
        bi.EndInit();
        var conv = new FormatConvertedBitmap(bi, PixelFormats.Bgr24, null, 0);
        w = conv.PixelWidth;
        h = conv.PixelHeight;
        int stride = (w * 3 + 3) & ~3;
        var px = new byte[stride * h];
        conv.CopyPixels(px, stride, 0);
        return px;
    }

    // ------------------------------------------------------------------ دمج صفحات في TIFF
    public static void SaveMultiPageTiff(IEnumerable<string> files, string outPath)
    {
        var frames = new List<BitmapFrame>();
        foreach (var f in files)
            foreach (var fr in OpenDecoder(f).Frames) frames.Add(fr);
        SaveFramesAsTiff(frames, outPath);
    }

    public static void SaveFramesAsTiff(IList<BitmapFrame> frames, string outPath)
    {
        bool allBw = frames.All(IsBw);
        var enc = new TiffBitmapEncoder { Compression = allBw ? TiffCompressOption.Ccitt4 : TiffCompressOption.Zip };
        foreach (var fr in frames)
        {
            BitmapSource src = fr;
            if (allBw && fr.Format != PixelFormats.BlackWhite)
                src = new FormatConvertedBitmap(fr, PixelFormats.BlackWhite, null, 0);
            enc.Frames.Add(BitmapFrame.Create(src)); // بدون metadata الصيغة الأصلية
        }
        using var fs = File.Create(outPath);
        enc.Save(fs);
    }

    static bool IsBw(BitmapSource s) => s.Format == PixelFormats.BlackWhite || s.Format == PixelFormats.Indexed1;

    // ------------------------------------------------------------------ التدوير
    /// <summary>يدور كل صفحات الملف ويحفظه بنفس الصيغة.</summary>
    public static void RotateFile(string path, int degrees)
    {
        degrees = ((degrees % 360) + 360) % 360;
        if (degrees == 0 || IsPdf(path)) return;
        var dec = OpenDecoder(path);
        BitmapEncoder enc = dec switch
        {
            TiffBitmapDecoder => new TiffBitmapEncoder { Compression = dec.Frames.All(IsBw) ? TiffCompressOption.Ccitt4 : TiffCompressOption.Zip },
            JpegBitmapDecoder => new JpegBitmapEncoder { QualityLevel = 92 },
            PngBitmapDecoder => new PngBitmapEncoder(),
            BmpBitmapDecoder => new BmpBitmapEncoder(),
            _ => throw new NotSupportedException("صيغة الصورة لا تدعم التدوير"),
        };
        foreach (var fr in dec.Frames)
        {
            var rotated = new TransformedBitmap(fr, new RotateTransform(degrees));
            BitmapSource final = rotated;
            if (IsBw(fr) && enc is TiffBitmapEncoder)
                final = new FormatConvertedBitmap(rotated, PixelFormats.BlackWhite, null, 0);
            enc.Frames.Add(BitmapFrame.Create(final));
        }
        var tmp = path + ".tmp";
        using (var fs = File.Create(tmp)) enc.Save(fs);
        File.Move(tmp, path, overwrite: true);
    }

    // ------------------------------------------------------------------ PDF (من ويندوز نفسه)
    static async Task<PdfDocument> OpenPdf(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask().ConfigureAwait(false);
        return await PdfDocument.LoadFromFileAsync(file).AsTask().ConfigureAwait(false);
    }

    static async Task<BitmapSource> RenderPdfPage(string path, int index, uint width)
    {
        var doc = await OpenPdf(path).ConfigureAwait(false);
        using var page = doc.GetPage((uint)Math.Clamp(index, 0, (int)doc.PageCount - 1));
        using var ras = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(ras, new PdfPageRenderOptions { DestinationWidth = width }).AsTask().ConfigureAwait(false);
        ras.Seek(0);
        var ms = new MemoryStream();
        await ras.AsStreamForRead().CopyToAsync(ms).ConfigureAwait(false);
        ms.Position = 0;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = ms;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }
}
