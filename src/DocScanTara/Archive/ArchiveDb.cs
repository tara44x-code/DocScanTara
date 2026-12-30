using System.Globalization;
using DocScanTara.Core;
using Microsoft.Data.Sqlite;

namespace DocScanTara.Archive;

/// <summary>قاعدة بيانات الأرشيف (SQLite): الوثائق، قيم الحقول، وسجل العمليات.</summary>
public sealed class ArchiveDb
{
    readonly string _cs;

    public ArchiveDb(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _cs = new SqliteConnectionStringBuilder { DataSource = path, Cache = SqliteCacheMode.Shared }.ToString();
        using var c = Open();
        Exec(c, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS documents(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                cabinet TEXT NOT NULL,
                stored_at TEXT NOT NULL,
                stored_by TEXT,
                file_path TEXT NOT NULL DEFAULT '',
                pages INTEGER NOT NULL DEFAULT 1,
                deleted INTEGER NOT NULL DEFAULT 0);
            CREATE INDEX IF NOT EXISTS ix_doc_cab ON documents(cabinet, deleted);
            CREATE TABLE IF NOT EXISTS field_values(
                doc_id INTEGER NOT NULL,
                field TEXT NOT NULL,
                value TEXT NOT NULL DEFAULT '',
                norm TEXT NOT NULL DEFAULT '',
                PRIMARY KEY(doc_id, field));
            CREATE INDEX IF NOT EXISTS ix_fv_field ON field_values(field, norm);
            CREATE TABLE IF NOT EXISTS file_hashes(
                hash TEXT NOT NULL,
                cabinet TEXT,
                status TEXT NOT NULL,
                doc_id INTEGER,
                ref TEXT,
                at TEXT);
            CREATE INDEX IF NOT EXISTS ix_fh_hash ON file_hashes(hash);
            CREATE INDEX IF NOT EXISTS ix_fh_ref ON file_hashes(ref);
            CREATE TABLE IF NOT EXISTS hash_cache(
                path TEXT PRIMARY KEY,
                size INTEGER NOT NULL,
                mtime INTEGER NOT NULL,
                hash TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS ext_files(
                path TEXT PRIMARY KEY,
                doc_id INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS audit(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                at TEXT NOT NULL,
                user TEXT,
                action TEXT NOT NULL,
                cabinet TEXT,
                doc_id INTEGER,
                details TEXT);
            """);
        Migrate(c);
    }

    /// <summary>أعمدة جديدة لقواعد البيانات القديمة (بدون ما تضيع البيانات).</summary>
    void Migrate(SqliteConnection c)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(documents)";
            using var r = cmd.ExecuteReader();
            while (r.Read()) cols.Add(r.GetString(1));
        }
        if (!cols.Contains("source")) Exec(c, "ALTER TABLE documents ADD COLUMN source TEXT NOT NULL DEFAULT ''");
        if (!cols.Contains("ext_key")) Exec(c, "ALTER TABLE documents ADD COLUMN ext_key TEXT");
        if (!cols.Contains("ext_mtime")) Exec(c, "ALTER TABLE documents ADD COLUMN ext_mtime INTEGER NOT NULL DEFAULT 0");
        Exec(c, "CREATE UNIQUE INDEX IF NOT EXISTS ix_doc_ext ON documents(ext_key)");
    }

    SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }

    static void Exec(SqliteConnection c, string sql, SqliteTransaction? tx = null, params (string, object?)[] ps)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- إدخال وتعديل
    public long Insert(string cabinet, IDictionary<string, string> fields, int pages)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        long id;
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO documents(cabinet, stored_at, stored_by, pages) VALUES($c,$t,$u,$p); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$c", cabinet);
            cmd.Parameters.AddWithValue("$t", Now());
            cmd.Parameters.AddWithValue("$u", Environment.UserName);
            cmd.Parameters.AddWithValue("$p", pages);
            id = (long)cmd.ExecuteScalar()!;
        }
        WriteFields(c, tx, id, fields);
        tx.Commit();
        return id;
    }

    public void SetFilePath(long id, string filePath)
    {
        using var c = Open();
        Exec(c, "UPDATE documents SET file_path=$f WHERE id=$id", null, ("$f", filePath), ("$id", id));
    }

    public void UpdateFields(long id, IDictionary<string, string> fields)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        WriteFields(c, tx, id, fields);
        tx.Commit();
    }

    static void WriteFields(SqliteConnection c, SqliteTransaction tx, long id, IDictionary<string, string> fields)
    {
        foreach (var (k, v) in fields)
            Exec(c, "INSERT OR REPLACE INTO field_values(doc_id, field, value, norm) VALUES($d,$f,$v,$n)", tx,
                ("$d", id), ("$f", k), ("$v", v ?? ""), ("$n", ArabicText.Normalize(v)));
    }

    public void MarkDeleted(long id)
    {
        using var c = Open();
        Exec(c, "UPDATE documents SET deleted=1 WHERE id=$id; DELETE FROM file_hashes WHERE doc_id=$id AND status<>'basket';", null, ("$id", id));
    }

    /// <summary>يخلي كل كتب DocuWare تنقرا من جديد بالتشغيل الجاي (بعد تصليح ربط الحقول).</summary>
    public void ResetAllExternal()
    {
        using var c = Open();
        Exec(c, "UPDATE documents SET ext_mtime=0 WHERE ext_key IS NOT NULL", null);
    }

    /// <summary>عدد كتب DocuWare بكل خزانة.</summary>
    public Dictionary<string, int> ExternalCountByCabinet()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT cabinet, COUNT(*) FROM documents WHERE ext_key IS NOT NULL AND deleted=0 GROUP BY cabinet";
        var r = new Dictionary<string, int>();
        using var rd = cmd.ExecuteReader();
        while (rd.Read()) r[rd.GetString(0)] = rd.GetInt32(1);
        return r;
    }

    public void HardDelete(long id)
    {
        using var c = Open();
        Exec(c, "DELETE FROM field_values WHERE doc_id=$id; DELETE FROM documents WHERE id=$id;", null, ("$id", id));
    }

    public void Audit(string action, string? cabinet, long? docId, string? details)
    {
        using var c = Open();
        Exec(c, "INSERT INTO audit(at,user,action,cabinet,doc_id,details) VALUES($a,$u,$x,$c,$d,$t)", null,
            ("$a", Now()), ("$u", Environment.UserName), ("$x", action), ("$c", cabinet), ("$d", docId), ("$t", details));
    }

    // ---------------------------------------------------------------- استعلامات
    /// <summary>يرجع رقم وثيقة موجودة بنفس قيم الحقول المحددة (فحص التكرار)، أو null.</summary>
    public long? FindDuplicate(string cabinet, IDictionary<string, string> keyFields, long? excludeId = null)
    {
        var keys = keyFields.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).ToList();
        if (keys.Count == 0) return null;
        using var c = Open();
        using var cmd = c.CreateCommand();
        var sql = "SELECT d.id FROM documents d WHERE d.cabinet=$c AND d.deleted=0";
        cmd.Parameters.AddWithValue("$c", cabinet);
        for (int i = 0; i < keys.Count; i++)
        {
            sql += $" AND EXISTS(SELECT 1 FROM field_values f WHERE f.doc_id=d.id AND f.field=$k{i} AND f.norm=$v{i})";
            cmd.Parameters.AddWithValue($"$k{i}", keys[i].Key);
            cmd.Parameters.AddWithValue($"$v{i}", ArabicText.Normalize(keys[i].Value));
        }
        if (excludeId.HasValue)
        {
            sql += " AND d.id<>$x";
            cmd.Parameters.AddWithValue("$x", excludeId.Value);
        }
        cmd.CommandText = sql + " LIMIT 1";
        var r = cmd.ExecuteScalar();
        return r == null ? null : (long)r;
    }

    /// <summary>القيم السابقة للحقل، الأكثر استخداماً أولاً (لقوائم الاقتراحات).</summary>
    public List<string> Suggestions(string cabinet, string field, int limit = 500)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT f.value FROM field_values f JOIN documents d ON d.id=f.doc_id
            WHERE d.cabinet=$c AND d.deleted=0 AND f.field=$f AND f.value<>''
            GROUP BY f.value ORDER BY COUNT(*) DESC, MAX(d.id) DESC LIMIT $l
            """;
        cmd.Parameters.AddWithValue("$c", cabinet);
        cmd.Parameters.AddWithValue("$f", field);
        cmd.Parameters.AddWithValue("$l", limit);
        var list = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    /// <summary>أكبر قيمة رقمية مخزونة في الحقل (للترقيم التلقائي).</summary>
    public long MaxNumber(string cabinet, string field)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT MAX(CAST(f.norm AS INTEGER)) FROM field_values f JOIN documents d ON d.id=f.doc_id
            WHERE d.cabinet=$c AND d.deleted=0 AND f.field=$f AND f.norm<>'' AND f.norm NOT GLOB '*[^0-9]*'
            """;
        cmd.Parameters.AddWithValue("$c", cabinet);
        cmd.Parameters.AddWithValue("$f", field);
        var r = cmd.ExecuteScalar();
        return r is long l ? l : 0;
    }

    public sealed class SearchQuery
    {
        public string Cabinet { get; set; } = "";
        public Dictionary<string, string> Contains { get; } = new();
        /// <summary>حقل ← حقول ثانية تنبحث وياه بنفس الكلمة (مثل رقم الكتاب ← المرفقات).</summary>
        public Dictionary<string, string[]> AlsoIn { get; } = new();
        public string? FreeText { get; set; }
        public string? DateField { get; set; }
        public DateTime? From { get; set; }
        public DateTime? To { get; set; }
        /// <summary>مثل DocuWare: AND = كل الحقول لازم تطابق، OR = يكفي حقل واحد.</summary>
        public bool Or { get; set; }
        /// <summary>من تاريخ – إلى تاريخ لكل حقل تاريخ.</summary>
        public Dictionary<string, (DateTime? From, DateTime? To)> DateRanges { get; } = new();
        /// <summary>تاريخ الحفظ (Storage date) من – إلى.</summary>
        public DateTime? StoredFrom { get; set; }
        public DateTime? StoredTo { get; set; }
        public int Limit { get; set; } = 3000;
    }

    /// <summary>كلمات البحث بعد التوحيد: النجمة (*) و؟ تصير "أي شي"، والفواصل تتشال.</summary>
    static List<string> SearchWords(string? text)
    {
        var n = ArabicText.Normalize(text).Replace('\\', ' ').Replace('%', ' ').Replace('_', ' ');
        n = n.Replace('*', ' ').Replace('?', ' ').Replace('؟', ' ').Replace('>', ' ').Replace('؛', ' ').Replace(';', ' ').Replace('،', ' ').Replace(',', ' ');
        return n.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    public List<ArchivedDocument> Search(SearchQuery q)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        var sql = "SELECT d.id, d.cabinet, d.stored_at, d.stored_by, d.file_path, d.pages, d.source FROM documents d WHERE d.cabinet=$c AND d.deleted=0";
        cmd.Parameters.AddWithValue("$c", q.Cabinet);
        int i = 0;
        var conds = new List<string>();
        foreach (var (k, v) in q.Contains.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)))
        {
            // مثل DocuWare: النجمة (*) تعني "أي شي". وكل كلمة تنبحث وحدها بنفس الحقل،
            // فـ "محمد علي حسين" يلكى "محمد علي حسين الربيعي" و"علي محمد..." لو الكلمات موجودة.
            var words = SearchWords(v);
            if (words.Count == 0) continue;
            var parts = new List<string>();
            foreach (var w in words)
            {
                parts.Add($"f.norm LIKE $v{i}_{parts.Count} ESCAPE '\\'");
                cmd.Parameters.AddWithValue($"$v{i}_{parts.Count - 1}", "%" + w + "%");
            }
            // حقول إضافية تنبحث وياه (مثلاً رقم الكتاب يندور هم بالمرفقات)
            var fieldSql = $"f.field=$k{i}";
            if (q.AlsoIn.TryGetValue(k, out var extra))
                for (int x = 0; x < extra.Length; x++)
                {
                    fieldSql += $" OR f.field=$k{i}x{x}";
                    cmd.Parameters.AddWithValue($"$k{i}x{x}", extra[x]);
                }
            conds.Add($"EXISTS(SELECT 1 FROM field_values f WHERE f.doc_id=d.id AND ({fieldSql}) AND {string.Join(" AND ", parts)})");
            cmd.Parameters.AddWithValue($"$k{i}", k);
            i++;
        }
        foreach (var (k, (from, to)) in q.DateRanges.Where(kv => kv.Value.From.HasValue || kv.Value.To.HasValue))
        {
            var cnd = $"EXISTS(SELECT 1 FROM field_values f WHERE f.doc_id=d.id AND f.field=$dk{i} AND f.value<>''";
            cmd.Parameters.AddWithValue($"$dk{i}", k);
            if (from.HasValue) { cnd += $" AND f.value>=$df{i}"; cmd.Parameters.AddWithValue($"$df{i}", ArabicText.ToStorageDate(from.Value)); }
            if (to.HasValue) { cnd += $" AND f.value<=$dt{i}"; cmd.Parameters.AddWithValue($"$dt{i}", ArabicText.ToStorageDate(to.Value)); }
            conds.Add(cnd + ")");
            i++;
        }
        if (conds.Count > 0) sql += " AND (" + string.Join(q.Or ? " OR " : " AND ", conds) + ")";
        if (q.StoredFrom.HasValue) { sql += " AND substr(d.stored_at,1,10)>=$sf"; cmd.Parameters.AddWithValue("$sf", ArabicText.ToStorageDate(q.StoredFrom.Value)); }
        if (q.StoredTo.HasValue) { sql += " AND substr(d.stored_at,1,10)<=$st"; cmd.Parameters.AddWithValue("$st", ArabicText.ToStorageDate(q.StoredTo.Value)); }
        if (!string.IsNullOrWhiteSpace(q.FreeText))
        {
            // كل كلمة لازم تكون موجودة بأي حقل
            foreach (var word in SearchWords(q.FreeText))
            {
                sql += $" AND EXISTS(SELECT 1 FROM field_values f WHERE f.doc_id=d.id AND f.norm LIKE $w{i} ESCAPE '\\')";
                cmd.Parameters.AddWithValue($"$w{i}", "%" + word + "%");
                i++;
            }
        }
        if (q.DateField != null && (q.From.HasValue || q.To.HasValue))
        {
            sql += " AND EXISTS(SELECT 1 FROM field_values f WHERE f.doc_id=d.id AND f.field=$df";
            cmd.Parameters.AddWithValue("$df", q.DateField);
            if (q.From.HasValue) { sql += " AND f.value>=$from"; cmd.Parameters.AddWithValue("$from", ArabicText.ToStorageDate(q.From.Value)); }
            if (q.To.HasValue) { sql += " AND f.value<=$to"; cmd.Parameters.AddWithValue("$to", ArabicText.ToStorageDate(q.To.Value)); }
            sql += ")";
        }
        cmd.CommandText = sql + " ORDER BY d.id DESC LIMIT $lim";
        cmd.Parameters.AddWithValue("$lim", q.Limit);

        var docs = new List<ArchivedDocument>();
        using (var r = cmd.ExecuteReader())
            while (r.Read()) docs.Add(ReadDoc(r));
        LoadFields(c, docs);
        return docs;
    }

    public ArchivedDocument? Get(long id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, cabinet, stored_at, stored_by, file_path, pages, source FROM documents WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        ArchivedDocument? doc = null;
        using (var r = cmd.ExecuteReader())
            if (r.Read()) doc = ReadDoc(r);
        if (doc != null) LoadFields(c, new() { doc });
        return doc;
    }

    static ArchivedDocument ReadDoc(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        CabinetId = r.GetString(1),
        StoredAt = DateTime.ParseExact(r.GetString(2), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        StoredBy = r.IsDBNull(3) ? "" : r.GetString(3),
        FilePath = r.GetString(4),
        Pages = r.GetInt32(5),
        Source = r.FieldCount > 6 && !r.IsDBNull(6) ? r.GetString(6) : "",
    };

    static void LoadFields(SqliteConnection c, List<ArchivedDocument> docs)
    {
        if (docs.Count == 0) return;
        var map = docs.ToDictionary(d => d.Id);
        foreach (var chunk in docs.Select(d => d.Id).Chunk(500))
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT doc_id, field, value FROM field_values WHERE doc_id IN ({string.Join(",", chunk)})";
            using var r = cmd.ExecuteReader();
            while (r.Read()) map[r.GetInt64(0)].Fields[r.GetString(1)] = r.GetString(2);
        }
    }

    public (int Total, int Today) Counts(string cabinet)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*), SUM(CASE WHEN substr(stored_at,1,10)=$d THEN 1 ELSE 0 END) FROM documents WHERE cabinet=$c AND deleted=0";
        cmd.Parameters.AddWithValue("$c", cabinet);
        cmd.Parameters.AddWithValue("$d", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var r = cmd.ExecuteReader();
        r.Read();
        return (r.GetInt32(0), r.IsDBNull(1) ? 0 : r.GetInt32(1));
    }

    public List<(string At, string User, string Action, string Cabinet, long? DocId, string Details)> RecentAudit(int limit = 200)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT at,user,action,cabinet,doc_id,details FROM audit ORDER BY id DESC LIMIT $l";
        cmd.Parameters.AddWithValue("$l", limit);
        var list = new List<(string, string, string, string, long?, string)>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add((r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetString(2),
                r.IsDBNull(3) ? "" : r.GetString(3), r.IsDBNull(4) ? null : r.GetInt64(4), r.IsDBNull(5) ? "" : r.GetString(5)));
        return list;
    }

    // ---------------------------------------------------------------- بصمات الملفات (هل الملف مؤرشف؟)
    public const string StBasket = "basket", StArchived = "archived";

    public void AddHash(string hash, string cabinet, string status, long? docId, string? refPath)
    {
        using var c = Open();
        Exec(c, "INSERT INTO file_hashes(hash,cabinet,status,doc_id,ref,at) VALUES($h,$c,$s,$d,$r,$a)", null,
            ("$h", hash), ("$c", cabinet), ("$s", status), ("$d", docId), ("$r", refPath), ("$a", Now()));
    }

    /// <summary>بعد الحفظ: كل بصمات وثيقة السلة تصير "مؤرشفة".</summary>
    public void MarkBasketArchived(string refPath, long docId, string cabinet)
    {
        using var c = Open();
        Exec(c, "UPDATE file_hashes SET status=$s, doc_id=$d, cabinet=$c WHERE ref=$r AND status=$b", null,
            ("$s", StArchived), ("$d", docId), ("$c", cabinet), ("$r", refPath), ("$b", StBasket));
    }

    public void RemoveBasketRef(string refPath)
    {
        using var c = Open();
        Exec(c, "DELETE FROM file_hashes WHERE ref=$r AND status=$b", null, ("$r", refPath), ("$b", StBasket));
    }

    public void RetargetBasketRef(string oldRef, string newRef)
    {
        using var c = Open();
        Exec(c, "UPDATE file_hashes SET ref=$n WHERE ref=$o AND status=$b", null, ("$n", newRef), ("$o", oldRef), ("$b", StBasket));
    }

    /// <summary>حالة مجموعة بصمات. المؤرشف (غير المحذوف) يغلب على "بالسلة".</summary>
    public Dictionary<string, FileStatus> Lookup(IEnumerable<string> hashes)
    {
        var result = new Dictionary<string, FileStatus>();
        using var c = Open();
        foreach (var chunk in hashes.Distinct().Chunk(400))
        {
            using var cmd = c.CreateCommand();
            var names = chunk.Select((h, i) => { cmd.Parameters.AddWithValue($"$h{i}", h); return $"$h{i}"; });
            cmd.CommandText = $"""
                SELECT f.hash, f.status, f.cabinet, f.doc_id FROM file_hashes f
                LEFT JOIN documents d ON d.id=f.doc_id
                WHERE f.hash IN ({string.Join(",", names)})
                  AND (f.status=$b OR (d.id IS NOT NULL AND d.deleted=0))
                """;
            cmd.Parameters.AddWithValue("$b", StBasket);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var hash = r.GetString(0);
                var st = r.GetString(1) == StArchived ? FileState.Archived : FileState.InBasket;
                var fs = new FileStatus(st, r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetInt64(3));
                if (!result.TryGetValue(hash, out var old) || (old.State == FileState.InBasket && st == FileState.Archived))
                    result[hash] = fs;
            }
        }
        return result;
    }

    // ---------------------------------------------------------------- ذاكرة البصمات (حتى ما نعيد الحساب كل مرة)
    /// <summary>البصمات المحفوظة لهاي المسارات، إذا الملف ما تغير (نفس الحجم والوقت).</summary>
    public Dictionary<string, string> CachedHashes(IEnumerable<(string Path, long Size, long MTime)> files)
    {
        var want = files.ToDictionary(f => f.Path.ToLowerInvariant(), f => f, StringComparer.Ordinal);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var c = Open();
        foreach (var chunk in want.Keys.Chunk(400))
        {
            using var cmd = c.CreateCommand();
            var names = chunk.Select((p, i) => { cmd.Parameters.AddWithValue($"$p{i}", p); return $"$p{i}"; }).ToList();
            cmd.CommandText = $"SELECT path, size, mtime, hash FROM hash_cache WHERE path IN ({string.Join(",", names)})";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var f = want[r.GetString(0)];
                if (r.GetInt64(1) == f.Size && r.GetInt64(2) == f.MTime) result[f.Path] = r.GetString(3);
            }
        }
        return result;
    }

    public void CacheHashes(IEnumerable<(string Path, long Size, long MTime, string Hash)> items)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var (path, size, mtime, hash) in items)
            Exec(c, "INSERT OR REPLACE INTO hash_cache(path,size,mtime,hash) VALUES($p,$s,$m,$h)", tx,
                ("$p", path.ToLowerInvariant()), ("$s", size), ("$m", mtime), ("$h", hash));
        tx.Commit();
    }

    /// <summary>عدة وثائق مع حقولها (لعرض بيانات الكتب المؤرشفة بقائمة الاستيراد).</summary>
    public Dictionary<long, ArchivedDocument> GetMany(IEnumerable<long> ids)
    {
        var docs = new List<ArchivedDocument>();
        using var c = Open();
        foreach (var chunk in ids.Distinct().Chunk(500))
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT id, cabinet, stored_at, stored_by, file_path, pages, source FROM documents WHERE id IN ({string.Join(",", chunk)})";
            using var r = cmd.ExecuteReader();
            while (r.Read()) docs.Add(ReadDoc(r));
        }
        LoadFields(c, docs);
        return docs.ToDictionary(d => d.Id);
    }

    // ---------------------------------------------------------------- أرشيف DocuWare (قراءة فقط)
    public sealed class ExternalDoc
    {
        public string Key { get; set; } = "";       // مسار ملف XML مال DocuWare
        public long MTime { get; set; }
        public string Cabinet { get; set; } = "";
        public DateTime StoredAt { get; set; }
        public string StoredBy { get; set; } = "";
        public List<string> Files { get; set; } = new();
        public int Pages { get; set; }
        public Dictionary<string, string> Fields { get; set; } = new();
    }

    /// <summary>كتب DocuWare اللي انقرت قبل: المسار ← وقت تعديل ملفه.</summary>
    public Dictionary<string, long> ExternalKeys()
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT ext_key, ext_mtime FROM documents WHERE ext_key IS NOT NULL";
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetString(0)] = r.GetInt64(1);
        return map;
    }

    /// <summary>يضيف أو يحدّث كتب DocuWare بالفهرس (دفعة وحدة، سريع).</summary>
    public void UpsertExternal(IEnumerable<ExternalDoc> docs)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var d in docs)
        {
            long id;
            using (var find = c.CreateCommand())
            {
                find.Transaction = tx;
                find.CommandText = "SELECT id FROM documents WHERE ext_key=$k";
                find.Parameters.AddWithValue("$k", d.Key);
                var found = find.ExecuteScalar();
                id = found is long l ? l : 0;
            }
            var stored = d.StoredAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            var files = string.Join("|", d.Files);
            if (id == 0)
            {
                using var ins = c.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO documents(cabinet, stored_at, stored_by, file_path, pages, source, ext_key, ext_mtime)
                    VALUES($c,$t,$u,$f,$p,'docuware',$k,$m); SELECT last_insert_rowid();
                    """;
                ins.Parameters.AddWithValue("$c", d.Cabinet);
                ins.Parameters.AddWithValue("$t", stored);
                ins.Parameters.AddWithValue("$u", d.StoredBy);
                ins.Parameters.AddWithValue("$f", files);
                ins.Parameters.AddWithValue("$p", d.Pages);
                ins.Parameters.AddWithValue("$k", d.Key);
                ins.Parameters.AddWithValue("$m", d.MTime);
                id = (long)ins.ExecuteScalar()!;
            }
            else
            {
                Exec(c, "UPDATE documents SET cabinet=$c, stored_at=$t, stored_by=$u, file_path=$f, pages=$p, ext_mtime=$m, deleted=0 WHERE id=$id", tx,
                    ("$c", d.Cabinet), ("$t", stored), ("$u", d.StoredBy), ("$f", files), ("$p", d.Pages), ("$m", d.MTime), ("$id", id));
                Exec(c, "DELETE FROM field_values WHERE doc_id=$id; DELETE FROM ext_files WHERE doc_id=$id;", tx, ("$id", id));
            }
            WriteFields(c, tx, id, d.Fields);
            foreach (var f in d.Files)
                Exec(c, "INSERT OR REPLACE INTO ext_files(path, doc_id) VALUES($p,$d)", tx, ("$p", f.ToLowerInvariant()), ("$d", id));
        }
        tx.Commit();
    }

    /// <summary>أي كتاب DocuWare ينتمي إله هذا الملف (حسب مساره).</summary>
    public Dictionary<string, long> DocsByFiles(IEnumerable<string> paths)
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var c = Open();
        foreach (var chunk in paths.Select(p => p.ToLowerInvariant()).Distinct().Chunk(400))
        {
            using var cmd = c.CreateCommand();
            var names = chunk.Select((p, i) => { cmd.Parameters.AddWithValue($"$p{i}", p); return $"$p{i}"; }).ToList();
            cmd.CommandText = $"SELECT path, doc_id FROM ext_files WHERE path IN ({string.Join(",", names)})";
            using var r = cmd.ExecuteReader();
            while (r.Read()) result[r.GetString(0)] = r.GetInt64(1);
        }
        return result;
    }

    /// <summary>يخلي كتب مجلد DocuWare تنقرا من جديد بالتحديث الجاي (مثلاً بعد تغيير وارد/صادر).</summary>
    public void ResetExternal(string root)
    {
        using var c = Open();
        Exec(c, "UPDATE documents SET ext_mtime=0 WHERE ext_key LIKE $p", null, ("$p", root.TrimEnd('\\') + "\\%"));
    }

    public int ExternalCount()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM documents WHERE source='docuware' AND deleted=0";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    // ---------------------------------------------------------------- الملفات اللي انفحصت قبل (حتى ما نعيد العد)
    /// <summary>كل الملفات المحفوظة بذاكرة البصمات تحت هذا المجلد.</summary>
    public List<(string Path, long Size, long MTime, string Hash)> CachedUnder(string folder)
    {
        var prefix = folder.TrimEnd('\\').ToLowerInvariant() + "\\";
        var list = new List<(string, long, long, string)>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT path, size, mtime, hash FROM hash_cache WHERE path >= $a AND path < $b";
        cmd.Parameters.AddWithValue("$a", prefix);
        cmd.Parameters.AddWithValue("$b", prefix + "\uffff");
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetString(3)));
        return list;
    }

    /// <summary>وثائق مؤرشفة قبل ميزة البصمات (حتى نحسب بصماتها مرة وحدة).</summary>
    public List<(long Id, string Cabinet, string FilePath)> DocsWithoutHashes()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id, cabinet, file_path FROM documents
            WHERE deleted=0 AND file_path<>'' AND id NOT IN (SELECT doc_id FROM file_hashes WHERE doc_id IS NOT NULL)
            """;
        var list = new List<(long, string, string)>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((r.GetInt64(0), r.GetString(1), r.GetString(2)));
        return list;
    }

    /// <summary>نسخة متطابقة من قاعدة البيانات (آمنة أثناء العمل).</summary>
    public void BackupTo(string destFile)
    {
        using var src = Open();
        using var dst = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destFile, Pooling = false }.ToString());
        dst.Open();
        src.BackupDatabase(dst);
    }
}
