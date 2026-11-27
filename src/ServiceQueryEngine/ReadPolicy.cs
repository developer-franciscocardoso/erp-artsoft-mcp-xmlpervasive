using System.Text.Json;

namespace ServiceQueryEngine;

public sealed record ReadInput(ProjectContext Context, string Contract,
    Dictionary<string, JsonElement> Parameters, int Limit = 100);
public sealed record ReadReview(string ContextKey, string Contract,
    string ContractHash, string Reviewer, DateTimeOffset ReviewedAt,
    string EvidenceHash);
public sealed record ReadWindow(string Id, string ContextKey,
    string ContractHash, string Reviewer, DateTimeOffset StartsAt,
    DateTimeOffset ExpiresAt);
public sealed record ReadBatch(string Session, string? Cursor,
    string State, long Sequence, Dictionary<string, JsonElement>[] Rows,
    string Hash, bool Complete, long TotalRows, ProjectContext Context,
    string ContractHash, string Consistency, double DurationMs = 0);

public sealed class ReadPolicy(KnowledgeStore store, Settings settings)
{
    private readonly string configurationStamp = ConfigurationStamp();

    private static string ConfigurationStamp()
    {
        var path = Environment.GetEnvironmentVariable("SQE_CONFIG");
        return string.IsNullOrEmpty(path) ? "none"
            : File.Exists(path) ? ReadJson.Hash(File.ReadAllText(path)) : "missing";
    }

    public ProjectContext Resolve(string name)
    {
        ReadJson.Require(ConfigurationStamp() == configurationStamp,
            "configuration_changed_restart_required");
        ReadJson.Require(settings.Reads.Connections.TryGetValue(name,
            out var connection) && connection.Enabled, "connection_disabled");
        var config = connection!;
        ReadJson.Require(config.Environment is "test" or "production"
            && config.Year is >= 1900 and <= 9999
            && config.Company.Length is > 0 and <= 128
            && config.Dsn.Length is > 0 and <= 128,
            "invalid_read_connection");
        var revision = ReadJson.Hash(new
        {
            config, settings.Reads.WorkerPath,
            worker = WorkerStamp(settings.Reads.WorkerPath),
            username = ReadJson.Hash(Environment.GetEnvironmentVariable(
                config.UsernameVariable)),
            target = ReadIdentity.TargetStamp(config.Dsn)
        });
        return new("odbc:" + name, config.Company, config.Year,
            config.Environment, revision);
    }

    private static string WorkerStamp(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory)) { return "missing"; }
        var files = new[] { path, Path.Combine(directory,
            "ServiceQueryEngine.OdbcWorker.dll") };
        return ReadJson.Hash(files.Select(p =>
        {
            var file = new FileInfo(p);
            return file.Exists ? file.Length + ":" + file.LastWriteTimeUtc.Ticks
                : "missing";
        }).ToArray());
    }

    public ReadConnection Connection(ProjectContext context)
    {
        ReadJson.Require(context.Project.StartsWith("odbc:",
            StringComparison.Ordinal), "invalid_read_context");
        var name = context.Project[5..];
        ReadJson.Require(Resolve(name) == context, "context_changed");
        return settings.Reads.Connections[name];
    }

    public ReadContract Check(ReadInput input)
    {
        _ = Connection(input.Context);
        var contract = store.Get<ReadContract>("read_contract", input.Contract)
            ?? throw new ReadFailure("unknown_read_contract");
        ReadSql.Validate(contract);
        var review = store.Get<ReadReview>("read_review",
            input.Context.Key + ":" + contract.Id);
        ReadJson.Require(review != null
            && review.ContextKey == input.Context.Key
            && review.Contract == contract.Id
            && review.ContractHash == ReadJson.Hash(contract)
            && review.EvidenceHash == EvidenceHash(store, contract)
            && !string.IsNullOrWhiteSpace(review.Reviewer),
            "read_review_required");
        ReadJson.Require(contract.EvidenceIds.All(id =>
            store.Get<Evidence>("evidence", id)?.Status
                == FindingStatus.VERIFIED && store.Conflicts(id).Length == 0),
            "unverified_evidence");
        _ = ReadSql.Compile(contract, input.Parameters, input.Limit, null);
        return contract;
    }

    public static string EvidenceHash(KnowledgeStore store, ReadContract contract) =>
        ReadJson.Hash(contract.EvidenceIds.Select(id =>
            store.Get<Evidence>("evidence", id)).ToArray());

    public DateTimeOffset Window(ProjectContext context, ReadContract contract,
        string? id, DateTimeOffset now)
    {
        var window = id == null ? null
            : store.Get<ReadWindow>("read_window", id);
        ReadJson.Require(window != null && window.ContextKey == context.Key
            && window.ContractHash == ReadJson.Hash(contract)
            && window.StartsAt <= now && window.ExpiresAt > now
            && !string.IsNullOrWhiteSpace(window.Reviewer),
            "consistency_required");
        return window!.ExpiresAt;
    }
}
