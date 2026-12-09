using Microsoft.Data.Sqlite;

namespace BooksMetadataBaker.Services.Settings;

/// <summary>
/// Key/value settings saved from the settings page, kept in a SQLite
/// database (&lt;CONFIG_DIR&gt;/settings.db). The schema is created on first use.
/// Keys use configuration syntax ("PdfLibrary:GoogleBooks:ApiKey") so the
/// store can be layered into IConfiguration by <see cref="SettingsConfigurationSource"/>.
/// </summary>
public sealed class SettingsStore
{
    public const string DatabaseFileName = "settings.db";

    private readonly string connectionString;
    private readonly object writeLock = new();

    public SettingsStore(string databasePath)
    {
        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        // No pooling: the file is never held open between operations, so the
        // config volume can be backed up (and test folders deleted) any time.
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();
        EnsureSchema();
    }

    public string DatabasePath { get; }

    /// <summary>Raised after any change was saved.</summary>
    public event Action? Changed;

    public static SettingsStore InConfigDir(string configDir) =>
        new(Path.Combine(configDir, DatabaseFileName));

    public IReadOnlyDictionary<string, string> GetAll()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT key, value FROM settings";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result[reader.GetString(0)] = reader.GetString(1);
        return result;
    }

    public string? Get(string key)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $key";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>
    /// Saves several changes in one transaction. A null or empty value removes
    /// the key (the setting falls back to environment variables/appsettings).
    /// </summary>
    public void SetMany(IEnumerable<KeyValuePair<string, string?>> changes)
    {
        var any = false;
        lock (writeLock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            foreach (var (key, value) in changes)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                if (string.IsNullOrEmpty(value))
                {
                    cmd.CommandText = "DELETE FROM settings WHERE key = $key";
                }
                else
                {
                    cmd.CommandText = """
                        INSERT INTO settings (key, value, updated_utc) VALUES ($key, $value, $now)
                        ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_utc = excluded.updated_utc
                        """;
                    cmd.Parameters.AddWithValue("$value", value);
                    cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("o"));
                }
                cmd.Parameters.AddWithValue("$key", key);
                cmd.ExecuteNonQuery();
                any = true;
            }
            tx.Commit();
        }
        if (any)
            Changed?.Invoke();
    }

    public void Set(string key, string? value) => SetMany([new KeyValuePair<string, string?>(key, value)]);

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(connectionString);
        conn.Open();
        return conn;
    }

    private void EnsureSchema()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS settings (
                key         TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                value       TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }
}
