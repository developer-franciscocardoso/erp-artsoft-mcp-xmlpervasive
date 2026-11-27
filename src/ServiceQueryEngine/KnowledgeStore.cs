using Microsoft.Data.Sqlite;

namespace ServiceQueryEngine;

public sealed class KnowledgeStore
{
    private readonly string connectionString;

    public KnowledgeStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(
            Path.GetFullPath(path))!);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            DefaultTimeout = 5,
            Pooling = false
        }.ToString();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS records (
                kind TEXT NOT NULL, id TEXT NOT NULL,
                body TEXT NOT NULL, created_at TEXT NOT NULL,
                PRIMARY KEY(kind,id));
            CREATE TABLE IF NOT EXISTS audit (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp TEXT NOT NULL, action TEXT NOT NULL,
                operation TEXT NOT NULL, environment TEXT NOT NULL,
                status TEXT NOT NULL, hash TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS claims (
                kind TEXT NOT NULL, id TEXT NOT NULL,
                PRIMARY KEY(kind,id));
            """;
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    public void Put<T>(string kind, string id, T value, bool replace = false)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = replace ? """
            INSERT INTO records VALUES ($kind,$id,$body,$time)
            ON CONFLICT(kind,id) DO UPDATE SET body=excluded.body
            """ : "INSERT INTO records VALUES ($kind,$id,$body,$time)";
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$body", Json.Serialize(value));
        command.Parameters.AddWithValue("$time",
            DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    public T? Get<T>(string kind, string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT body FROM records WHERE kind=$kind AND id=$id";
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is string body
            ? Json.Read<T>(body) : default;
    }

    public T[] Search<T>(string kind, string text, int limit = 100)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT body FROM records WHERE kind=$kind
            AND instr(lower(body),lower($text))>0
            ORDER BY created_at DESC,id LIMIT $limit
            """;
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$text", text);
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var results = new List<T>();
        while (reader.Read())
        {
            results.Add(Json.Read<T>(reader.GetString(0)));
        }
        return results.ToArray();
    }

    public void Consume(string kind, string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO claims VALUES ($kind,$id)";
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$id", id);
        Guard.Require(command.ExecuteNonQuery() == 1, "already_consumed",
            "Autorização ou experiência já utilizada; não repetir.");
    }

    public void Audit(string action, string operation, string environment,
        string status, string hash = "")
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO audit(timestamp,action,operation,environment,status,
            hash)
            VALUES ($time,$action,$operation,$environment,$status,$hash)
            """;
        command.Parameters.AddWithValue("$time",
            DateTimeOffset.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("$action", Redaction.Clean(action));
        command.Parameters.AddWithValue("$operation",
            Redaction.Clean(operation));
        command.Parameters.AddWithValue("$environment", environment);
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$hash", hash);
        command.ExecuteNonQuery();
    }

    public string[] Conflicts(string evidenceId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT CASE WHEN records.id=$id
                THEN links.value ELSE records.id END AS conflict
            FROM records,json_each(records.body,'$.conflicts') AS links
            WHERE records.kind='evidence'
            AND links.type='text'
            AND (records.id=$id OR links.value=$id)
            ORDER BY conflict
            """;
        command.Parameters.AddWithValue("$id", evidenceId);
        using var reader = command.ExecuteReader();
        var conflicts = new List<string>();
        while (reader.Read()) { conflicts.Add(reader.GetString(0)); }
        return conflicts.ToArray();
    }
}
