using System.Text;

namespace DocScanTara.DocuWare;

/// <summary>
/// قارئ/كاتب INI بسيط يحافظ على ترتيب الأقسام والمفاتيح، حتى لا نخرب BASKET.INI مال DocuWare.
/// يستخدم Latin1 حتى تبقى البايتات كما هي (الملف الأصلي ANSI).
/// </summary>
public sealed class IniFile
{
    readonly List<(string Section, List<KeyValuePair<string, string>> Items)> _sections = new();
    static readonly Encoding Enc = Encoding.Latin1;

    public static IniFile Load(string path)
    {
        var ini = new IniFile();
        if (!File.Exists(path)) return ini;
        List<KeyValuePair<string, string>>? cur = null;
        foreach (var raw in File.ReadAllLines(path, Enc))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                cur = new List<KeyValuePair<string, string>>();
                ini._sections.Add((line[1..^1], cur));
                continue;
            }
            if (cur == null) continue;
            var eq = line.IndexOf('=');
            if (eq < 0) continue;
            cur.Add(new(line[..eq], line[(eq + 1)..]));
        }
        return ini;
    }

    public void Save(string path)
    {
        var sb = new StringBuilder();
        foreach (var (section, items) in _sections)
        {
            sb.Append('[').Append(section).Append("]\r\n");
            foreach (var kv in items) sb.Append(kv.Key).Append('=').Append(kv.Value).Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), Enc);
    }

    List<KeyValuePair<string, string>> Section(string name, bool create)
    {
        foreach (var s in _sections)
            if (string.Equals(s.Section, name, StringComparison.OrdinalIgnoreCase)) return s.Items;
        var list = new List<KeyValuePair<string, string>>();
        if (create) _sections.Add((name, list));
        return list;
    }

    public string? Get(string section, string key)
    {
        foreach (var kv in Section(section, false))
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        return null;
    }

    public void Set(string section, string key, string value)
    {
        var items = Section(section, true);
        for (int i = 0; i < items.Count; i++)
            if (string.Equals(items[i].Key, key, StringComparison.OrdinalIgnoreCase))
            {
                items[i] = new(items[i].Key, value);
                return;
            }
        items.Add(new(key, value));
    }

    public IReadOnlyList<KeyValuePair<string, string>> Items(string section) => Section(section, false);

    public void ReplaceSection(string section, IEnumerable<KeyValuePair<string, string>> items)
    {
        var list = Section(section, true);
        list.Clear();
        list.AddRange(items);
    }
}
