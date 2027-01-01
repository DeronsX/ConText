using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace ConText.Core;

public sealed class Store : IDisposable
{
    readonly SqliteConnection db;
    public string BackupDir { get; set; }
    public int Keep { get; set; } = 12;
    static SqliteConnection Open(string path, bool readOnly = false)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate }.ToString());
        c.Open();
        return c;
    }
    static SqliteCommand Sql(SqliteConnection conn, string text, SqliteTransaction? tx = null)
    {
        var c = conn.CreateCommand(); c.CommandText = text; c.Transaction = tx; return c;
    }
    static void CheckDb(SqliteConnection conn)
    {
        using var c = Sql(conn, "PRAGMA quick_check");
        if ((string?)c.ExecuteScalar() != "ok") throw new InvalidDataException("Ошибка целостности базы.");
    }
    public Store(string path, string backups)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        BackupDir = backups;
        bool existing = File.Exists(path) && new FileInfo(path).Length > 0;
        db = Open(path);
        try
        {
            CheckDb(db);
            using var version = Sql(db, "PRAGMA user_version");
            var n = (long)version.ExecuteScalar()!;
            if (n > 2) throw new InvalidDataException("База создана в более новой версии.");
            if (n == 1)
            {
                // Validate and back up the old profile before advancing the
                // schema marker. The flat entry rows need no destructive rewrite.
                Read(db);
                Directory.CreateDirectory(BackupDir);
                string dest = Path.Combine(BackupDir, "ConText-pre-1.4-" + Guid.NewGuid().ToString("N") + ".db");
                using (var copy = Open(dest + ".partial")) { db.BackupDatabase(copy); CheckDb(copy); }
                File.Move(dest + ".partial", dest);
                using var tx = db.BeginTransaction();
                using var change = Sql(db, "PRAGMA user_version=2;",tx);
                change.ExecuteNonQuery(); tx.Commit();
            }
            if (n == 0)
            {
                if (existing) Backup();
                using var tx = db.BeginTransaction();
                using var migration = Sql(db, "CREATE TABLE entries(id TEXT PRIMARY KEY, data TEXT NOT NULL); CREATE TABLE meta(header TEXT); PRAGMA user_version=2;", tx);
                migration.ExecuteNonQuery(); tx.Commit();
            }
        }
        catch { db.Dispose(); throw; }
    }
    public Library Load() => Read(db);
    static Library Read(SqliteConnection source)
    {
        using var h = Sql(source, "SELECT header FROM meta LIMIT 1");
        var lib = new Library { Header = h.ExecuteScalar() as string };
        using var c = Sql(source, "SELECT data FROM entries ORDER BY rowid");
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            var e = JsonSerializer.Deserialize<Entry>(r.GetString(0))!;
            // Repair the display/expansion view of older aText imports without modifying their source JSON.
            if (e is { Source: not null, BodyEdited: false, Folder: false, Text: "", Html.Length: > 0 })
                e = e with { Text = AText.Body(e.Text, e.Html) };
            lib.Items.Add(ArchiveFields.Adapt(e));
        }
        return lib.Check();
    }
    public void UpdateUsage(IEnumerable<Entry> changed)
    {
        using var tx = db.BeginTransaction();
        using var c = Sql(db, "UPDATE entries SET data=$body WHERE id=$key", tx);
        var body = c.Parameters.Add("$body", SqliteType.Text);
        var key = c.Parameters.Add("$key", SqliteType.Text);
        foreach (var e in changed)
        {
            body.Value = JsonSerializer.Serialize(e);
            key.Value = e.Id.ToString();
            c.ExecuteNonQuery();
        }
        tx.Commit();
    }
    public void Save(Library next, Library? previous = null)
    {
        var ids=next.ValidateIndex();
        Persist(next,previous,ids,previous?.Items.ToDictionary(i=>i.Id));
    }
    public void SaveChanges(Catalog next,Catalog previous) =>
        Persist(next.Library,previous.Library,next.ById,previous.ById);
    void Persist(Library next,Library? previous,Dictionary<Guid,Entry> ids, Dictionary<Guid,Entry>? old)
    {
        using var tx = db.BeginTransaction();
        if (previous==null || next.Header!=previous.Header)
        {
            using var clear = Sql(db, "DELETE FROM meta; INSERT INTO meta VALUES($h);" + (previous == null ? "DELETE FROM entries" : ""), tx);
            clear.Parameters.AddWithValue("$h", (object?)next.Header ?? DBNull.Value); clear.ExecuteNonQuery();
        }
        using var put = Sql(db, "INSERT INTO entries VALUES($id,$data) ON CONFLICT(id) DO UPDATE SET data=excluded.data", tx);
        var id = put.Parameters.Add("$id", SqliteType.Text); var body = put.Parameters.Add("$data", SqliteType.Text);
        foreach (var e in next.Items)
        {
            if (old!=null && ReferenceEquals(old.GetValueOrDefault(e.Id),e)) continue;
            id.Value = e.Id.ToString(); body.Value = JsonSerializer.Serialize(e); put.ExecuteNonQuery();
        }
        using var del = Sql(db, "DELETE FROM entries WHERE id=$id", tx);
        var key = del.Parameters.Add("$id", SqliteType.Text);
        if (old!=null) foreach (var gone in old.Keys)
            if (!ids.ContainsKey(gone)) { key.Value=gone.ToString(); del.ExecuteNonQuery(); }
        tx.Commit();
    }
    public string[] History() => Directory.Exists(BackupDir) ? Directory.GetFiles(BackupDir, "ConText-*.db").OrderByDescending(File.GetLastWriteTimeUtc).ToArray() : [];
    public string Backup()
    {
        Directory.CreateDirectory(BackupDir);
        var path = Path.Combine(BackupDir, $"ConText-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.db");
        using (var copy = Open(path + ".partial")) { db.BackupDatabase(copy); CheckDb(copy); }
        File.Move(path + ".partial", path);
        foreach (var p in History().Where(f => !Path.GetFileName(f).StartsWith("ConText-pre-",StringComparison.Ordinal)).Skip(Math.Clamp(Keep, 1, 500)))
            if (System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p), @"^ConText-\d{8}-\d{6}-\d{7}\.db$")) File.Delete(p);
        return path;
    }
    public Library Restore(string path)
    {
        Library data;
        using (var source = Open(path, true))
        {
            CheckDb(source);
            using var v = Sql(source, "PRAGMA user_version");
            if ((long)v.ExecuteScalar()! is not (1 or 2)) throw new InvalidDataException("Неверная версия копии.");
            data = Read(source);
        }
        Backup(); Save(data);
        return data;
    }
    public void Dispose() => db.Dispose();
}
public static class Atomic
{
    public static void Write(string path, byte[] data)
    {
        var temp = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            using (var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { stream.Write(data); stream.Flush(true); }
            File.Move(temp,path,true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    static readonly JsonSerializerOptions Settings = new() { WriteIndented=true };
    public static void Json<T>(string path, T data) => Write(path, JsonSerializer.SerializeToUtf8Bytes(data, Settings));
}
