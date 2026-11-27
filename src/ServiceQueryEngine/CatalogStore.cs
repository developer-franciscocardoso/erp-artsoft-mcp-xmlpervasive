using Microsoft.Data.Sqlite;

namespace ServiceQueryEngine;

public sealed record CatalogWrite(string Kind, string Name,
    string Content, string[] EvidenceIds, string? ContractHash = null);

public sealed record CatalogInvalidation(string Kind, string Name,
    string State);

public sealed record CatalogEntry(string ContextKey, string Kind,
    string Name, string Content, string Hash, DateTimeOffset ConfirmedAt,
    string State, string[] EvidenceIds, string? ContractHash = null);

public sealed record QueryExample(string Operation, string[] Dependencies,
    string TestStatus, string EvidenceId, DateTimeOffset TestedAt);

public sealed class CatalogStore
{
    private readonly string connectionString;
    private readonly string lockDirectory;
    private readonly Dictionary<string, (string Owner, FileStream Handle)>
        locks = [];

    public CatalogStore(string path)
    {
        _ = new KnowledgeStore(path);
        lockDirectory = Path.GetFullPath(path) + ".locks";
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, DefaultTimeout = 10
        }.ToString();
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var version = Command(db, "PRAGMA user_version", tx);
        Guard.Require((long)version.ExecuteScalar()! <= 2,
            "database_version", "Base criada por uma versão mais recente.");
        Run(db, """
            CREATE TABLE IF NOT EXISTS catalog (
                id INTEGER PRIMARY KEY, context TEXT NOT NULL,
                kind TEXT NOT NULL, name TEXT NOT NULL, body TEXT NOT NULL,
                UNIQUE(context,kind,name));
            CREATE TABLE IF NOT EXISTS catalog_history (
                id INTEGER PRIMARY KEY, context TEXT NOT NULL,
                kind TEXT NOT NULL, name TEXT NOT NULL, body TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS catalog_history_scope
                ON catalog_history(context,kind,name);
            CREATE VIRTUAL TABLE IF NOT EXISTS catalog_search USING fts5(
                name, content, tokenize='unicode61 remove_diacritics 2');
            CREATE TABLE IF NOT EXISTS query_examples (
                context TEXT NOT NULL, operation TEXT NOT NULL,
                body TEXT NOT NULL, PRIMARY KEY(context,operation));
            CREATE TABLE IF NOT EXISTS catalog_leases (
                context TEXT PRIMARY KEY, owner TEXT NOT NULL,
                expires TEXT NOT NULL);
            PRAGMA user_version=2;
            """, tx);
        tx.Commit();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        return db;
    }

    private static SqliteCommand Command(SqliteConnection db, string sql,
        SqliteTransaction? tx = null, params (string, object)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (key, value) in args)
        {
            cmd.Parameters.AddWithValue(key, value);
        }
        return cmd;
    }

    private static void Run(SqliteConnection db, string sql,
        SqliteTransaction? tx = null, params (string, object)[] args)
    {
        using var cmd = Command(db, sql, tx, args);
        cmd.ExecuteNonQuery();
    }

    public CatalogEntry? Get(string context, string kind, string name)
    {
        using var db = Open();
        using var cmd = Command(db, """
            SELECT body FROM catalog
            WHERE context=$c AND kind=$k AND name=$n
            """, null, ("$c", context), ("$k", kind), ("$n", name));
        return cmd.ExecuteScalar() is string body
            ? Json.Read<CatalogEntry>(body) : null;
    }

    public CatalogEntry[] History(string context, string kind, string name)
    {
        using var db = Open();
        using var cmd = Command(db, """
            SELECT body FROM catalog_history
            WHERE context=$c AND kind=$k AND name=$n ORDER BY id
            """, null, ("$c", context), ("$k", kind), ("$n", name));
        return Read<CatalogEntry>(cmd);
    }

    private static T[] Read<T>(SqliteCommand cmd)
    {
        using var reader = cmd.ExecuteReader();
        var list = new List<T>();
        while (reader.Read()) { list.Add(Json.Read<T>(reader.GetString(0))); }
        return list.ToArray();
    }

    public void Save(ProjectContext context, string kind, string name,
        string content, string[] evidenceIds, string? contractHash = null) =>
        SaveBatch(context,
            [new(kind, name, content, evidenceIds, contractHash)]);

    public void SaveBatch(ProjectContext context, CatalogWrite[] entries,
        CatalogInvalidation[]? invalidations = null)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        foreach (var entry in entries) { SaveOne(db, tx, context, entry); }
        foreach (var item in invalidations ?? [])
        {
            Invalidate(db, tx, context.Key, item.Kind, item.Name, item.State);
        }
        tx.Commit();
    }

    private static void SaveOne(SqliteConnection db, SqliteTransaction tx,
        ProjectContext context, CatalogWrite entry)
    {
        var clean = Redaction.Clean(entry.Content);
        var item = new CatalogEntry(context.Key, entry.Kind, entry.Name,
            clean, Redaction.Hash(clean), DateTimeOffset.UtcNow,
            "current", entry.EvidenceIds, entry.ContractHash);
        using var old = Command(db, """
            SELECT body FROM catalog
            WHERE context=$c AND kind=$k AND name=$n
            """, tx, ("$c", context.Key), ("$k", entry.Kind),
            ("$n", entry.Name));
        var previous = old.ExecuteScalar() as string;
        var changed = previous == null
            || Json.Read<CatalogEntry>(previous).Hash != item.Hash
            || Json.Read<CatalogEntry>(previous).ContractHash
                != item.ContractHash;
        if (changed)
        {
            Run(db, """
                INSERT INTO catalog_history(context,kind,name,body)
                VALUES ($c,$k,$n,$b)
                """, tx, ("$c", context.Key), ("$k", entry.Kind),
                ("$n", entry.Name), ("$b", Json.Serialize(item)));
            InvalidateExamples(db, tx, context.Key, entry.Name);
        }
        using var upsert = Command(db, """
            INSERT INTO catalog(context,kind,name,body) VALUES ($c,$k,$n,$b)
            ON CONFLICT(context,kind,name) DO UPDATE SET body=excluded.body
            RETURNING id
            """, tx, ("$c", context.Key), ("$k", entry.Kind),
            ("$n", entry.Name), ("$b", Json.Serialize(item)));
        var id = (long)upsert.ExecuteScalar()!;
        Run(db, "DELETE FROM catalog_search WHERE rowid=$id", tx,
            ("$id", id));
        Run(db, """
            INSERT INTO catalog_search(rowid,name,content) VALUES ($id,$n,$b)
            """, tx, ("$id", id), ("$n", entry.Name), ("$b", clean));
    }

    private static void InvalidateExamples(SqliteConnection db,
        SqliteTransaction tx, string context, string name)
    {
        Run(db, """
            UPDATE query_examples SET body=json_set(body,'$.testStatus',
                'revalidation_required') WHERE context=$c AND EXISTS (
                SELECT 1 FROM json_each(body,'$.dependencies')
                WHERE value=$n)
            """, tx, ("$c", context), ("$n", name));
        Run(db, """
            UPDATE catalog SET body=json_set(body,'$.state',
                'revalidation_required') WHERE context=$c AND kind='query'
                AND name IN (SELECT operation FROM query_examples
                    WHERE context=$c
                    AND json_extract(body,'$.testStatus')=
                        'revalidation_required')
            """, tx, ("$c", context));
    }

    public void Invalidate(string context, string kind, string name,
        string state)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        Invalidate(db, tx, context, kind, name, state);
        tx.Commit();
    }

    private static void Invalidate(SqliteConnection db, SqliteTransaction tx,
        string context, string kind, string name, string state)
    {
        Run(db, """
            UPDATE catalog SET body=json_set(body,'$.state',$s)
            WHERE context=$c AND kind=$k AND name=$n
            """, tx, ("$c", context), ("$k", kind), ("$n", name),
            ("$s", state));
        InvalidateExamples(db, tx, context, name);
        Run(db, """
            INSERT INTO catalog_history(context,kind,name,body)
            SELECT context,kind,name,body FROM catalog
            WHERE context=$c AND kind=$k AND name=$n
            """, tx, ("$c", context), ("$k", kind), ("$n", name));
    }

    public CatalogEntry[] Search(ProjectContext context, string query,
        int limit, TimeSpan ttl)
    {
        Guard.Text(query, 256);
        Guard.Require(limit is >= 1 and <= 100, "invalid_limit",
            "Limite inválido.");
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var match = string.Join(" OR ", terms.Select(t =>
            "\"" + t.Replace("\"", "\"\"") + "\""));
        using var db = Open();
        using var cmd = Command(db, """
            SELECT c.body FROM catalog_search s JOIN catalog c ON c.id=s.rowid
            WHERE catalog_search MATCH $q AND c.context=$c
            ORDER BY (c.name=$exact) DESC,
                (json_extract(c.body,'$.state')='current') DESC,
                (c.kind='query') DESC,
                bm25(catalog_search), c.name LIMIT $limit
            """, null, ("$q", match), ("$c", context.Key),
            ("$exact", query), ("$limit", limit));
        return Read<CatalogEntry>(cmd).Select(e => e.State == "current"
            && DateTimeOffset.UtcNow - e.ConfirmedAt > ttl
                ? e with { State = "stale" } : e).ToArray();
    }

    public void SaveExample(ProjectContext context, string operation,
        string[] dependencies, string status, string evidence)
    {
        var example = new QueryExample(operation, dependencies, status,
            evidence, DateTimeOffset.UtcNow);
        using var db = Open();
        Run(db, """
            INSERT INTO query_examples VALUES ($c,$o,$b)
            ON CONFLICT(context,operation) DO UPDATE SET body=excluded.body
            """, null, ("$c", context.Key), ("$o", operation),
            ("$b", Json.Serialize(example)));
    }

    public QueryExample[] Examples(string context)
    {
        using var db = Open();
        using var cmd = Command(db,
            "SELECT body FROM query_examples WHERE context=$c", null,
            ("$c", context));
        return Read<QueryExample>(cmd);
    }

    public CatalogEntry[] Entries(string context, string kind)
    {
        using var db = Open();
        using var cmd = Command(db,
            "SELECT body FROM catalog WHERE context=$c AND kind=$k",
            null, ("$c", context), ("$k", kind));
        return Read<CatalogEntry>(cmd);
    }

    public bool Acquire(string context, string owner, TimeSpan duration)
    {
        // The OS releases this lock on process death. A paused worker cannot
        // lose ownership to a time-based lease and later publish stale work.
        lock (locks)
        {
            if (locks.ContainsKey(context)) { return false; }
            Directory.CreateDirectory(lockDirectory);
            var path = Path.Combine(lockDirectory, Redaction.Hash(context));
            try
            {
                var handle = new FileStream(path, FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
                locks.Add(context, (owner, handle));
                return true;
            }
            catch (IOException) { return false; }
        }
    }

    public void Release(string context, string owner)
    {
        lock (locks)
        {
            if (!locks.TryGetValue(context, out var held)
                || held.Owner != owner) { return; }
            locks.Remove(context);
            held.Handle.Dispose();
        }
    }
}
