using System.Text.Json;
using ServiceQueryEngine;

namespace ServiceQueryEngine.Tests;

public sealed class ReadSessionTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(),
        "sqe-reads-" + Guid.NewGuid().ToString("N"), "knowledge.db");
    private readonly KnowledgeStore store;
    private readonly CatalogStore catalog;
    private readonly Settings settings;
    private readonly FakeFactory factory = new();
    private readonly TestClock clock = new();
    private readonly ReadCoordinator reads;
    private readonly ProjectContext context;
    private readonly ReadContract contract = OdbcReadTests.Contract();

    public ReadSessionTests()
    {
        store = new(path);
        catalog = new(path);
        settings = new() { Reads = new()
        {
            Connections = new() { ["demo"] = new()
            {
                Dsn = "DEMO2026", Company = "DEMO", Year = 2026,
                Enabled = true, UsernameVariable = "UNUSED_USER",
                PasswordVariable = "UNUSED_PASSWORD"
            } }
        } };
        reads = new(store, catalog, settings, factory, clock);
        context = reads.Resolve("demo");
        store.Put("read_contract", contract.Id, contract);
    }

    private void Review()
    {
        store.Put("evidence", "equivalence", new Evidence("equivalence",
            contract.Id, "fixture", FindingStatus.VERIFIED, "fixture", "",
            "hash", DateTimeOffset.UtcNow));
        store.Put("read_review", context.Key + ":" + contract.Id,
            new ReadReview(context.Key, contract.Id, ReadJson.Hash(contract),
                "human", DateTimeOffset.UtcNow,
                ReadPolicy.EvidenceHash(store, contract)));
    }

    private ReadInput Input() => new(context, contract.Id, new()
    { ["client"] = JsonSerializer.SerializeToElement(42) });

    [Fact]
    public async Task UnreviewedContractsNeverStartAWorker()
    {
        var error = await Assert.ThrowsAsync<ReadFailure>(() =>
            reads.Begin(Input(), false, null, CancellationToken.None));
        Assert.Equal("read_review_required", error.Code);
        Assert.Equal(0, factory.Created);
    }

    [Fact]
    public async Task CompleteCollectionRequiresConfirmedWindow()
    {
        Review();
        var error = await Assert.ThrowsAsync<ReadFailure>(() =>
            reads.Begin(Input(), true, null, CancellationToken.None));
        Assert.Equal("consistency_required", error.Code);
        Assert.Equal(0, factory.Created);
    }

    [Fact]
    public async Task UnacknowledgedBatchIsReplayedAndFinalAckCloses()
    {
        Review();
        var opened = await reads.Begin(Input(), false, null,
            CancellationToken.None);
        var first = await reads.Fetch(context, opened.Cursor!,
            CancellationToken.None);
        var replay = await reads.Fetch(context, opened.Cursor!,
            CancellationToken.None);
        Assert.Equal(first.Hash, replay.Hash);
        Assert.Equal(first.Cursor, replay.Cursor);
        Assert.Equal(1, factory.Worker.Calls);
        Assert.Equal("awaiting_ack", first.State);
        var final = await reads.Fetch(context, first.Cursor!,
            CancellationToken.None);
        Assert.Equal("completed", final.State);
        Assert.Empty(final.Rows);
        Assert.Equal(1, final.TotalRows);
    }

    [Fact]
    public async Task CursorCannotCrossCompanyBoundaries()
    {
        Review();
        var opened = await reads.Begin(Input(), false, null,
            CancellationToken.None);
        await Assert.ThrowsAsync<ReadFailure>(() => reads.Fetch(
            context with { Company = "other" }, opened.Cursor!,
            CancellationToken.None));
        Assert.Equal(0, factory.Worker.Calls);
    }

    [Fact]
    public async Task ContractChangesInvalidatePendingData()
    {
        Review();
        var opened = await reads.Begin(Input(), false, null,
            CancellationToken.None);
        await reads.Fetch(context, opened.Cursor!, CancellationToken.None);
        store.Put("read_contract", contract.Id,
            contract with { SchemaHash = new string('b', 64) }, true);
        await Assert.ThrowsAsync<ReadFailure>(() => reads.Fetch(context,
            opened.Cursor!, CancellationToken.None));
    }

    [Fact]
    public async Task ChangedEvidenceInvalidatesExistingReview()
    {
        Review();
        var evidence = store.Get<Evidence>("evidence", "equivalence")!;
        store.Put("evidence", "equivalence", evidence with
            { Content = "changed", Hash = "different" }, true);
        await Assert.ThrowsAsync<ReadFailure>(() => reads.Begin(Input(),
            false, null, CancellationToken.None));
        Assert.Equal(0, factory.Created);
    }

    [Fact]
    public async Task PageCursorCannotChangeFilters()
    {
        Review();
        var batch = await reads.Page(Input(), null, CancellationToken.None);
        var changed = Input() with { Parameters = new()
            { ["client"] = JsonSerializer.SerializeToElement(99) } };
        var error = await Assert.ThrowsAsync<ReadFailure>(() =>
            reads.Page(changed, batch.Cursor!, CancellationToken.None));
        Assert.Equal("cursor_query_mismatch", error.Code);
    }

    [Fact]
    public async Task MultipleBatchesVisitEachIdentityExactlyOnce()
    {
        Review();
        factory.Worker.RowCount = 3;
        var opened = await reads.Begin(Input() with { Limit = 1 }, false,
            null, CancellationToken.None);
        var cursor = opened.Cursor!;
        var ids = new List<long>();
        for (var i = 0; i < 3; i++)
        {
            var batch = await reads.Fetch(context, cursor, CancellationToken.None);
            ids.AddRange(batch.Rows.Select(r => r["id"].GetInt64()));
            cursor = batch.Cursor!;
        }
        Assert.Equal([1L, 2L, 3L], ids);
        var final = await reads.Fetch(context, cursor, CancellationToken.None);
        Assert.Equal("completed", final.State);
        Assert.Equal(3, final.TotalRows);
    }

    [Fact]
    public async Task RevokedWindowDiscardsPendingBatch()
    {
        Review();
        store.Put("read_window", "window", new ReadWindow("window", context.Key,
            ReadJson.Hash(contract), "human", clock.GetUtcNow(),
            clock.GetUtcNow().AddMinutes(10)));
        var opened = await reads.Begin(Input(), true, "window",
            CancellationToken.None);
        await reads.Fetch(context, opened.Cursor!, CancellationToken.None);
        ReadAdministration.CloseWindow(store, "window");
        clock.Advance(TimeSpan.FromSeconds(1));
        var error = await Assert.ThrowsAsync<ReadFailure>(() => reads.Fetch(
            context, opened.Cursor!, CancellationToken.None));
        Assert.Equal("consistency_required", error.Code);
    }

    [Fact]
    public async Task IdleSessionExpiresAndCannotResume()
    {
        Review();
        var opened = await reads.Begin(Input(), false, null,
            CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(61));
        await Assert.ThrowsAsync<ReadFailure>(() => reads.Fetch(context,
            opened.Cursor!, CancellationToken.None));
        Assert.Equal(0, factory.Worker.Calls);
    }

    [Fact]
    public async Task FailedWorkerInvalidatesSessionInsteadOfRetrying()
    {
        Review();
        factory.Worker.Handler = (_, _) => throw new ReadFailure("read_timeout");
        var opened = await reads.Begin(Input(), false, null,
            CancellationToken.None);
        var first = await Assert.ThrowsAsync<ReadFailure>(() => reads.Fetch(
            context, opened.Cursor!, CancellationToken.None));
        Assert.Equal("read_timeout", first.Code);
        var retry = await Assert.ThrowsAsync<ReadFailure>(() => reads.Fetch(
            context, opened.Cursor!, CancellationToken.None));
        Assert.Equal("read_session_expired", retry.Code);
        Assert.Equal(1, factory.Worker.Calls);
    }

    [Fact]
    public async Task BatchQueueIsBoundedAndReplayDoesNotReread()
    {
        Review();
        var arrived = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<ReadWorkerReply>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Worker.Handler = (_, _) => { arrived.SetResult(); return release.Task; };
        var opened = await reads.Begin(Input(), false, null,
            CancellationToken.None);
        var active = reads.Fetch(context, opened.Cursor!, CancellationToken.None);
        await arrived.Task;
        var waiting = Enumerable.Range(0, 20).Select(_ => reads.Fetch(context,
            opened.Cursor!, CancellationToken.None)).ToArray();
        var error = await Assert.ThrowsAsync<ReadFailure>(() => reads.Fetch(
            context, opened.Cursor!, CancellationToken.None));
        Assert.Equal("read_queue_full", error.Code);
        release.SetResult(factory.Worker.Reply(new("read")));
        var batch = await active;
        Assert.All(await Task.WhenAll(waiting), r => Assert.Equal(batch.Hash, r.Hash));
        Assert.Equal(1, factory.Worker.Calls);
        var acknowledgements = Enumerable.Range(0, 20).Select(_ =>
            Task.Run(() => reads.Fetch(context, batch.Cursor!,
                CancellationToken.None)));
        Assert.All(await Task.WhenAll(acknowledgements), r =>
            Assert.Equal("completed", r.State));
    }

    [Fact]
    public async Task AnotherCoordinatorCannotReadTheSameCompanyConcurrently()
    {
        Review();
        var opened = await reads.Begin(Input(), false, null,
            CancellationToken.None);
        using var other = new ReadCoordinator(store, new CatalogStore(path),
            settings, new FakeFactory());
        using var cancellation = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            other.Begin(Input(), false, null, cancellation.Token));
        await reads.Close(context, opened.Session, CancellationToken.None);
        var available = await other.Begin(Input(), false, null, CancellationToken.None);
        Assert.Equal("opened", available.State);
    }

    [Fact]
    public async Task CloseCancelsAnInFlightReadAndReleasesAdmission()
    {
        Review();
        var arrived = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Worker.Handler = async (_, token) =>
        {
            arrived.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("unreachable");
        };
        var opened = await reads.Begin(Input(), false, null,
            CancellationToken.None);
        var active = reads.Fetch(context, opened.Cursor!, CancellationToken.None);
        await arrived.Task;
        var result = await reads.Close(context, opened.Session, CancellationToken.None);
        Assert.Equal("cancelled", result.State);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active);
        factory.Worker.Handler = null;
        var next = await reads.Begin(Input(), false, null, CancellationToken.None);
        Assert.Equal("opened", next.State);
    }

    public void Dispose()
    {
        reads.Dispose();
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }

    private sealed class FakeFactory : IReadWorkerFactory
    {
        public int Created { get; private set; }
        public FakeWorker Worker { get; } = new();
        public IReadWorker Create(ReadConnection connection)
        {
            Created++;
            return Worker;
        }
    }

    private sealed class FakeWorker : IReadWorker
    {
        public int Calls { get; private set; }
        public int RowCount { get; set; } = 1;
        public Func<ReadWorkerRequest, CancellationToken,
            Task<ReadWorkerReply>>? Handler { get; set; }
        public Task<ReadWorkerReply> Call(ReadWorkerRequest request,
            CancellationToken token)
        {
            Calls++;
            return Handler?.Invoke(request, token) ?? Task.FromResult(Reply(request));
        }
        public ReadWorkerReply Reply(ReadWorkerRequest request)
        {
            var rows = Enumerable.Range(1, RowCount)
                .Where(i => request.After == null || i > request.After)
                .Take(request.Limit + 1).Select(i =>
                    new Dictionary<string, object?>
                    { ["id"] = (long)i, ["article"] = "fixture" });
            var chunk = ReadRows.Pack(rows, "id", request.Limit,
                after: request.After);
            return new(true, chunk, OdbcReadTests.Contract().SchemaHash);
        }
        public void Dispose() { }
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan elapsed) => now += elapsed;
    }
}
