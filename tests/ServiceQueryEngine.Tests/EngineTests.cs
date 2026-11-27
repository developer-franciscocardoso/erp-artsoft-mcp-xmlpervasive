using Microsoft.Data.Sqlite;
using ServiceQueryEngine;

namespace ServiceQueryEngine.Tests;

public sealed class EngineTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(),
        "sqe-test-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly KnowledgeStore store;
    private readonly FakeTransport transport = new();
    private readonly Settings settings;
    private readonly Engine engine;

    public EngineTests()
    {
        store = new KnowledgeStore(path);
        settings = new Settings
        {
            MutationsEnabled = true,
            TimeoutSeconds = 1,
            Environments = new()
            {
                ["test"] = new EndpointSettings
                {
                    Adapter = "artsoft",
                    Enabled = true,
                    BaseUrl = "http://127.0.0.1:1"
                }
            }
        };
        engine = new Engine(store, settings, transport);
        store.Put("evidence", "synthetic", new Evidence("synthetic", "fixture",
            "Synthetic fixture only", FindingStatus.VERIFIED, "fixture",
            "<r/>", Redaction.Hash("<r/>"), DateTimeOffset.UtcNow));
        store.Put("operation", "read", Op("read", OperationKind.ReadOnly));
        store.Put("operation", "write", Op("write", OperationKind.Mutation));
    }

    private static Operation Op(string id, OperationKind kind) => new(
        id, "xml", kind, FindingStatus.VERIFIED,
        "<r id=\"{{id}}\"/>", [new("id", "string")], ["synthetic"],
        "artsoft", "POST", "fixture", "r", ["test"]);

    private static QueryInput Input(string op = "read", string value = "1") =>
        new(op, "test", new() { ["id"] = value });

    private Task<Result> Execute(QueryInput input, string? approval = null) =>
        engine.Call("test", () => engine.Execute(input, approval, default));

    [Fact]
    public async Task UnknownOperationsNeverReachTransport()
    {
        var result = await Execute(Input("unknown"));
        Assert.Equal("unknown_operation", result.Errors.Single().Code);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public void CatalogImportCannotGrantVerificationOrPersistSecrets()
    {
        var catalog = path + ".json";
        try
        {
            File.WriteAllText(catalog, Json.Serialize(new[]
            {
                Op("imported", OperationKind.ReadOnly)
            }));
            Documentation.ImportCatalog(store, catalog);
            var imported = store.Get<Operation>("operation", "imported")!;
            Assert.Equal(FindingStatus.OBSERVED, imported.Status);
            Assert.Empty(imported.Environments!);
            File.WriteAllText(catalog, Json.Serialize(new[]
            {
                Op("secret", OperationKind.ReadOnly) with
                {
                    Template = "<r password='sensitive-value'/>"
                }
            }));
            Assert.Throws<EngineException>(() =>
                Documentation.ImportCatalog(store, catalog));
            Assert.Null(store.Get<Operation>("operation", "secret"));
        }
        finally { File.Delete(catalog); }
    }

    [Fact]
    public async Task ObservedOperationsCannotExecute()
    {
        store.Put("operation", "read", Op("read", OperationKind.ReadOnly) with
        {
            Status = FindingStatus.OBSERVED
        }, true);
        var result = await Execute(Input());
        Assert.Equal("unverified_operation", result.Errors.Single().Code);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public void GenerationEscapesValuesAndRejectsExtraParameters()
    {
        var input = Input(value: "\"><evil/>");
        var result = engine.Generate(input);
        Assert.Contains("&lt;evil/&gt;", Json.Serialize(result.Data)
            .Replace("\\u0026", "&"));
        input.Parameters["undocumented"] = "x";
        Assert.Throws<EngineException>(() => engine.Generate(input));
    }

    [Fact]
    public async Task VerifiedReadProducesEvidenceButNeverAutoPromotesIt()
    {
        var result = await Execute(Input());
        Assert.Equal("ok", result.Status);
        Assert.Equal(1, transport.Calls);
        var evidence = store.Get<Evidence>("evidence",
            result.EvidenceReferences.Last());
        Assert.Equal(FindingStatus.OBSERVED, evidence!.Status);
    }

    [Fact]
    public async Task DefaultSettingsBlockMutations()
    {
        var locked = new Engine(store, settings with
        {
            MutationsEnabled = false
        }, transport);
        var result = await locked.Call("test", () =>
            locked.RequestApproval(Input("write")));
        Assert.Equal("mutations_disabled", result.Errors.Single().Code);
    }

    private Approval Approved()
    {
        var pending = Assert.IsType<Approval>(
            engine.RequestApproval(Input("write")).Data);
        var approved = pending with { State = "approved",
            Approver = "fixture" };
        store.Put("approval", approved.Id, approved, true);
        return approved;
    }

    [Fact]
    public void ApprovalDisplaysExactPayloadAndRejectsChangedSnapshot()
    {
        var pending = Assert.IsType<Approval>(
            engine.RequestApproval(Input("write")).Data);
        var snapshot = LocalReview.ApprovalSnapshot(store, pending);
        Assert.Equal("<r id=\"1\"/>", snapshot.Payload);
        store.Put("approval_request", pending.Id,
            snapshot with { Payload = "<r id=\"2\"/>" }, true);
        Assert.Throws<EngineException>(() =>
            LocalReview.ApprovalSnapshot(store, pending));
    }

    [Fact]
    public async Task HttpGetParametersAreRejectedInsteadOfDiscarded()
    {
        store.Put("operation", "http", Op("http", OperationKind.ReadOnly) with
        {
            Adapter = "http",
            Format = "json",
            Method = "GET",
            Template = "{\"id\":\"{{id}}\"}",
            ResponseRoot = "object"
        });
        Assert.Equal("unsupported_get_parameters",
            (await Execute(Input("http"))).Errors.Single().Code);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task PendingApprovalDoesNotAuthorizeMutation()
    {
        var pending = Assert.IsType<Approval>(
            engine.RequestApproval(Input("write")).Data);
        var result = await Execute(Input("write"), pending.Id);
        Assert.Equal("approval_required", result.Errors.Single().Code);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task ChangedPayloadIsRejectedAndApprovalIsSingleUse()
    {
        var approved = Approved();
        var changed = await Execute(Input("write", "2"), approved.Id);
        Assert.Equal("approval_mismatch", changed.Errors.Single().Code);
        Assert.Equal("ok", (await Execute(Input("write"), approved.Id)).Status);
        var replay = await Execute(Input("write"), approved.Id);
        Assert.Equal("already_consumed", replay.Errors.Single().Code);
        Assert.Equal(1, transport.Calls);
    }

    [Fact]
    public async Task ConcurrentApprovalUseDispatchesOnlyOnce()
    {
        var approved = Approved();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            Task.Run(() => Execute(Input("write"), approved.Id))));
        Assert.Single(results, r => r.Status == "ok");
        Assert.Equal(1, transport.Calls);
    }

    [Fact]
    public async Task ExpiredAndDifferentEnvironmentApprovalsAreRejected()
    {
        var approved = Approved();
        store.Put("approval", approved.Id, approved with
        {
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        }, true);
        Assert.Equal("approval_required", (await Execute(
            Input("write"), approved.Id)).Errors.Single().Code);
        Assert.Equal("unverified_environment", (await Execute(
            Input() with { Environment = "production" })).Errors.Single().Code);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task TimeoutMutationIsUncertainAndNeverRetried()
    {
        var approved = Approved();
        transport.Delay = true;
        var result = await Execute(Input("write"), approved.Id);
        Assert.Equal("uncertain", result.Status);
        await Execute(Input("write"), approved.Id);
        Assert.Equal(1, transport.Calls);
    }

    [Fact]
    public async Task ReadTimeoutAndMalformedResponsesAreExplicit()
    {
        transport.Delay = true;
        Assert.Equal("timeout", (await Execute(Input())).Status);
        transport.Delay = false;
        transport.Body = "<r>";
        Assert.Equal("malformed_xml",
            (await Execute(Input())).Errors.Single().Code);
        transport.Body = "<unexpected/>";
        Assert.Equal("schema_mismatch",
            (await Execute(Input())).Errors.Single().Code);
        transport.Body = "<r><error>synthetic failure</error></r>";
        var failed = await Execute(Input());
        Assert.Equal("service_error", failed.Errors.Single().Code);
        Assert.NotEmpty(failed.EvidenceReferences);
    }

    [Fact]
    public async Task ConflictingEvidenceImmediatelyBlocksVerifiedOperation()
    {
        engine.Record(new ObservationInput("read", "Conflict", "fixture",
            "Contradictory fixture", Conflicts: ["synthetic"]));
        Assert.Equal("unverified_evidence",
            (await Execute(Input())).Errors.Single().Code);
        Assert.Single(store.Conflicts("synthetic"));
    }

    [Fact]
    public void PromotionRequiresBoundHumanReviewAndPreservesHistory()
    {
        var evidence = Assert.IsType<Evidence>(engine.Record(
            new("read", "Observation", "fixture", "<r/>")).Data);
        Assert.Throws<EngineException>(() => engine.Promote(evidence.Id,
            "fake"));
        var review = new Review("review", evidence.Id,
            Redaction.Hash(Json.Serialize(evidence)), FindingStatus.VERIFIED,
            "fixture-human", "Synthetic review", [],
            DateTimeOffset.UtcNow.AddMinutes(5));
        store.Put("review", review.Id, review);
        engine.Promote(evidence.Id, review.Id);
        Assert.Equal(FindingStatus.VERIFIED,
            store.Get<Evidence>("evidence", evidence.Id)!.Status);
        Assert.Single(store.Search<Evidence>("evidence_history", evidence.Id));
        Assert.Throws<EngineException>(() => engine.Record(new("read",
            "Unreviewed", "fixture", "x", FindingStatus.VERIFIED)));
    }

    [Fact]
    public void NewConflictInvalidatesExistingReview()
    {
        var evidence = Assert.IsType<Evidence>(engine.Record(
            new("read", "Observation", "fixture", "<r/>")).Data);
        store.Put("review", "review", new Review("review", evidence.Id,
            Redaction.Hash(Json.Serialize(evidence)), FindingStatus.VERIFIED,
            "fixture-human", "Reason", [],
            DateTimeOffset.UtcNow.AddMinutes(5)));
        engine.Record(new("read", "Conflict", "fixture", "other",
            Conflicts: [evidence.Id]));
        Assert.Throws<EngineException>(() => engine.Promote(evidence.Id,
            "review"));
    }

    [Theory]
    [InlineData("{\"password\":\"sensitive-value\"}")]
    [InlineData("<r password='sensitive-value'/>")]
    [InlineData("<password>sensitive-value</password>")]
    [InlineData("Authorization: Bearer sensitive-value")]
    [InlineData("<x:password xmlns:x='urn:x'>sensitive-value</x:password>")]
    [InlineData("{\"pass\\u0077ord\":\"sensitive-value\"}")]
    [InlineData("<r><!-- password=\"sensitive-value\" --></r>")]
    [InlineData("<r><?debug password=\"sensitive-value\"?></r>")]
    public async Task SecretValuesNeverReachEvidenceOrAudit(string value)
    {
        var result = await engine.Call("record", () => engine.Record(
            new("read", "Test", "fixture", value)));
        Assert.DoesNotContain("sensitive-value", Json.Serialize(result));
        using var connection = new SqliteConnection(
            "Data Source=" + path + ";Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT group_concat(body) FROM records";
        Assert.DoesNotContain("sensitive-value",
            command.ExecuteScalar()!.ToString());
        command.CommandText = "SELECT COUNT(*) FROM audit";
        Assert.True((long)command.ExecuteScalar()! > 0);
    }

    [Theory]
    [InlineData("json", "[\"Bearer sensitive-value\"]")]
    [InlineData("json", "\"Bearer sensitive-value\"")]
    [InlineData("xml", "<r>Bearer sensitive-value</r>")]
    public void ParsedScalarSecretsAreRedacted(string format, string value)
    {
        var result = engine.Parse(new(format, value));
        Assert.DoesNotContain("sensitive-value", Json.Serialize(result));
    }

    [Fact]
    public async Task OldConflictsCannotBeHiddenByNewerRecords()
    {
        engine.Record(new("read", "Conflict", "fixture", "other",
            Conflicts: ["synthetic"]));
        using var connection = new SqliteConnection(
            "Data Source=" + path + ";Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            WITH RECURSIVE n(x) AS (
                SELECT 1 UNION ALL SELECT x+1 FROM n WHERE x<10001)
            INSERT INTO records SELECT 'evidence','filler-'||x,
                '{"conflicts":[]}', '2099-01-01' FROM n
            """;
        command.ExecuteNonQuery();
        Assert.Equal("unverified_evidence",
            (await Execute(Input())).Errors.Single().Code);
    }

    [Fact]
    public async Task ExperimentCannotBypassPolicyAndRunsOnlyOnce()
    {
        var proposal = Assert.IsType<Experiment>(engine.Propose(Input(),
            "Test").Data);
        Assert.Equal("ok", (await engine.RunExperiment(proposal.Id,
            default)).Status);
        await Assert.ThrowsAsync<EngineException>(() =>
            engine.RunExperiment(proposal.Id, default));
        Assert.Throws<EngineException>(() => engine.Propose(
            Input() with { Environment = "production" }, "Test"));
    }

    public void Dispose()
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            File.Delete(path + suffix);
        }
    }

    private sealed class FakeTransport : IQueryTransport
    {
        public int Calls;
        public bool Delay;
        public string Body = "<r><item id='1'/></r>";

        public async Task<TransportResponse> SendAsync(Operation operation,
            string payload, EndpointSettings endpoint, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            if (Delay) { await Task.Delay(Timeout.Infinite, token); }
            return new TransportResponse(Body, "xml");
        }
    }
}
