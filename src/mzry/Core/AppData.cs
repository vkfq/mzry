using Microsoft.Data.Sqlite;
using System.IO;

namespace Mzry.Core;

/// <summary>
/// Paths and the small SQLite store for persistent app state (settings + filter-list cache metadata).
/// Browsing history is deliberately NOT stored here: it lives only in memory (see SessionHistory).
/// </summary>
public static class AppData
{
    public static string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mzry");
    public static string ProfileDir => Path.Combine(Root, "profile");
    public static string FiltersDir => Path.Combine(Root, "filters");
    public static string DbPath => Path.Combine(Root, "mzry.db");

    private static SqliteConnection? _db;
    private static readonly object Gate = new();

    public static void Init()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(FiltersDir);
        _db = new SqliteConnection($"Data Source={DbPath}");
        _db.Open();
        Exec("PRAGMA journal_mode=WAL;");
        Exec("CREATE TABLE IF NOT EXISTS settings (k TEXT PRIMARY KEY, v TEXT NOT NULL);");
        Exec("CREATE TABLE IF NOT EXISTS filter_lists (name TEXT PRIMARY KEY, url TEXT, etag TEXT, last_modified TEXT, fetched_utc TEXT, rules INTEGER);");
        // Defensive: older/dev builds must never leave a history table behind.
        Exec("DROP TABLE IF EXISTS history;");
    }

    private static void Exec(string sql)
    {
        lock (Gate)
        {
            using var c = _db!.CreateCommand();
            c.CommandText = sql;
            c.ExecuteNonQuery();
        }
    }

    public static string? Get(string key)
    {
        lock (Gate)
        {
            using var c = _db!.CreateCommand();
            c.CommandText = "SELECT v FROM settings WHERE k=$k";
            c.Parameters.AddWithValue("$k", key);
            return c.ExecuteScalar() as string;
        }
    }

    public static void Set(string key, string value)
    {
        lock (Gate)
        {
            using var c = _db!.CreateCommand();
            c.CommandText = "INSERT INTO settings(k,v) VALUES($k,$v) ON CONFLICT(k) DO UPDATE SET v=excluded.v";
            c.Parameters.AddWithValue("$k", key);
            c.Parameters.AddWithValue("$v", value);
            c.ExecuteNonQuery();
        }
    }

    public static (string? etag, string? lastModified) GetFilterMeta(string name)
    {
        lock (Gate)
        {
            using var c = _db!.CreateCommand();
            c.CommandText = "SELECT etag, last_modified FROM filter_lists WHERE name=$n";
            c.Parameters.AddWithValue("$n", name);
            using var r = c.ExecuteReader();
            return r.Read() ? (r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1)) : (null, null);
        }
    }

    public static void SetFilterMeta(string name, string url, string? etag, string? lastModified, int rules)
    {
        lock (Gate)
        {
            using var c = _db!.CreateCommand();
            c.CommandText = @"INSERT INTO filter_lists(name,url,etag,last_modified,fetched_utc,rules) VALUES($n,$u,$e,$l,$f,$r)
                ON CONFLICT(name) DO UPDATE SET url=excluded.url, etag=excluded.etag, last_modified=excluded.last_modified, fetched_utc=excluded.fetched_utc, rules=excluded.rules";
            c.Parameters.AddWithValue("$n", name);
            c.Parameters.AddWithValue("$u", url);
            c.Parameters.AddWithValue("$e", (object?)etag ?? DBNull.Value);
            c.Parameters.AddWithValue("$l", (object?)lastModified ?? DBNull.Value);
            c.Parameters.AddWithValue("$f", DateTime.UtcNow.ToString("o"));
            c.Parameters.AddWithValue("$r", rules);
            c.ExecuteNonQuery();
        }
    }

    public static void Close()
    {
        lock (Gate)
        {
            _db?.Close();
            _db?.Dispose();
            _db = null;
            SqliteConnection.ClearAllPools();
        }
    }
}

public static class Settings
{
    public static string Language
    {
        get => AppData.Get("language") ?? Loc.PtBr;
        set => AppData.Set("language", value);
    }

    // ---- start-page clock (customizable) ----
    public static event Action? ClockChanged;
    private static string Str(string k, string d) => AppData.Get(k) ?? d;
    private static void Put(string k, string v) { AppData.Set(k, v); ClockChanged?.Invoke(); }
    public static int ClockFont { get => int.TryParse(Str("clock.font", "0"), out var v) ? v : 0; set => Put("clock.font", value.ToString()); }
    public static int ClockColor { get => int.TryParse(Str("clock.color", "0"), out var v) ? v : 0; set => Put("clock.color", value.ToString()); }
    public static int ClockSize { get => int.TryParse(Str("clock.size", "1"), out var v) ? v : 1; set => Put("clock.size", value.ToString()); }
    public static bool Clock24h { get => Str("clock.24h", "1") == "1"; set => Put("clock.24h", value ? "1" : "0"); }
    public static bool ClockSeconds { get => Str("clock.sec", "0") == "1"; set => Put("clock.sec", value ? "1" : "0"); }
    /// <summary>Start-page background: 0 = aurora (animated), 1 = wallpaper image, 2 = none.</summary>
    public static int StartBackground { get => int.TryParse(Str("start.bg", "0"), out var v) ? v : 0; set => Put("start.bg", value.ToString()); }
    /// <summary>The user's wallpaper, copied into mzry's own folder (so moving/deleting the original doesn't break it).</summary>
    public static string? Wallpaper { get => AppData.Get("start.wall"); set => Put("start.wall", value ?? ""); }
    /// <summary>Frosted-glass card behind the clock (on by default).</summary>
    public static bool ClockCard { get => Str("clock.card", "1") == "1"; set => Put("clock.card", value ? "1" : "0"); }
    public static bool ClockDate { get => Str("clock.date", "1") == "1"; set => Put("clock.date", value ? "1" : "0"); }

    public static bool Sounds
    {
        get => AppData.Get("sounds") != "0";
        set => AppData.Set("sounds", value ? "1" : "0");
    }
}
