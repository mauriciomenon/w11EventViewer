using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using EvtxViewer.Core;
using EvtxViewer.Models;
using EvtxViewer.Services;
using Microsoft.Data.Sqlite;

namespace EvtxViewer.Storage;

/// <summary>
/// Identifica uma geracao imutavel de eventos no cache.
/// Geracoes em staging so se tornam cache-hit apos CompleteLoad.
/// </summary>
public sealed record CacheLoad(string LoadKey, string Generation, string SourceVersion);

public enum EventSortField
{
    CacheOrder,
    RecordId,
    TimeCreated,
    ProviderName,
    EventId,
    Level,
    LogName,
    MachineName,
    Message
}

public sealed record EventSort(
    EventSortField Field = EventSortField.CacheOrder,
    bool Descending = false);

public sealed record EventPageCursor(long Id, object? SortValue);

/// <summary>
/// Cache persistente de eventos. Escritas usam staging por geracao e swap atomico,
/// impedindo que cargas canceladas, antigas ou concorrentes contaminem um cache valido.
/// </summary>
public sealed class EventCache : IDisposable
{
    private const int SchemaVersion = 6;
    private const int RetainedLoads = 8;
    private static readonly TimeSpan ActiveLoadLease = TimeSpan.FromHours(6);
    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromMinutes(30);

    private readonly SqliteConnection _connection;
    private readonly string _connectionString;
    private readonly string _ownerId = Guid.NewGuid().ToString("N");
    private readonly Timer _maintenanceTimer;
    private readonly object _sync = new();
    private bool _disposed;

    public EventCache(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };
        _connectionString = connectionString.ToString();
        _connection = new SqliteConnection(_connectionString);
        _connection.Open();
        ConfigureConnection(_connection);
        InitializeSchema();
        _maintenanceTimer = new Timer(
            _ => RunScheduledMaintenance(),
            null,
            MaintenanceInterval,
            MaintenanceInterval);
    }

    private static void ConfigureConnection(SqliteConnection connection)
    {
        connection.CreateFunction<string?, string?, bool>(
            "contains_ordinal_nocase",
            (value, search) =>
                value?.Contains(search ?? string.Empty, StringComparison.OrdinalIgnoreCase) == true,
            isDeterministic: true);
        connection.CreateCollation(
            "ORDINAL_NOCASE",
            (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left, right));
    }

    private SqliteConnection OpenReadConnection()
    {
        var connectionString = new SqliteConnectionStringBuilder(_connectionString)
        {
            Mode = SqliteOpenMode.ReadOnly
        };
        var connection = new SqliteConnection(connectionString.ToString());
        connection.Open();
        ConfigureConnection(connection);
        return connection;
    }

    public void SetMeta(string key, string value)
    {
        lock (_sync)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO meta(key, value) VALUES($key, $value)
                ON CONFLICT(key) DO UPDATE SET value=excluded.value
                """;
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", value);
            command.ExecuteNonQuery();
        }
    }

    public string? GetMeta(string key)
    {
        lock (_sync)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT value FROM meta WHERE key=$key";
            command.Parameters.AddWithValue("$key", key);
            return command.ExecuteScalar() as string;
        }
    }

    public CacheLoad BeginLoad(string loadKey, string sourceVersion)
    {
        var load = new CacheLoad(loadKey, Guid.NewGuid().ToString("N"), sourceVersion);
        lock (_sync)
        {
            using var transaction = _connection.BeginTransaction();
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM events
                WHERE load_key=$loadKey
                  AND generation IN (
                      SELECT generation FROM active_loads WHERE load_key=$loadKey
                  );
                DELETE FROM active_loads WHERE load_key=$loadKey;
                INSERT INTO active_loads(
                    load_key, generation, source_version, started_utc,
                    owner_id, heartbeat_utc)
                VALUES(
                    $loadKey, $generation, $sourceVersion, $startedUtc,
                    $ownerId, $startedUtc);
                """;
            AddLoadParameters(command, load);
            command.Parameters.AddWithValue("$startedUtc", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$ownerId", _ownerId);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        return load;
    }

    public CacheLoad? TryGetCompletedLoad(string loadKey, string sourceVersion)
    {
        lock (_sync)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT generation, source_version
                FROM loads
                WHERE load_key=$loadKey AND source_version=$sourceVersion
                """;
            command.Parameters.AddWithValue("$loadKey", loadKey);
            command.Parameters.AddWithValue("$sourceVersion", sourceVersion);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new CacheLoad(loadKey, reader.GetString(0), reader.GetString(1))
                : null;
        }
    }

    public void InsertBatch(
        CacheLoad load,
        IEnumerable<EventRecord> events,
        CancellationToken cancellationToken = default)
    {
        var records = events as IList<EventRecord> ?? events.ToList();
        if (records.Count == 0)
            return;

        lock (_sync)
        {
            using var transaction = _connection.BeginTransaction();
            EnsureActive(load, transaction);

            using var command = CreateInsertCommand(transaction, load);
            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SetRecordParameters(command, record);
                command.ExecuteNonQuery();
            }
            using var heartbeat = _connection.CreateCommand();
            heartbeat.Transaction = transaction;
            heartbeat.CommandText = """
                UPDATE active_loads
                SET heartbeat_utc=$heartbeatUtc
                WHERE load_key=$loadKey
                  AND generation=$generation
                  AND owner_id=$ownerId
                """;
            AddLoadParameters(heartbeat, load);
            heartbeat.Parameters.AddWithValue("$ownerId", _ownerId);
            heartbeat.Parameters.AddWithValue(
                "$heartbeatUtc",
                DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            heartbeat.ExecuteNonQuery();
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
        }
    }

    public void CompleteLoad(CacheLoad load)
    {
        lock (_sync)
        {
            using (var transaction = _connection.BeginTransaction())
            {
                EnsureActive(load, transaction);

                using var command = _connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO loads(
                        load_key, generation, source_version, completed_utc,
                        completed_order, event_count)
                    SELECT
                        $loadKey, $generation, $sourceVersion, $completedUtc,
                        COALESCE((SELECT MAX(completed_order) + 1 FROM loads), 1),
                        COUNT(*)
                    FROM events
                    WHERE load_key=$loadKey AND generation=$generation
                    ON CONFLICT(load_key) DO UPDATE SET
                        generation=excluded.generation,
                        source_version=excluded.source_version,
                        completed_utc=excluded.completed_utc,
                        completed_order=excluded.completed_order,
                        event_count=excluded.event_count;

                    DELETE FROM active_loads
                    WHERE load_key=$loadKey
                      AND generation=$generation
                      AND owner_id=$ownerId;
                    """;
                AddLoadParameters(command, load);
                command.Parameters.AddWithValue("$ownerId", _ownerId);
                command.Parameters.AddWithValue(
                    "$completedUtc",
                    DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                command.ExecuteNonQuery();
                transaction.Commit();
            }

            try
            {
                CleanupCompletedLoads(load);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Falha na manutencao do cache: " + ex);
            }
        }
    }

    public void AbortLoad(CacheLoad load)
    {
        lock (_sync)
        {
            using var transaction = _connection.BeginTransaction();
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM active_loads
                WHERE load_key=$loadKey
                  AND generation=$generation
                  AND owner_id=$ownerId;

                DELETE FROM events
                WHERE load_key=$loadKey
                  AND generation=$generation
                  AND NOT EXISTS (
                      SELECT 1 FROM loads
                      WHERE load_key=$loadKey AND generation=$generation
                  )
                  AND NOT EXISTS (
                      SELECT 1 FROM active_loads
                      WHERE load_key=$loadKey AND generation=$generation
                  );
                """;
            AddLoadParameters(command, load);
            command.Parameters.AddWithValue("$ownerId", _ownerId);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public int Count(
        CacheLoad load,
        EventQuerySpec? query = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = OpenReadConnection();
        using var transaction = connection.BeginTransaction(deferred: true);
        EnsureReadable(connection, load, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var where = EventCacheQuery.BuildWhere(command, load, query);
        command.CommandText = "SELECT COUNT(*) FROM events WHERE " + where;
        object? scalar;
        using (var queryCancellation = new QueryCancellation(connection, cancellationToken))
            scalar = TranslateCancellation(command.ExecuteScalar, cancellationToken);
        var result = Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return result;
    }

    public IReadOnlyList<string> GetDistinctMachineNames(
        CacheLoad load,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = OpenReadConnection();
        using var transaction = connection.BeginTransaction(deferred: true);
        EnsureCompleted(connection, load, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT DISTINCT TRIM(machine)
            FROM events
            WHERE load_key=$loadKey
              AND generation=$generation
              AND TRIM(machine) <> ''
            ORDER BY TRIM(machine) COLLATE ORDINAL_NOCASE
            """;
        AddLoadParameters(command, load);

        var machines = new List<string>();
        using (var queryCancellation = new QueryCancellation(connection, cancellationToken))
        using (var reader = TranslateCancellation(command.ExecuteReader, cancellationToken))
        {
            while (TranslateCancellation(reader.Read, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                machines.Add(reader.GetString(0));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return machines;
    }

    internal IReadOnlyList<EventAnalysisSignal> AggregateAnalysisSignals(
        CacheLoad load,
        EventQuerySpec? query = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = OpenReadConnection();
        using var transaction = connection.BeginTransaction(deferred: true);
        EnsureCompleted(connection, load, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var where = EventCacheQuery.BuildWhere(command, load, query);
        command.CommandText = $"""
            SELECT log_name,
                   provider,
                   event_id,
                   level,
                   CAST(strftime('%H', time_created) AS INTEGER) AS hour,
                   COUNT(*) AS quantity
            FROM events
            WHERE {where}
            GROUP BY log_name, provider, event_id, level, hour
            ORDER BY quantity DESC
            """;

        var result = new List<EventAnalysisSignal>();
        using (var queryCancellation = new QueryCancellation(connection, cancellationToken))
        using (var reader = TranslateCancellation(command.ExecuteReader, cancellationToken))
        {
            while (TranslateCancellation(reader.Read, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add(new EventAnalysisSignal(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    checked((byte)reader.GetInt64(3)),
                    reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
                    reader.GetInt32(5)));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return result;
    }

    internal int CountAnalysisTextMatches(
        CacheLoad load,
        EventQuerySpec query,
        string logName,
        string provider,
        IReadOnlyList<string> terms,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logName);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(terms);
        if (terms.Count == 0)
            throw new ArgumentException("At least one analysis term is required.", nameof(terms));

        cancellationToken.ThrowIfCancellationRequested();
        using var connection = OpenReadConnection();
        using var transaction = connection.BeginTransaction(deferred: true);
        EnsureCompleted(connection, load, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var where = EventCacheQuery.BuildWhere(command, load, query);
        command.Parameters.AddWithValue("$textualLog", logName);
        command.Parameters.AddWithValue("$textualProvider", provider);
        command.Parameters.AddWithValue("$textualTerms", JsonSerializer.Serialize(terms));
        command.CommandText = $"""
            SELECT COUNT(*)
            FROM events
            WHERE {where}
              AND log_name COLLATE ORDINAL_NOCASE=$textualLog
              AND provider COLLATE ORDINAL_NOCASE=$textualProvider
              AND EXISTS (
                  SELECT 1
                  FROM json_each($textualTerms) AS term
                  WHERE contains_ordinal_nocase(message, CAST(term.value AS TEXT))
                     OR contains_ordinal_nocase(xml, CAST(term.value AS TEXT))
              )
            """;

        object? scalar;
        using (var queryCancellation = new QueryCancellation(connection, cancellationToken))
            scalar = TranslateCancellation(command.ExecuteScalar, cancellationToken);
        var result = Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return result;
    }

    public (List<EventRecord> records, long lastId) PageAfter(
        CacheLoad load,
        long lastId,
        int limit,
        EventQuerySpec? query = null)
    {
        var (records, cursor) = PageAfter(
            load,
            lastId == 0 ? null : new EventPageCursor(lastId, lastId),
            limit,
            query,
            new EventSort());
        return (records, cursor?.Id ?? lastId);
    }

    public (List<EventRecord> records, EventPageCursor? cursor) PageAfter(
        CacheLoad load,
        EventPageCursor? cursor,
        int limit,
        EventQuerySpec? query = null,
        EventSort? sort = null,
        CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit));

        cancellationToken.ThrowIfCancellationRequested();
        using var connection = OpenReadConnection();
        using var transaction = connection.BeginTransaction(deferred: true);
        EnsureReadable(connection, load, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var where = EventCacheQuery.BuildWhere(command, load, query);
        var effectiveSort = sort ?? new EventSort();
        var sortExpression = GetSortExpression(effectiveSort.Field);
        var cursorCondition = BuildCursorCondition(
            command, effectiveSort, sortExpression, cursor);
        var direction = effectiveSort.Descending ? "DESC" : "ASC";
        command.CommandText = $"""
            SELECT id, record_id, time_created, event_id, qualifiers, level, level_name,
                   provider, provider_guid, log_name, machine, user_name, opcode, task,
                   opcode_name, task_name, message, xml, {sortExpression} AS sort_value
            FROM events
            WHERE {where}{cursorCondition}
            ORDER BY {sortExpression} {direction}, id
            LIMIT $limit
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var records = new List<EventRecord>(limit);
        EventPageCursor? nextCursor = cursor;
        using (var queryCancellation = new QueryCancellation(connection, cancellationToken))
        using (var reader = TranslateCancellation(command.ExecuteReader, cancellationToken))
        {
            while (TranslateCancellation(reader.Read, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                nextCursor = new EventPageCursor(
                    reader.GetInt64(0),
                    reader.IsDBNull(18) ? null : reader.GetValue(18));
                records.Add(ReadRecord(reader));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return (records, nextCursor);
    }

    public IEnumerable<EventRecord> Enumerate(
        CacheLoad load,
        EventQuerySpec? query = null,
        EventSort? sort = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = OpenReadConnection();
        using var transaction = connection.BeginTransaction(deferred: true);
        EnsureReadable(connection, load, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var where = EventCacheQuery.BuildWhere(command, load, query);
        var effectiveSort = sort ?? new EventSort();
        var sortExpression = GetSortExpression(effectiveSort.Field);
        var direction = effectiveSort.Descending ? "DESC" : "ASC";
        command.CommandText = $"""
            SELECT id, record_id, time_created, event_id, qualifiers, level, level_name,
                   provider, provider_guid, log_name, machine, user_name, opcode, task,
                   opcode_name, task_name, message, xml
            FROM events
            WHERE {where}
            ORDER BY {sortExpression} {direction}, id
            """;

        using (var queryCancellation = new QueryCancellation(connection, cancellationToken))
        using (var reader = TranslateCancellation(command.ExecuteReader, cancellationToken))
        {
            while (TranslateCancellation(reader.Read, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return ReadRecord(reader);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    public IReadOnlyList<(int EventId, int Count)> CountEventIds(
        CacheLoad load,
        EventQuerySpec? query = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = OpenReadConnection();
        using var transaction = connection.BeginTransaction(deferred: true);
        EnsureReadable(connection, load, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var where = EventCacheQuery.BuildWhere(command, load, query);
        command.CommandText = $"""
            SELECT event_id, COUNT(*) AS quantity
            FROM events
            WHERE {where}
            GROUP BY event_id
            ORDER BY quantity DESC, event_id
            """;

        var result = new List<(int EventId, int Count)>();
        using (var queryCancellation = new QueryCancellation(connection, cancellationToken))
        using (var reader = TranslateCancellation(command.ExecuteReader, cancellationToken))
        {
            while (TranslateCancellation(reader.Read, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add((reader.GetInt32(0), reader.GetInt32(1)));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return result;
    }

    public void Dispose()
    {
        _maintenanceTimer.Dispose();
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            _connection.Dispose();
        }
    }

    private void InitializeSchema()
    {
        lock (_sync)
        {
            using (var pragmas = _connection.CreateCommand())
            {
                pragmas.CommandText = """
                    PRAGMA journal_mode=WAL;
                    PRAGMA synchronous=NORMAL;
                    PRAGMA busy_timeout=5000;
                    PRAGMA journal_size_limit=16777216;
                    """;
                pragmas.ExecuteNonQuery();
            }

            var schemaRebuilt = false;
            using (var transaction = _connection.BeginTransaction())
            {
                using var versionCommand = _connection.CreateCommand();
                versionCommand.Transaction = transaction;
                versionCommand.CommandText = "PRAGMA user_version";
                var currentVersion = Convert.ToInt32(
                    versionCommand.ExecuteScalar(), CultureInfo.InvariantCulture);

                if (currentVersion != SchemaVersion)
                {
                    using var reset = _connection.CreateCommand();
                    reset.Transaction = transaction;
                    reset.CommandText = """
                        DROP TABLE IF EXISTS events;
                        DROP TABLE IF EXISTS loads;
                        DROP TABLE IF EXISTS active_loads;
                        """;
                    reset.ExecuteNonQuery();
                    schemaRebuilt = true;
                }

                CreateSchema(transaction);
                RemoveExpiredActiveLoads(transaction);

                using var cleanup = _connection.CreateCommand();
                cleanup.Transaction = transaction;
                cleanup.CommandText = """
                    DELETE FROM events
                    WHERE NOT EXISTS (
                        SELECT 1 FROM loads
                        WHERE loads.load_key=events.load_key
                          AND loads.generation=events.generation
                    )
                      AND NOT EXISTS (
                        SELECT 1 FROM active_loads
                        WHERE active_loads.load_key=events.load_key
                          AND active_loads.generation=events.generation
                    );
                    """;
                cleanup.ExecuteNonQuery();
                transaction.Commit();
            }

            if (schemaRebuilt)
            {
                EnableIncrementalVacuum();
                SetSchemaVersion();
            }
            else
            {
                EnsureIncrementalVacuum();
            }

            try
            {
                CleanupCompletedLoads();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Falha na manutencao inicial do cache: " + ex);
            }
        }
    }

    private void CreateSchema(SqliteTransaction transaction)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS meta (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS loads (
                load_key TEXT PRIMARY KEY,
                generation TEXT NOT NULL UNIQUE,
                source_version TEXT NOT NULL,
                completed_utc TEXT NOT NULL,
                completed_order INTEGER NOT NULL UNIQUE,
                event_count INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS active_loads (
                load_key TEXT PRIMARY KEY,
                generation TEXT NOT NULL UNIQUE,
                source_version TEXT NOT NULL,
                started_utc TEXT NOT NULL,
                owner_id TEXT NOT NULL,
                heartbeat_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                load_key TEXT NOT NULL,
                generation TEXT NOT NULL,
                record_id INTEGER,
                time_created TEXT NOT NULL,
                time_ticks INTEGER NOT NULL,
                event_id INTEGER NOT NULL,
                qualifiers INTEGER,
                level INTEGER NOT NULL,
                level_name TEXT NOT NULL,
                provider TEXT NOT NULL,
                provider_guid TEXT NOT NULL,
                log_name TEXT NOT NULL,
                machine TEXT NOT NULL,
                user_name TEXT NOT NULL,
                opcode INTEGER,
                task INTEGER,
                opcode_name TEXT NOT NULL,
                task_name TEXT NOT NULL,
                message TEXT,
                xml TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_events_page
                ON events(load_key, generation, id);
            CREATE INDEX IF NOT EXISTS idx_events_event
                ON events(load_key, generation, event_id);
            CREATE INDEX IF NOT EXISTS idx_events_level
                ON events(load_key, generation, level);
            CREATE INDEX IF NOT EXISTS idx_events_time
                ON events(load_key, generation, time_ticks);
            CREATE INDEX IF NOT EXISTS idx_events_provider
                ON events(load_key, generation, provider COLLATE ORDINAL_NOCASE, id);
            """;
        command.ExecuteNonQuery();
    }

    private SqliteCommand CreateInsertCommand(SqliteTransaction transaction, CacheLoad load)
    {
        var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO events(
                load_key, generation, record_id, time_created, time_ticks, event_id,
                qualifiers, level, level_name, provider, provider_guid, log_name,
                machine, user_name, opcode, task, opcode_name, task_name, message, xml)
            VALUES(
                $loadKey, $generation, $recordId, $timeCreated, $timeTicks, $eventId,
                $qualifiers, $level, $levelName, $provider, $providerGuid, $logName,
                $machine, $userName, $opcode, $task, $opcodeName, $taskName, $message, $xml)
            """;
        AddLoadParameters(command, load);
        foreach (var name in new[]
        {
            "$recordId", "$timeCreated", "$timeTicks", "$eventId", "$qualifiers",
            "$level", "$levelName", "$provider", "$providerGuid", "$logName", "$machine",
            "$userName", "$opcode", "$task", "$opcodeName", "$taskName", "$message", "$xml"
        })
        {
            command.Parameters.Add(new SqliteParameter(name, DBNull.Value));
        }
        command.Prepare();
        return command;
    }

    private static void SetRecordParameters(SqliteCommand command, EventRecord record)
    {
        command.Parameters["$recordId"].Value =
            record.RecordId == 0 ? DBNull.Value : record.RecordId;
        command.Parameters["$timeCreated"].Value =
            record.TimeCreated.ToString("O", CultureInfo.InvariantCulture);
        command.Parameters["$timeTicks"].Value = record.TimeCreated.Ticks;
        command.Parameters["$eventId"].Value = record.EventId;
        command.Parameters["$qualifiers"].Value = record.Qualifiers ?? (object)DBNull.Value;
        command.Parameters["$level"].Value = record.Level;
        command.Parameters["$levelName"].Value = record.LevelDisplayName;
        command.Parameters["$provider"].Value = record.ProviderName;
        command.Parameters["$providerGuid"].Value = record.ProviderGuid;
        command.Parameters["$logName"].Value = record.LogName;
        command.Parameters["$machine"].Value = record.MachineName;
        command.Parameters["$userName"].Value = record.UserName;
        command.Parameters["$opcode"].Value = record.Opcode ?? (object)DBNull.Value;
        command.Parameters["$task"].Value = record.Task ?? (object)DBNull.Value;
        command.Parameters["$opcodeName"].Value = record.OpcodeDisplayName;
        command.Parameters["$taskName"].Value = record.TaskDisplayName;
        command.Parameters["$message"].Value = record.Message ?? (object)DBNull.Value;
        command.Parameters["$xml"].Value = record.Xml;
    }

    private static EventRecord ReadRecord(SqliteDataReader reader) => new()
    {
        RecordId = reader.IsDBNull(1) ? 0 : reader.GetInt64(1),
        TimeCreated = DateTime.Parse(
            reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        EventId = reader.GetInt32(3),
        Qualifiers = reader.IsDBNull(4) ? null : reader.GetInt32(4),
        Level = (byte)reader.GetInt64(5),
        LevelDisplayName = reader.GetString(6),
        ProviderName = reader.GetString(7),
        ProviderGuid = reader.GetString(8),
        LogName = reader.GetString(9),
        MachineName = reader.GetString(10),
        UserName = reader.GetString(11),
        Opcode = reader.IsDBNull(12) ? null : reader.GetInt32(12),
        Task = reader.IsDBNull(13) ? null : reader.GetInt32(13),
        OpcodeDisplayName = reader.GetString(14),
        TaskDisplayName = reader.GetString(15),
        Message = reader.IsDBNull(16) ? null : reader.GetString(16),
        Xml = reader.GetString(17)
    };

    private static string GetSortExpression(EventSortField field) => field switch
    {
        EventSortField.CacheOrder => "id",
        EventSortField.RecordId => "COALESCE(record_id, 0)",
        EventSortField.TimeCreated => "time_ticks",
        EventSortField.ProviderName => "provider COLLATE ORDINAL_NOCASE",
        EventSortField.EventId => "event_id",
        EventSortField.Level => "level",
        EventSortField.LogName => "log_name COLLATE ORDINAL_NOCASE",
        EventSortField.MachineName => "machine COLLATE ORDINAL_NOCASE",
        EventSortField.Message => "COALESCE(message, '') COLLATE ORDINAL_NOCASE",
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    private static string BuildCursorCondition(
        SqliteCommand command,
        EventSort sort,
        string sortExpression,
        EventPageCursor? cursor)
    {
        if (cursor is null)
            return string.Empty;

        command.Parameters.AddWithValue("$lastId", cursor.Id);
        var comparison = sort.Descending ? "<" : ">";
        if (sort.Field == EventSortField.CacheOrder)
            return $" AND id{comparison}$lastId";

        command.Parameters.AddWithValue("$sortValue", cursor.SortValue ?? DBNull.Value);
        return $"""
             AND (
                {sortExpression}{comparison}$sortValue
                OR ({sortExpression}=$sortValue AND id>$lastId)
            )
            """;
    }

    private void EnsureActive(CacheLoad load, SqliteTransaction transaction)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT(*)
            FROM active_loads
            WHERE load_key=$loadKey
              AND generation=$generation
              AND owner_id=$ownerId
            """;
        AddLoadParameters(command, load);
        command.Parameters.AddWithValue("$ownerId", _ownerId);
        var active = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (active != 1)
            throw new InvalidOperationException("A geracao de carga nao esta mais ativa.");
    }

    private static void EnsureReadable(
        SqliteConnection connection,
        CacheLoad load,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT(*)
            FROM (
                SELECT generation
                FROM active_loads
                WHERE load_key=$loadKey AND generation=$generation
                UNION ALL
                SELECT generation
                FROM loads
                WHERE load_key=$loadKey AND generation=$generation
            )
            """;
        AddLoadParameters(command, load);
        var readable = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (readable != 1)
            throw new InvalidOperationException("A geracao de cache nao esta mais disponivel.");
    }

    private static void EnsureCompleted(
        SqliteConnection connection,
        CacheLoad load,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT(*)
            FROM loads
            WHERE load_key=$loadKey AND generation=$generation
            """;
        command.Parameters.AddWithValue("$loadKey", load.LoadKey);
        command.Parameters.AddWithValue("$generation", load.Generation);
        var completed = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (completed != 1)
            throw new InvalidOperationException("A carga de cache ainda nao foi concluida.");
    }

    private void CleanupCompletedLoads(CacheLoad? currentLoad = null)
    {
        using (var transaction = _connection.BeginTransaction())
        {
            RemoveExpiredActiveLoads(transaction);
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM events
                WHERE NOT EXISTS (
                      SELECT 1
                      FROM loads
                      WHERE loads.load_key=events.load_key
                        AND loads.generation=events.generation
                  )
                  AND NOT EXISTS (
                      SELECT 1
                      FROM active_loads
                      WHERE active_loads.load_key=events.load_key
                        AND active_loads.generation=events.generation
                  );

                DELETE FROM events
                WHERE (load_key, generation) IN (
                    SELECT load_key, generation
                    FROM (
                        SELECT load_key, generation,
                               ROW_NUMBER() OVER (
                                   ORDER BY completed_order DESC, load_key, generation
                               ) AS retention_position
                        FROM loads
                    )
                    WHERE retention_position > $retained
                      AND NOT (
                          $protectCurrent=1
                          AND load_key=$currentLoadKey
                          AND generation=$currentGeneration
                      )
                );

                DELETE FROM loads
                WHERE (load_key, generation) IN (
                    SELECT load_key, generation
                    FROM (
                        SELECT load_key, generation,
                               ROW_NUMBER() OVER (
                                   ORDER BY completed_order DESC, load_key, generation
                               ) AS retention_position
                        FROM loads
                    )
                    WHERE retention_position > $retained
                      AND NOT (
                          $protectCurrent=1
                          AND load_key=$currentLoadKey
                          AND generation=$currentGeneration
                      )
                );
                """;
            command.Parameters.AddWithValue("$retained", RetainedLoads);
            command.Parameters.AddWithValue(
                "$protectCurrent", currentLoad is null ? 0 : 1);
            command.Parameters.AddWithValue(
                "$currentLoadKey", currentLoad?.LoadKey ?? string.Empty);
            command.Parameters.AddWithValue(
                "$currentGeneration", currentLoad?.Generation ?? string.Empty);
            command.ExecuteNonQuery();
            transaction.Commit();
        }

        using var maintenance = _connection.CreateCommand();
        maintenance.CommandText = """
            PRAGMA wal_checkpoint(TRUNCATE);
            PRAGMA incremental_vacuum(256);
            """;
        maintenance.ExecuteNonQuery();
    }

    private void EnsureIncrementalVacuum()
    {
        using var query = _connection.CreateCommand();
        query.CommandText = "PRAGMA auto_vacuum";
        var mode = Convert.ToInt32(
            query.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (mode == 2)
            return;

        try
        {
            EnableIncrementalVacuum();
        }
        catch (SqliteException ex)
        {
            Trace.WriteLine("Falha ao habilitar auto_vacuum incremental: " + ex);
        }
    }

    private void RemoveExpiredActiveLoads(SqliteTransaction transaction)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM events
            WHERE (load_key, generation) IN (
                SELECT load_key, generation
                FROM active_loads
                WHERE heartbeat_utc < $expiredBefore
            );

            DELETE FROM active_loads
            WHERE heartbeat_utc < $expiredBefore;
            """;
        command.Parameters.AddWithValue(
            "$expiredBefore",
            (DateTime.UtcNow - ActiveLoadLease).ToString(
                "O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    private void RunScheduledMaintenance()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            try
            {
                using var transaction = _connection.BeginTransaction();
                RemoveExpiredActiveLoads(transaction);
                transaction.Commit();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Falha na manutencao agendada do cache: " + ex);
            }
        }
    }

    private void EnableIncrementalVacuum()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            PRAGMA auto_vacuum=INCREMENTAL;
            VACUUM;
            """;
        command.ExecuteNonQuery();
    }

    private void SetSchemaVersion()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"PRAGMA user_version={SchemaVersion}";
        command.ExecuteNonQuery();
    }

    private sealed class QueryCancellation : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly SQLitePCL.delegate_progress _progressHandler;
        private readonly CancellationTokenRegistration _registration;

        public QueryCancellation(
            SqliteConnection connection,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _connection = connection;
            _progressHandler = _ => cancellationToken.IsCancellationRequested ? 1 : 0;
            SQLitePCL.raw.sqlite3_progress_handler(
                connection.Handle, 1000, _progressHandler, null);
            _registration = cancellationToken.Register(
                static state =>
                {
                    var activeConnection = (SqliteConnection)state!;
                    SQLitePCL.raw.sqlite3_interrupt(activeConnection.Handle);
                },
                connection);
        }

        public void Dispose()
        {
            _registration.Dispose();
            SQLitePCL.raw.sqlite3_progress_handler(
                _connection.Handle, 0, null!, null);
        }
    }

    private static T TranslateCancellation<T>(
        Func<T> operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return operation();
        }
        catch (SqliteException ex) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(
                "Operacao SQLite cancelada.", ex, cancellationToken);
        }
    }

    private static void AddLoadParameters(SqliteCommand command, CacheLoad load)
    {
        command.Parameters.AddWithValue("$loadKey", load.LoadKey);
        command.Parameters.AddWithValue("$generation", load.Generation);
        command.Parameters.AddWithValue("$sourceVersion", load.SourceVersion);
    }
}
