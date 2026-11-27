using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace ServiceQueryEngine;

public sealed class ReadCoordinator : IDisposable
{
    private readonly KnowledgeStore store;
    private readonly CatalogStore catalog;
    private readonly Settings settings;
    private readonly ReadPolicy policy;
    private readonly IReadWorkerFactory factory;
    private readonly TimeProvider clock;
    private readonly object sync = new();
    private readonly Dictionary<string, Session> sessions = [];
    private readonly Dictionary<string, Closed> closed = [];
    private readonly List<Worker> workers = [];
    private readonly Timer timer;
    private int queued;
    private bool disposed;

    public ReadCoordinator(KnowledgeStore store, CatalogStore catalog,
        Settings settings, IReadWorkerFactory? factory = null,
        TimeProvider? clock = null)
    {
        this.store = store;
        this.catalog = catalog;
        this.settings = settings;
        this.factory = factory ?? new ReadWorkerFactory(settings.Reads);
        this.clock = clock ?? TimeProvider.System;
        policy = new(store, settings);
        timer = new(_ => Sweep(), null, 1000, 1000);
    }

    public ProjectContext Resolve(string connection) => policy.Resolve(connection);

    public async Task<ReadWorkerReply> Inspect(string connection, string contractId,
        CancellationToken token)
    {
        var context = Resolve(connection);
        var contract = store.Get<ReadContract>("read_contract", contractId)
            ?? throw new ReadFailure("unknown_read_contract");
        ReadSql.Validate(contract);
        var session = await Admit(new(context, contractId, [], 1), contract,
            false, null, clock.GetUtcNow().AddSeconds(15), token, false);
        var discard = true;
        try
        {
            var result = await session.Worker.Instance.Call(
                new("schema", Contract: contract), token);
            discard = !result.Success;
            return result;
        }
        finally { Finish(session, discard); }
    }

    public async Task<ReadBatch> Page(ReadInput input, string? cursor,
        CancellationToken token)
    {
        if (cursor == null)
        {
            var started = await Begin(input, false, null, token);
            return await Fetch(input.Context, started.Cursor!, token);
        }
        lock (sync)
        {
            var id = CursorSession(cursor);
            if (sessions.TryGetValue(id, out var session))
            {
                ReadJson.Require(Json.Serialize(session.Input)
                    == Json.Serialize(input), "cursor_query_mismatch");
            }
        }
        return await Fetch(input.Context, cursor, token);
    }

    public async Task<ReadBatch> Begin(ReadInput input, bool collection,
        string? window, CancellationToken token)
    {
        input = Json.Read<ReadInput>(Json.Serialize(input));
        var contract = policy.Check(input);
        var now = clock.GetUtcNow();
        var deadline = collection
            ? policy.Window(input.Context, contract, window, now)
            : now.AddMinutes(settings.Reads.CollectionMinutes);
        deadline = deadline < now.AddMinutes(settings.Reads.CollectionMinutes)
            ? deadline : now.AddMinutes(settings.Reads.CollectionMinutes);
        var session = await Admit(input, contract, collection, window,
            deadline, token);
        return Envelope(session, "opened", session.Expected, [], "", false);
    }

    private async Task<Session> Admit(ReadInput input, ReadContract contract,
        bool collection, string? window, DateTimeOffset deadline,
        CancellationToken token, bool reviewRequired = true)
    {
        lock (sync)
        {
            ReadJson.Require(!disposed, "reader_closed");
            ReadJson.Require(queued < 20, "read_queue_full");
            queued++;
        }
        var watch = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                lock (sync)
                {
                    ReadJson.Require(!disposed, "reader_closed");
                    var session = TryAdmit(input, contract, collection,
                        window, deadline, reviewRequired);
                    if (session != null) { return session; }
                }
                ReadJson.Require(watch.Elapsed < TimeSpan.FromSeconds(5),
                    "read_busy");
                await Task.Delay(25, token);
            }
        }
        finally { lock (sync) { queued--; } }
    }

    private Session? TryAdmit(ReadInput input, ReadContract contract,
        bool collection, string? window, DateTimeOffset deadline,
        bool reviewRequired)
    {
        if (sessions.Count >= 2) { return null; }
        var owner = RandomId();
        var company = "read-company:" + ReadJson.Hash(new
        {
            input.Context.Company, input.Context.Year, input.Context.Environment
        });
        if (!catalog.Acquire(company, owner, TimeSpan.Zero)) { return null; }
        var slot = Enumerable.Range(0, 2).Select(i => "read-slot:" + i)
            .FirstOrDefault(k => catalog.Acquire(k, owner, TimeSpan.Zero));
        if (slot == null) { catalog.Release(company, owner); return null; }
        try
        {
            ReadJson.Require(clock.GetUtcNow() < deadline, "read_expired");
            if (reviewRequired)
            {
                ReadJson.Require(ReadJson.Hash(policy.Check(input))
                    == ReadJson.Hash(contract), "contract_changed");
            }
            var worker = Rent(input.Context);
            var session = new Session(owner, input, contract, worker,
                company, slot, collection, window, deadline, clock.GetUtcNow());
            sessions.Add(owner, session);
            return session;
        }
        catch
        {
            catalog.Release(company, owner);
            catalog.Release(slot, owner);
            throw;
        }
    }

    private Worker Rent(ProjectContext context)
    {
        var credentialStamp = ReadIdentity.CredentialStamp(policy.Connection(context));
        var worker = workers.FirstOrDefault(w => !w.Busy
            && w.Context == context.Key && w.CredentialStamp == credentialStamp);
        if (worker == null)
        {
            if (workers.Count == 2)
            {
                var idle = workers.First(w => !w.Busy);
                idle.Instance.Dispose();
                workers.Remove(idle);
            }
            worker = new(context.Key, credentialStamp,
                factory.Create(policy.Connection(context)));
            workers.Add(worker);
        }
        worker.Busy = true;
        return worker;
    }

    public async Task<ReadBatch> Fetch(ProjectContext context, string cursor,
        CancellationToken token)
    {
        var id = CursorSession(cursor);
        Session session;
        lock (sync)
        {
            if (closed.TryGetValue(cursor, out var previous))
            {
                ReadJson.Require(previous.Result.Context == context,
                    "cursor_context_mismatch");
                return previous.Result;
            }
            ReadJson.Require(sessions.TryGetValue(id, out var found),
                "read_session_expired");
            session = found!;
        }
        ReadJson.Require(session.Input.Context == context,
            "cursor_context_mismatch");
        await WaitSession(session, token);
        try
        {
            lock (sync)
            {
                if (closed.TryGetValue(cursor, out var completed))
                {
                    return completed.Result;
                }
            }
            CheckAlive(session);
            if (session.PreviousInput == cursor && session.Pending != null)
            {
                session.LastTouch = clock.GetUtcNow();
                return session.Pending;
            }
            ReadJson.Require(session.Expected == cursor, "invalid_cursor");
            session.LastTouch = clock.GetUtcNow();
            if (session.Pending?.Complete == true)
            {
                var result = Envelope(session, "completed", null, [],
                    session.Pending.Hash, true);
                Finish(session, false, cursor, result);
                return result;
            }
            return await Next(session, cursor, token);
        }
        catch
        {
            Finish(session, true);
            throw;
        }
        finally { session.Gate.Release(); }
    }

    private void CheckAlive(Session session)
    {
        var now = clock.GetUtcNow();
        ReadJson.Require(!session.Finished && now < session.Deadline
            && now - session.LastTouch < TimeSpan.FromSeconds(60),
            "read_session_expired");
        ReadJson.Require(ReadJson.Hash(policy.Check(session.Input))
            == session.ContractHash, "contract_changed");
        ReadJson.Require(ReadIdentity.CredentialStamp(
            policy.Connection(session.Input.Context))
            == session.Worker.CredentialStamp, "credentials_changed");
        if (session.Collection)
        {
            _ = policy.Window(session.Input.Context, session.Contract,
                session.Window, now);
        }
    }

    private async Task<ReadBatch> Next(Session session, string cursor,
        CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(
            token, session.Lifetime.Token);
        deadline.CancelAfter(session.Deadline - clock.GetUtcNow());
        var timeout = session.Collection ? 15 : 5;
        var watch = Stopwatch.StartNew();
        var reply = await session.Worker.Instance.Call(new("read",
            Contract: session.Contract, Parameters: session.Input.Parameters,
            After: session.LastKey, Limit: session.Input.Limit,
            Timeout: timeout), deadline.Token);
        CheckAlive(session);
        ReadJson.Require(reply.Success && reply.Chunk != null,
            reply.Error ?? "invalid_worker_reply");
        ReadJson.Require(reply.SchemaHash == session.Contract.SchemaHash,
            "schema_changed");
        var chunk = reply.Chunk!;
        ValidateChunk(session, chunk);
        session.Sequence++;
        session.Count += chunk.Rows.Length;
        session.LastKey = chunk.LastKey;
        session.PreviousInput = cursor;
        session.Expected = session.Id + "." + RandomId();
        session.LastTouch = clock.GetUtcNow();
        var result = Envelope(session, "awaiting_ack", session.Expected,
            chunk.Rows, chunk.Hash, chunk.Complete, watch.Elapsed.TotalMilliseconds);
        session.Pending = result;
        Console.Error.WriteLine(ReadJson.Write(new
        {
            action = "read_batch", context = session.Input.Context.Key,
            contract = session.Contract.Id, result.Sequence,
            rows = chunk.Rows.Length, chunk.Bytes, result.DurationMs
        }));
        return result;
    }

    private static void ValidateChunk(Session session, ReadChunk chunk)
    {
        ReadJson.Require(chunk.Rows.Length <= session.Input.Limit
            && (chunk.Rows.Length > 0 || chunk.Complete)
            && ReadJson.Hash(chunk.Rows) == chunk.Hash,
            "invalid_worker_chunk");
        var last = session.LastKey;
        foreach (var row in chunk.Rows)
        {
            ReadJson.Require(row.TryGetValue(session.Contract.Key, out var value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt64(out _), "invalid_row_key");
            var key = value.GetInt64();
            ReadJson.Require(last == null || key > last, "non_increasing_key");
            last = key;
        }
        ReadJson.Require(chunk.LastKey == last, "invalid_worker_cursor");
    }

    public async Task<ReadBatch> Close(ProjectContext context, string id,
        CancellationToken token)
    {
        Session session;
        lock (sync)
        {
            ReadJson.Require(sessions.TryGetValue(id, out var found),
                "read_session_expired");
            session = found!;
        }
        ReadJson.Require(session.Input.Context == context,
            "cursor_context_mismatch");
        session.Lifetime.Cancel();
        await WaitSession(session, token);
        try
        {
            var result = Envelope(session, "cancelled", null, [], "", false);
            Finish(session, true);
            return result;
        }
        finally { session.Gate.Release(); }
    }

    private async Task WaitSession(Session session, CancellationToken token)
    {
        lock (sync)
        {
            ReadJson.Require(queued < 20, "read_queue_full");
            queued++;
        }
        try
        {
            ReadJson.Require(await session.Gate.WaitAsync(
                TimeSpan.FromSeconds(5), token), "read_busy");
        }
        finally { lock (sync) { queued--; } }
    }

    private static ReadBatch Envelope(Session session, string state,
        string? cursor, Dictionary<string, JsonElement>[] rows, string hash,
        bool complete, double duration = 0) => new(session.Id, cursor, state,
            session.Sequence, rows, hash, complete, session.Count,
            session.Input.Context, session.ContractHash,
            session.Collection ? "quiescent_window" : "current_page", duration);

    private void Finish(Session session, bool discardWorker,
        string? finalCursor = null, ReadBatch? result = null)
    {
        lock (sync)
        {
            if (session.Finished) { return; }
            session.Finished = true;
            session.Lifetime.Cancel();
            session.Pending = null;
            sessions.Remove(session.Id);
            catalog.Release(session.CompanyLock, session.Id);
            catalog.Release(session.SlotLock, session.Id);
            session.Worker.Busy = false;
            session.Worker.IdleSince = clock.GetUtcNow();
            if (discardWorker)
            {
                session.Worker.Instance.Dispose();
                workers.Remove(session.Worker);
            }
            if (finalCursor != null && result != null)
            {
                if (closed.Count >= 64) { closed.Remove(closed.Keys.First()); }
                closed[finalCursor] = new(result, clock.GetUtcNow());
            }
        }
    }

    private void Sweep()
    {
        lock (sync)
        {
            var now = clock.GetUtcNow();
            foreach (var session in sessions.Values.ToArray())
            {
                if (now < session.Deadline
                    && now - session.LastTouch < TimeSpan.FromSeconds(60)) { continue; }
                if (!session.Gate.Wait(0)) { continue; }
                try { Finish(session, true); }
                finally { session.Gate.Release(); }
            }
            foreach (var worker in workers.Where(w => !w.Busy
                && now - w.IdleSince >= TimeSpan.FromMinutes(5)).ToArray())
            {
                worker.Instance.Dispose();
                workers.Remove(worker);
            }
            foreach (var item in closed.Where(p =>
                now - p.Value.At >= TimeSpan.FromSeconds(60)).ToArray())
            {
                closed.Remove(item.Key);
            }
        }
    }

    private static string CursorSession(string cursor)
    {
        ReadJson.Require(cursor.Length == 65 && cursor[32] == '.'
            && cursor.Where(c => c != '.').All(char.IsAsciiHexDigit),
            "invalid_cursor");
        return cursor[..32];
    }

    private static string RandomId() =>
        Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    public void Dispose()
    {
        timer.Dispose();
        lock (sync)
        {
            disposed = true;
            foreach (var session in sessions.Values.ToArray()) { Finish(session, true); }
            foreach (var worker in workers) { worker.Instance.Dispose(); }
            workers.Clear();
            closed.Clear();
        }
    }

    private sealed class Worker(string context, string credentialStamp,
        IReadWorker instance)
    {
        public string Context { get; } = context;
        public string CredentialStamp { get; } = credentialStamp;
        public IReadWorker Instance { get; } = instance;
        public bool Busy { get; set; }
        public DateTimeOffset IdleSince { get; set; }
    }

    private sealed record Closed(ReadBatch Result, DateTimeOffset At);

    private sealed class Session(string id, ReadInput input,
        ReadContract contract, Worker worker, string companyLock, string slotLock,
        bool collection, string? window, DateTimeOffset deadline, DateTimeOffset now)
    {
        public string Id { get; } = id;
        public ReadInput Input { get; } = input;
        public ReadContract Contract { get; } = contract;
        public string ContractHash { get; } = ReadJson.Hash(contract);
        public Worker Worker { get; } = worker;
        public string CompanyLock { get; } = companyLock;
        public string SlotLock { get; } = slotLock;
        public bool Collection { get; } = collection;
        public string? Window { get; } = window;
        public DateTimeOffset Deadline { get; } = deadline;
        public DateTimeOffset LastTouch { get; set; } = now;
        public SemaphoreSlim Gate { get; } = new(1);
        public CancellationTokenSource Lifetime { get; } = new();
        public string Expected { get; set; } = id + "." + RandomId();
        public string? PreviousInput { get; set; }
        public ReadBatch? Pending { get; set; }
        public long? LastKey { get; set; }
        public long Sequence { get; set; }
        public long Count { get; set; }
        public bool Finished { get; set; }
    }
}
