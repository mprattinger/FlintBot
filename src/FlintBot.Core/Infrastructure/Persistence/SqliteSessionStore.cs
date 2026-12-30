using FlintBot.Core.Comon.Interfaces;
using Microsoft.Data.Sqlite;
using System.Globalization;

namespace FlintBot.Core.Infrastructure.Persistence;

/// <summary>Wem gehört eine Unterhaltung? ThreadId bleibt leer, wenn der Kanal keine Threads kennt.</summary>
public sealed record SessionScope(string Channel, string UserId, string ThreadId = "");

/// <summary>Eine gespeicherte Session mit ihrem Zustand als JSON.</summary>
public sealed record StoredSession(long Id, string Title, string StateJson);

/// <summary>Eine Zeile für die Übersicht, ohne den (großen) Session-Zustand.</summary>
public sealed record SessionInfo(long Id, string Title, DateTime UpdatedAtUtc);

public sealed class SqliteSessionStore
{
    private readonly string _connectionString;
    private readonly IDateTimeProvider _time;

    public SqliteSessionStore(string filePath, IDateTimeProvider time)
    {
        _time = time;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = filePath }.ToString();

        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS sessions (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                channel     TEXT NOT NULL,
                user_id     TEXT NOT NULL,
                thread_id   TEXT NOT NULL,
                title       TEXT NOT NULL,
                state       TEXT NOT NULL,
                created_at  TEXT NOT NULL,
                updated_at  TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_sessions_scope
                ON sessions (channel, user_id, thread_id, updated_at);
            """;
        command.ExecuteNonQuery();
    }

    public long Insert(SessionScope scope, string title, string stateJson)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = ScopedCommand(connection, scope, """
            INSERT INTO sessions (channel, user_id, thread_id, title, state, created_at, updated_at)
            VALUES ($channel, $user, $thread, $title, $state, $now, $now)
            RETURNING id;
            """);
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$state", stateJson);
        command.Parameters.AddWithValue("$now", Now());
        return (long)command.ExecuteScalar()!;
    }

    /// <returns>false, wenn es die Session in diesem Scope nicht gibt.</returns>
    public bool Update(SessionScope scope, long id, string stateJson)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = ScopedCommand(connection, scope, """
            UPDATE sessions SET state = $state, updated_at = $now
            WHERE id = $id AND channel = $channel AND user_id = $user AND thread_id = $thread;
            """);
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$state", stateJson);
        command.Parameters.AddWithValue("$now", Now());
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>Lädt eine bestimmte Session, aber nur, wenn sie zum Scope gehört.</summary>
    public StoredSession? Find(SessionScope scope, long id)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = ScopedCommand(connection, scope, """
            SELECT id, title, state FROM sessions
            WHERE id = $id AND channel = $channel AND user_id = $user AND thread_id = $thread;
            """);
        command.Parameters.AddWithValue("$id", id);
        return ReadSession(command);
    }

    /// <summary>Lädt die zuletzt benutzte Session des Scopes.</summary>
    public StoredSession? FindLatest(SessionScope scope)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = ScopedCommand(connection, scope, """
            SELECT id, title, state FROM sessions
            WHERE channel = $channel AND user_id = $user AND thread_id = $thread
            ORDER BY updated_at DESC, id DESC LIMIT 1;
            """);
        return ReadSession(command);
    }

    public IReadOnlyList<SessionInfo> List(SessionScope scope, int limit = 10)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = ScopedCommand(connection, scope, """
            SELECT id, title, updated_at FROM sessions
            WHERE channel = $channel AND user_id = $user AND thread_id = $thread
            ORDER BY updated_at DESC, id DESC LIMIT $limit;
            """);
        command.Parameters.AddWithValue("$limit", limit);

        var result = new List<SessionInfo>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            DateTime updatedAt = DateTime.Parse(
                reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            result.Add(new SessionInfo(reader.GetInt64(0), reader.GetString(1), updatedAt));
        }
        return result;
    }

    public bool Delete(SessionScope scope, long id)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = ScopedCommand(connection, scope, """
            DELETE FROM sessions
            WHERE id = $id AND channel = $channel AND user_id = $user AND thread_id = $thread;
            """);
        command.Parameters.AddWithValue("$id", id); ;
        return command.ExecuteNonQuery() == 1;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static SqliteCommand ScopedCommand(SqliteConnection connection, SessionScope scope, string sql)
    {
        SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$channel", scope.Channel);
        command.Parameters.AddWithValue("$user", scope.UserId);
        command.Parameters.AddWithValue("$thread", scope.ThreadId);
        return command;
    }

    private static StoredSession? ReadSession(SqliteCommand command)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read()
            ? new StoredSession(reader.GetInt64(0), reader.GetString(1), reader.GetString(2))
            : null;
    }

    // "O" = ISO 8601 mit fester Länge: In UTC ist die Textsortierung gleich der Zeitsortierung.
    private string Now() => _time.UtcDateTimeNow.ToString("O", CultureInfo.InvariantCulture);
}
