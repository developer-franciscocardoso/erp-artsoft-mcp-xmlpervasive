using System.Text.Json;
using System.Text.Json.Serialization;

namespace ServiceQueryEngine;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize<T>(T value) =>
        JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string value) =>
        JsonSerializer.Deserialize<T>(value, Options)
        ?? throw new EngineException("invalid_input", "Dados em falta.");
}

public enum FindingStatus { VERIFIED, OBSERVED, INFERRED, UNKNOWN,
    CONTRADICTED }
public enum OperationKind { Unknown, ReadOnly, Mutation }

public sealed record ParameterSpec(
    string Name, string Type, bool Required = true, int MaxLength = 256);

public sealed record Operation(
    string Id, string Format, OperationKind Kind, FindingStatus Status,
    string? Template, ParameterSpec[] Parameters, string[] EvidenceIds,
    string Adapter = "none", string Method = "POST", string Path = "",
    string? ResponseRoot = null, string[]? Environments = null,
    string[]? Unknowns = null, KnowledgeContract? Knowledge = null);

public sealed record KnowledgeContract(string Role,
    string ItemPath = "/*/*", string? NameAttribute = null,
    string[]? Dependencies = null, string[]? RequiredPaths = null,
    int MinimumRows = 0, int MaximumRows = 1000,
    string[]? Synonyms = null);

public sealed record Evidence(
    string Id, string Operation, string Claim, FindingStatus Status,
    string Source, string Content, string Hash, DateTimeOffset Timestamp,
    string Environment = "local", string[]? Conflicts = null,
    string? TestResult = null);

public sealed record QueryInput(
    string Operation, string Environment,
    Dictionary<string, string> Parameters,
    ProjectContext? Context = null);

public sealed record ParseInput(
    string Format, string Payload, string Operation = "local",
    string Environment = "local", int Limit = 100,
    string? ExpectedRoot = null);

public sealed record ObservationInput(
    string Operation, string Claim, string Source, string Content,
    FindingStatus Status = FindingStatus.OBSERVED,
    string Environment = "local", string[]? Conflicts = null,
    string? TestResult = null);

public sealed record Experiment(
    string Id, QueryInput Query, string Hypothesis, string PayloadHash,
    string OperationHash, DateTimeOffset CreatedAt);

public sealed record Approval(
    string Id, string Operation, string Environment, string PayloadHash,
    string OperationHash, string EnvironmentHash, string State,
    string? Approver, DateTimeOffset ExpiresAt);

public sealed record MutationSnapshot(
    QueryInput Query, string Payload, EndpointSettings Endpoint);

public sealed record Review(
    string Id, string EvidenceId, string EvidenceHash, FindingStatus Target,
    string Reviewer, string Reason, string[] ResolvedConflicts,
    DateTimeOffset ExpiresAt);

public sealed record Issue(string Code, string Message);

public sealed record Result
{
    public ProjectContext? Context { get; init; }
    public Dictionary<string, string>? SchemaVersions { get; init; }
    public string? VerificationStatus { get; init; }
    public string Operation { get; init; } = "local";
    public string Environment { get; init; } = "local";
    public string Status { get; init; } = "ok";
    public long DurationMs { get; init; }
    public object? Data { get; init; }
    public object? ResponseSchema { get; init; }
    public Issue[] Errors { get; init; } = [];
    public string[] Warnings { get; init; } = [];
    public int ResultCount { get; init; }
    public bool Truncated { get; init; }
    public string[] EvidenceReferences { get; init; } = [];
    public string[] Unknowns { get; init; } = [];
}

public sealed class EngineException(string code, string message)
    : Exception(message)
{
    public string Code { get; } = code;
}

public static class Guard
{
    public static void Require(bool condition, string code, string message)
    {
        if (!condition) { throw new EngineException(code, message); }
    }

    public static string Text(string? text, int max = 4096)
    {
        Require(!string.IsNullOrWhiteSpace(text) && text.Length <= max,
            "invalid_input", "Texto vazio ou demasiado longo.");
        return text!;
    }

    public static void Environment(string value, bool local = false) =>
        Require(value is "test" or "production" || local && value == "local",
            "invalid_environment", "Ambiente inválido.");
}
