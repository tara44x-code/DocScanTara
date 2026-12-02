using System.Globalization;
using System.Text;

namespace DocScanTara.Archive;

/// <summary>
/// توحيد الكتابة العربية للبحث: أ/إ/آ ← ا ، ة ← ه ، ى ← ي ، حذف التشكيل والتطويل.
/// هيج "الإضبارة" و"الاضباره" تطلع بنفس البحث.
/// </summary>
public static class ArabicText
{
    public static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new StringBuilder(s.Length);
        bool lastSpace = false;
        foreach (var ch0 in s.Trim())
        {
            var ch = ch0;
            if (ch >= 'ً' && ch <= 'ْ') continue; // تشكيل
            if (ch == 'ـ') continue;                    // تطويل
            ch = ch switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ة' => 'ه',
                'ى' => 'ي',
                'ؤ' => 'و',
                'ئ' => 'ي',
                >= '٠' and <= '٩' => (char)('0' + (ch - '٠')), // أرقام هندية ← عربية
                _ => char.ToLowerInvariant(ch),
            };
            if (char.IsWhiteSpace(ch))
            {
                if (lastSpace) continue;
                ch = ' ';
                lastSpace = true;
            }
            else lastSpace = false;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    static readonly string[] DateFormats =
    {
        "d/M/yyyy", "dd/MM/yyyy", "d-M-yyyy", "dd-MM-yyyy", "d.M.yyyy", "yyyy-MM-dd", "yyyy/M/d",
        "d/M/yy", "dd/MM/yy", "d-M-yy", "d.M.yy",
        "d/M", "d-M", "d.M", // بدون سنة = السنة الحالية
    };

    /// <summary>يقبل التاريخ بأكثر من شكل، ويرجعه yyyy-MM-dd للتخزين.</summary>
    public static bool TryParseDate(string? input, out DateTime date)
    {
        date = default;
        var s = Normalize(input).Replace(" ", "").Replace('\\', '/').Replace('،', '/');
        if (s.Length == 0) return false;
        return DateTime.TryParseExact(s, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    public static string ToStorageDate(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string ToDisplayDate(DateTime d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string DisplayFromStorage(string stored) =>
        DateTime.TryParseExact(stored, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? ToDisplayDate(d) : stored;
}
