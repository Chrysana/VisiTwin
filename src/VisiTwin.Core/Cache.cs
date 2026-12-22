using System.Buffers.Binary;
using Microsoft.Data.Sqlite;

namespace VisiTwin.Core;

/// <summary>Remembers what was read from each file, so a second scan only opens files that are new or changed.</summary>
public sealed class Cache : IDisposable
{
    // Raise when Signature or Decoder change what they produce
    const int Version = 2;
    readonly SqliteConnection _db;
    readonly Lock _lock = new();

    /// <summary>The settings are next to it. VISITWIN_DATA can name another folder for both.</summary>
    public static string DefaultPath => System.IO.Path.Combine(Environment.GetEnvironmentVariable("VISITWIN_DATA") is { Length: > 0 } d ? d
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VisiTwin"), "cache.db");

    public Cache(string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Run("PRAGMA journal_mode=WAL"); Run("PRAGMA synchronous=NORMAL");
        Run("CREATE TABLE IF NOT EXISTS not_duplicates(a BLOB, b BLOB, PRIMARY KEY(a,b)) WITHOUT ROWID");
        using var v = _db.CreateCommand(); v.CommandText = "PRAGMA user_version";
        if (Convert.ToInt32(v.ExecuteScalar()) != Version) { Run("DROP TABLE IF EXISTS images"); Run($"PRAGMA user_version={Version}"); }
        Run("CREATE TABLE IF NOT EXISTS images(path TEXT PRIMARY KEY, size INT, modified INT, width INT, height INT, format TEXT, frames INT, hash BLOB, grid BLOB)");
    }

    void Run(string sql) { using var c = _db.CreateCommand(); c.CommandText = sql; c.ExecuteNonQuery(); }

    static byte[] Bytes(UInt128 v) { var b = new byte[16]; BinaryPrimitives.WriteUInt128BigEndian(b, v); return b; }

    public ImageRecord? Find(string path, long size, long modifiedTicks, int root)
    {
        lock (_lock)
        {
            using var c = _db.CreateCommand();
            c.CommandText = "SELECT width,height,format,frames,hash,grid FROM images WHERE path=$p AND size=$s AND modified=$m";
            c.Parameters.AddWithValue("$p", path); c.Parameters.AddWithValue("$s", size); c.Parameters.AddWithValue("$m", modifiedTicks);
            using var r = c.ExecuteReader();
            return !r.Read() ? null : new ImageRecord
            {
                Path = path, FileSize = size, ModifiedTicks = modifiedTicks, Root = root, Width = r.GetInt32(0), Height = r.GetInt32(1), Format = r.GetString(2),
                Frames = r.GetInt32(3), ContentHash = BinaryPrimitives.ReadUInt128BigEndian(r.GetFieldValue<byte[]>(4)), Grid = r.GetFieldValue<byte[]>(5),
            };
        }
    }

    public void Store(IReadOnlyCollection<ImageRecord> records)
    {
        if (records.Count == 0) return;
        lock (_lock)
        {
            using var t = _db.BeginTransaction(); using var c = _db.CreateCommand();
            c.Transaction = t; c.CommandText = "INSERT OR REPLACE INTO images VALUES($p,$s,$m,$w,$h,$f,$n,$x,$g)";
            var ps = "psmwhfnxg".Select(n => c.Parameters.Add(new SqliteParameter { ParameterName = "$" + n })).ToArray();
            foreach (var r in records)
            {
                object[] v = [r.Path, r.FileSize, r.ModifiedTicks, r.Width, r.Height, r.Format, r.Frames, Bytes(r.ContentHash), r.Grid];
                for (int i = 0; i < v.Length; i++) ps[i].Value = v[i];
                c.ExecuteNonQuery();
            }
            t.Commit();
        }
    }

    public List<(UInt128, UInt128)> NotDuplicates()
    {
        lock (_lock)
        {
            using var c = _db.CreateCommand(); c.CommandText = "SELECT a,b FROM not_duplicates"; using var r = c.ExecuteReader();
            var l = new List<(UInt128, UInt128)>();
            while (r.Read()) l.Add((BinaryPrimitives.ReadUInt128BigEndian(r.GetFieldValue<byte[]>(0)), BinaryPrimitives.ReadUInt128BigEndian(r.GetFieldValue<byte[]>(1))));
            return l;
        }
    }

    public void AddNotDuplicates(IEnumerable<(UInt128, UInt128)> pairs)
    {
        lock (_lock)
        {
            using var t = _db.BeginTransaction(); using var c = _db.CreateCommand(); c.Transaction = t;
            c.CommandText = "INSERT OR IGNORE INTO not_duplicates VALUES($a,$b)";
            foreach (var (a, b) in pairs) { c.Parameters.Clear(); c.Parameters.AddWithValue("$a", Bytes(a)); c.Parameters.AddWithValue("$b", Bytes(b)); c.ExecuteNonQuery(); }
            t.Commit();
        }
    }

    public void ClearNotDuplicates() { lock (_lock) Run("DELETE FROM not_duplicates"); }

    public void Dispose() => _db.Dispose();
}
