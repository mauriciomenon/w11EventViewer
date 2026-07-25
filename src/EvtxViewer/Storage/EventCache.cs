using System.Globalization;
using System.IO;
using System.Text;
using EvtxViewer.Models;
using Microsoft.Data.Sqlite;

namespace EvtxViewer.Storage;

/// <summary>
/// Cache persistente de eventos em SQLite. Substitui o buffer em RAM:
/// eventos sao gravados em disco (transacionado, em batches), e lidos por
/// pagina. Permite manter 500k+ eventos sem estourar memoria e reusar entre
/// sessoes. Thread-safe por uso de um lock por conexao (nao compartilhar a
/// mesma conexao entre threads).
/// </summary>
public sealed class EventCache : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly object _lock = new();

    /// <param name="path">Caminho do arquivo .sqlite. Cria se nao existir.</param>
    public EventCache(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _conn = new SqliteConnection($"Data Source={path}");
        _conn.Open();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            CREATE TABLE IF NOT EXISTS events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                load_key TEXT NOT NULL,
                record_id INTEGER,
                time_created TEXT NOT NULL,
                event_id INTEGER NOT NULL,
                qualifiers INTEGER,
                level INTEGER,
                level_name TEXT,
                provider TEXT,
                log_name TEXT,
                machine TEXT,
                user_name TEXT,
                message TEXT,
                xml TEXT
            );
            CREATE INDEX IF NOT EXISTS idx_load ON events(load_key);
            CREATE INDEX IF NOT EXISTS idx_load_event ON events(load_key, event_id);
            CREATE INDEX IF NOT EXISTS idx_load_time ON events(load_key, time_created);
            CREATE INDEX IF NOT EXISTS idx_load_id ON events(load_key, id);
            CREATE TABLE IF NOT EXISTS meta (
                key TEXT PRIMARY KEY,
                value TEXT
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public void SetMeta(string key, string value)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT INTO meta(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    public string? GetMeta(string key)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM meta WHERE key=$k";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    /// <summary>Remove eventos de uma carga anterior com a mesma chave.</summary>
    public void ClearLoad(string loadKey)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM events WHERE load_key=$k";
            cmd.Parameters.AddWithValue("$k", loadKey);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Insere um lote de eventos com multi-row VALUES (1 comando para N linhas).</summary>
    public void InsertBatch(string loadKey, IEnumerable<EventRecord> events)
    {
        // Monta SQL com N placeholders VALUES (...),(...),(...) e vincula parametros por indice.
        // Em media 3-5x mais rapido que INSERT por ExecuteNonQuery (menos round-trips e parsing).
        var list = events as IList<EventRecord> ?? events.ToList();
        if (list.Count == 0) return;

        lock (_lock)
        {
            using var tx = _conn.BeginTransaction();
            const int cols = 13;
            var sql = new StringBuilder(64 + list.Count * (cols * 4 + 20));
            sql.Append("INSERT INTO events (load_key, record_id, time_created, event_id, qualifiers, level, level_name, provider, log_name, machine, user_name, message, xml) VALUES ");
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) sql.Append(',');
                sql.Append("($lk,");
                for (int c = 1; c < cols; c++)
                {
                    sql.Append('$').Append('p').Append(i * (cols - 1) + c - 1);
                    if (c < cols - 1) sql.Append(',');
                }
                sql.Append(')');
            }

            using var cmd = _conn.CreateCommand();
            cmd.CommandText = sql.ToString();
            cmd.Parameters.AddWithValue("$lk", loadKey);

            int pi = 0;
            foreach (var e in list)
            {
                cmd.Parameters.AddWithValue("$p" + pi++, e.RecordId == 0 ? DBNull.Value : (object)e.RecordId);
                cmd.Parameters.AddWithValue("$p" + pi++, e.TimeCreated.ToString("O", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$p" + pi++, e.EventId);
                cmd.Parameters.AddWithValue("$p" + pi++, e.Qualifiers.HasValue ? e.Qualifiers.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("$p" + pi++, e.Level);
                cmd.Parameters.AddWithValue("$p" + pi++, e.LevelDisplayName ?? "");
                cmd.Parameters.AddWithValue("$p" + pi++, e.ProviderName ?? "");
                cmd.Parameters.AddWithValue("$p" + pi++, e.LogName ?? "");
                cmd.Parameters.AddWithValue("$p" + pi++, e.MachineName ?? "");
                cmd.Parameters.AddWithValue("$p" + pi++, e.UserName ?? "");
                cmd.Parameters.AddWithValue("$p" + pi++, e.Message ?? "");
                cmd.Parameters.AddWithValue("$p" + pi++, e.Xml ?? "");
            }
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
    }

    /// <summary>Le uma pagina (offset/limit) de eventos. Prefira PageAfter (keyset).</summary>
    public List<EventRecord> Page(string loadKey, int offset, int limit)
    {
        var result = new List<EventRecord>(limit);
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT record_id, time_created, event_id, qualifiers, level, level_name,
                       provider, log_name, machine, user_name, message, xml
                FROM events WHERE load_key=$k
                ORDER BY id ASC LIMIT $lim OFFSET $off
                """;
            cmd.Parameters.AddWithValue("$k", loadKey);
            cmd.Parameters.AddWithValue("$lim", limit);
            cmd.Parameters.AddWithValue("$off", offset);
            using var r = cmd.ExecuteReader();
            result = ReadRecords(r, limit);
        }
        return result;
    }

    /// <summary>
    /// Keyset pagination: le eventos com id &gt; lastId. Custo O(1) por pagina
    /// (usa idx_load_id), ao contrario de OFFSET que e O(n) em paginas profundas.
    /// Retorna os registros E o id do ultimo lido (para a proxima chamada).
    /// </summary>
    public (List<EventRecord> records, long lastId) PageAfter(string loadKey, long lastId, int limit)
    {
        var result = new List<EventRecord>(limit);
        long newLast = lastId;
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, record_id, time_created, event_id, qualifiers, level, level_name,
                       provider, log_name, machine, user_name, message, xml
                FROM events WHERE load_key=$k AND id>$lid
                ORDER BY id ASC LIMIT $lim
                """;
            cmd.Parameters.AddWithValue("$k", loadKey);
            cmd.Parameters.AddWithValue("$lid", lastId);
            cmd.Parameters.AddWithValue("$lim", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                newLast = r.GetInt64(0);
                result.Add(new EventRecord
                {
                    RecordId = r.IsDBNull(1) ? 0 : r.GetInt64(1),
                    TimeCreated = DateTime.Parse(r.GetString(2), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind),
                    EventId = r.GetInt32(3),
                    Qualifiers = r.IsDBNull(4) ? null : r.GetInt32(4),
                    Level = (byte)(r.IsDBNull(5) ? 0 : r.GetInt64(5)),
                    LevelDisplayName = r.IsDBNull(6) ? "" : r.GetString(6),
                    ProviderName = r.IsDBNull(7) ? "" : r.GetString(7),
                    LogName = r.IsDBNull(8) ? "" : r.GetString(8),
                    MachineName = r.IsDBNull(9) ? "" : r.GetString(9),
                    UserName = r.IsDBNull(10) ? "" : r.GetString(10),
                    Message = r.IsDBNull(11) ? null : r.GetString(11),
                    Xml = r.IsDBNull(12) ? "" : r.GetString(12)
                });
            }
        }
        return (result, newLast);
    }

    private static List<EventRecord> ReadRecords(SqliteDataReader r, int limit)
    {
        var result = new List<EventRecord>(limit);
        while (r.Read())
        {
            result.Add(new EventRecord
            {
                RecordId = r.IsDBNull(0) ? 0 : r.GetInt64(0),
                TimeCreated = DateTime.Parse(r.GetString(1), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind),
                EventId = r.GetInt32(2),
                Qualifiers = r.IsDBNull(3) ? null : r.GetInt32(3),
                Level = (byte)(r.IsDBNull(4) ? 0 : r.GetInt64(4)),
                LevelDisplayName = r.IsDBNull(5) ? "" : r.GetString(5),
                ProviderName = r.IsDBNull(6) ? "" : r.GetString(6),
                LogName = r.IsDBNull(7) ? "" : r.GetString(7),
                MachineName = r.IsDBNull(8) ? "" : r.GetString(8),
                UserName = r.IsDBNull(9) ? "" : r.GetString(9),
                Message = r.IsDBNull(10) ? null : r.GetString(10),
                Xml = r.IsDBNull(11) ? "" : r.GetString(11)
            });
        }
        return result;
    }

    /// <summary>Total de eventos de uma carga.</summary>
    public int Count(string loadKey)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM events WHERE load_key=$k";
            cmd.Parameters.AddWithValue("$k", loadKey);
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public void Dispose()
    {
        lock (_lock) _conn.Dispose();
    }
}
