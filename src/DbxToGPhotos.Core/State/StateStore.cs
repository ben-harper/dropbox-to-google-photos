using Microsoft.Data.Sqlite;

namespace DbxToGPhotos.Core.State;

public enum MigratedState { Verified, Processing, Unverifiable }

public sealed record MigratedRecord(
    string ContentHash,
    string DropboxPath,
    string MediaItemId,
    string AlbumTitle,
    MigratedState State,
    bool DeletedFromDropbox);

public sealed record AlbumRecord(string Title, string AlbumId, long ItemCount);

public sealed record JobRecord(long Id, DateTime CreatedUtc, string Status, string SelectionJson, string OptionsJson);

/// <summary>Local SQLite database: which files were migrated, album ids, and resumable jobs.</summary>
public sealed class StateStore : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly object _gate = new();

    public StateStore(string dbPath)
    {
        _conn = new SqliteConnection($"Data Source={dbPath}");
        _conn.Open();
        Exec("PRAGMA journal_mode=WAL;");
        Exec("""
            CREATE TABLE IF NOT EXISTS migrated (
                id            INTEGER PRIMARY KEY AUTOINCREMENT,
                content_hash  TEXT NOT NULL,
                dropbox_path  TEXT NOT NULL,
                media_item_id TEXT NOT NULL,
                album_title   TEXT NOT NULL,
                state         TEXT NOT NULL,
                deleted       INTEGER NOT NULL DEFAULT 0,
                migrated_utc  TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_migrated_hash ON migrated(content_hash);
            CREATE INDEX IF NOT EXISTS ix_migrated_path ON migrated(dropbox_path);
            CREATE TABLE IF NOT EXISTS albums (
                title      TEXT PRIMARY KEY,
                album_id   TEXT NOT NULL,
                item_count INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS jobs (
                id             INTEGER PRIMARY KEY AUTOINCREMENT,
                created_utc    TEXT NOT NULL,
                status         TEXT NOT NULL,
                selection_json TEXT NOT NULL,
                options_json   TEXT NOT NULL
            );
            """);
    }

    // ---- migrated files ----

    public IReadOnlyList<MigratedRecord> FindByHash(string contentHash) => Query(
        "SELECT content_hash, dropbox_path, media_item_id, album_title, state, deleted FROM migrated WHERE content_hash=$h",
        cmd => cmd.Parameters.AddWithValue("$h", contentHash), ReadMigrated);

    public void RecordMigrated(MigratedRecord r)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO migrated (content_hash, dropbox_path, media_item_id, album_title, state, deleted, migrated_utc)
                VALUES ($h, $p, $m, $a, $s, $d, $t)
                """;
            cmd.Parameters.AddWithValue("$h", r.ContentHash);
            cmd.Parameters.AddWithValue("$p", r.DropboxPath);
            cmd.Parameters.AddWithValue("$m", r.MediaItemId);
            cmd.Parameters.AddWithValue("$a", r.AlbumTitle);
            cmd.Parameters.AddWithValue("$s", r.State.ToString());
            cmd.Parameters.AddWithValue("$d", r.DeletedFromDropbox ? 1 : 0);
            cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void MarkDeleted(string dropboxPath) =>
        Exec("UPDATE migrated SET deleted=1 WHERE dropbox_path=$p", ("$p", dropboxPath));

    public void MarkVerified(string mediaItemId) =>
        UpdateState(mediaItemId, MigratedState.Verified);

    public void UpdateState(string mediaItemId, MigratedState state) =>
        Exec("UPDATE migrated SET state=$s WHERE media_item_id=$m", ("$s", state.ToString()), ("$m", mediaItemId));

    public void DeleteByMediaItemId(string mediaItemId) =>
        Exec("DELETE FROM migrated WHERE media_item_id=$m", ("$m", mediaItemId));

    public HashSet<string> GetAllMigratedHashes() =>
        Query("SELECT DISTINCT content_hash FROM migrated", _ => { }, r => r.GetString(0))
            .ToHashSet(StringComparer.Ordinal);

    public int MigratedCount() => Query("SELECT COUNT(*) FROM migrated", _ => { }, r => r.GetInt32(0)).FirstOrDefault();

    // ---- albums ----

    public AlbumRecord? GetAlbum(string title) => Query(
        "SELECT title, album_id, item_count FROM albums WHERE title=$t",
        cmd => cmd.Parameters.AddWithValue("$t", title),
        r => new AlbumRecord(r.GetString(0), r.GetString(1), r.GetInt64(2))).FirstOrDefault();

    public void SaveAlbum(AlbumRecord a) => Exec(
        "INSERT INTO albums(title, album_id, item_count) VALUES($t,$i,$c) ON CONFLICT(title) DO UPDATE SET album_id=$i, item_count=$c",
        ("$t", a.Title), ("$i", a.AlbumId), ("$c", a.ItemCount));

    public void AddToAlbumCount(string title, int n) =>
        Exec("UPDATE albums SET item_count = item_count + $n WHERE title=$t", ("$n", n), ("$t", title));

    // ---- jobs (resume support) ----

    public long CreateJob(string selectionJson, string optionsJson)
    {
        lock (_gate)
        {
            Exec("UPDATE jobs SET status='Superseded' WHERE status IN ('Running','Paused')");
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT INTO jobs(created_utc, status, selection_json, options_json) VALUES($t,'Running',$s,$o); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("$s", selectionJson);
            cmd.Parameters.AddWithValue("$o", optionsJson);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public void SetJobStatus(long id, string status) =>
        Exec("UPDATE jobs SET status=$s WHERE id=$i", ("$s", status), ("$i", id));

    public void DismissUnfinishedJobs() =>
        Exec("UPDATE jobs SET status='Dismissed' WHERE status IN ('Running','Paused')");

    /// <summary>The most recent job that was interrupted (crash, cancel, quota, sign-in expiry), if any.</summary>
    public JobRecord? GetUnfinishedJob() => Query(
        "SELECT id, created_utc, status, selection_json, options_json FROM jobs WHERE status IN ('Running','Paused') ORDER BY id DESC LIMIT 1",
        _ => { },
        r => new JobRecord(r.GetInt64(0), DateTime.Parse(r.GetString(1)).ToUniversalTime(), r.GetString(2), r.GetString(3), r.GetString(4)))
        .FirstOrDefault();

    // ---- helpers ----

    private static MigratedRecord ReadMigrated(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
        Enum.TryParse<MigratedState>(r.GetString(4), out var s) ? s : MigratedState.Verified,
        r.GetInt32(5) != 0);

    private void Exec(string sql, params (string Name, object Value)[] args)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
            cmd.ExecuteNonQuery();
        }
    }

    private List<T> Query<T>(string sql, Action<SqliteCommand> bind, Func<SqliteDataReader, T> read)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = sql;
            bind(cmd);
            using var reader = cmd.ExecuteReader();
            var list = new List<T>();
            while (reader.Read()) list.Add(read(reader));
            return list;
        }
    }

    public void Dispose() => _conn.Dispose();
}
