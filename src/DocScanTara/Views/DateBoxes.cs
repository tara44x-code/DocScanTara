using System.Windows.Controls;
using DocScanTara.Archive;

namespace DocScanTara.Views;

/// <summary>حقول التاريخ: لما تطلع من الحقل يترتب التاريخ تلقائياً (12/2/26 ← 12/02/2026).</summary>
public static class DateBoxes
{
    public static void AutoFormat(TextBox tb)
    {
        tb.LostKeyboardFocus += (_, _) =>
        {
            if (ArabicText.TryParseDate(tb.Text, out var d))
                tb.Text = ArabicText.ToDisplayDate(d);
        };
    }
}
