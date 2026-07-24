using System.Globalization;
using System.IO;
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
            """;
        cmd.ExecuteNonQuery();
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

    /// <summary>Insere uma pagina de eventos em transacao unica (rapido).</summary>
    public void InsertBatch(string loadKey, IEnumerable<EventRecord> events)
    {
        lock (_lock)
        {
            using var tx = _conn.BeginTransaction();
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO events (load_key, record_id, time_created, event_id, qualifiers,
                    level, level_name, provider, log_name, machine, user_name, message, xml)
                VALUES ($lk,$rid,$tc,$eid,$q,$lv,$lvn,$pr,$ln,$m,$u,$msg,$xml)
                """;
            var p = cmd.Parameters;
            p.AddWithValue("$lk", loadKey);
            p.Add("$rid", SqliteType.Integer); p.Add("$tc", SqliteType.Text);
            p.Add("$eid", SqliteType.Integer); p.Add("$q", SqliteType.Integer);
            p.Add("$lv", SqliteType.Integer); p.Add("$lvn", SqliteType.Text);
            p.Add("$pr", SqliteType.Text); p.Add("$ln", SqliteType.Text);
            p.Add("$m", SqliteType.Text); p.Add("$u", SqliteType.Text);
            p.Add("$msg", SqliteType.Text); p.Add("$xml", SqliteType.Text);

            foreach (var e in events)
            {
                p["$rid"].Value = e.RecordId == 0 ? DBNull.Value : e.RecordId;
                p["$tc"].Value = e.TimeCreated.ToString("O", CultureInfo.InvariantCulture);
                p["$eid"].Value = e.EventId;
                p["$q"].Value = e.Qualifiers.HasValue ? e.Qualifiers.Value : DBNull.Value;
                p["$lv"].Value = e.Level;
                p["$lvn"].Value = e.LevelDisplayName ?? "";
                p["$pr"].Value = e.ProviderName ?? "";
                p["$ln"].Value = e.LogName ?? "";
                p["$m"].Value = e.MachineName ?? "";
                p["$u"].Value = e.UserName ?? "";
                p["$msg"].Value = e.Message ?? "";
                p["$xml"].Value = e.Xml ?? "";
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>Le uma pagina (offset/limit) de eventos ordenados por tempo DESC.</summary>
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
