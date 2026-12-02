using NAPS2.Images;
using NAPS2.Images.Gdi;
using NAPS2.Scan;
using Core = DocScanTara.Core;

namespace DocScanTara.Scanning;

/// <summary>
/// المسح الضوئي عبر مكتبة NAPS2 (تدعم TWAIN و WIA).
/// كل صفحة تنحفظ كملف مؤقت، والطبقة الأعلى تقسمها لكتب وتضيفها للسلة.
/// </summary>
public sealed class ScanService : IDisposable
{
    readonly ScanningContext _ctx;
    readonly ScanController _controller;

    public ScanService()
    {
        _ctx = new ScanningContext(new GdiImageContext());
        // TWAIN أغلب السكنرات 32 بت، فنشغل عامل 32 بت مساعد
        try { _ctx.SetUpWin32Worker(); } catch { }
        _controller = new ScanController(_ctx);
    }

    static Driver Map(Core.ScanDriverKind k) => k == Core.ScanDriverKind.Twain ? Driver.Twain : Driver.Wia;

    public async Task<List<ScanDevice>> GetDevicesAsync(Core.ScanDriverKind driver)
    {
        var list = await _controller.GetDeviceList(Map(driver));
        return list.ToList();
    }

    /// <summary>
    /// يمسح ويرجع مسارات ملفات الصفحات بالترتيب. onPage تنادى بعد كل صفحة (لعرض التقدم).
    /// </summary>
    public async Task<List<string>> ScanAsync(Core.ScanProfile p, ScanDevice device, string tempFolder,
        Action<int>? onPage, CancellationToken ct)
    {
        Directory.CreateDirectory(tempFolder);
        var options = new ScanOptions
        {
            Driver = Map(p.Driver),
            Device = device,
            PaperSource = p.Source switch
            {
                Core.ScanSource.Flatbed => PaperSource.Flatbed,
                Core.ScanSource.Duplex => PaperSource.Duplex,
                _ => PaperSource.Feeder,
            },
            BitDepth = p.Color switch
            {
                Core.ColorMode.Color => BitDepth.Color,
                Core.ColorMode.Grayscale => BitDepth.Grayscale,
                _ => BitDepth.BlackAndWhite,
            },
            Dpi = p.Dpi,
            PageSize = PageSize.A4,
            AutoDeskew = p.AutoDeskew,
            ExcludeBlankPages = p.ExcludeBlankPages,
            Brightness = Math.Clamp(p.Brightness, -1000, 1000),
            Contrast = Math.Clamp(p.Contrast, -1000, 1000),
            UseNativeUI = p.ShowScannerUi,
        };

        var ext = p.Color == Core.ColorMode.BlackAndWhite ? ".tif" : ".jpg";
        var files = new List<string>();
        int n = 0;
        await foreach (var image in _controller.Scan(options, ct))
        {
            using (image)
            {
                var path = Path.Combine(tempFolder, $"scan_{DateTime.Now:yyyyMMdd_HHmmss}_{++n:D4}{ext}");
                image.Save(path);
                files.Add(path);
            }
            onPage?.Invoke(n);
        }
        return files;
    }

    /// <summary>تقسيم صفحات الرزمة إلى كتب حسب الإعداد.</summary>
    public static List<List<string>> Split(List<string> pages, Core.BatchSplit mode, int perDoc)
    {
        if (pages.Count == 0) return new();
        return mode switch
        {
            Core.BatchSplit.EachPage => pages.Select(p => new List<string> { p }).ToList(),
            Core.BatchSplit.EveryNPages => pages.Chunk(Math.Max(1, perDoc)).Select(c => c.ToList()).ToList(),
            _ => new() { pages },
        };
    }

    public void Dispose() => _ctx.Dispose();
}
