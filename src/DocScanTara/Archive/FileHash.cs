using System.Security.Cryptography;

namespace DocScanTara.Archive;

/// <summary>بصمة الملف (SHA-256): نفس الملف = نفس البصمة، حتى لو تغير اسمه أو مكانه.</summary>
public static class FileHash
{
    public static string Compute(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    public static string? TryCompute(string path)
    {
        try { return Compute(path); } catch { return null; }
    }
}

public enum FileState
{
    Unknown,
    New,
    InBasket,
    Archived,
    /// <summary>داخل مجلد حفظ خزانة DocuWare (مثل File_cab.000001) — مؤرشف ببرنامج DocuWare.</summary>
    DocuWareArchived,
}

/// <summary>حالة ملف: جديد، بالسلة، أو مؤرشف (ووين).</summary>
public sealed record FileStatus(FileState State, string? CabinetId, long? DocId);
