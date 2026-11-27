using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ServiceQueryEngine;

public sealed record ReadColumn(string Name, string Table, string Column,
    string Type = "string", int DecimalPlaces = 0);
public sealed record ReadFilter(string Name, string Table, string Column,
    string Type, string Comparison = "eq", bool Required = true);
public sealed record ReadJoin(string Table, string Alias, string LeftTable,
    string LeftColumn, string RightColumn, string Kind = "left");
public sealed record ReadContract(string Id, string Table,
    ReadColumn[] Columns, string Key, ReadFilter[] Filters, ReadJoin[] Joins,
    string SchemaHash, string[] EvidenceIds);
public sealed record ReadConnection
{
    public string Dsn { get; init; } = "";
    public string Company { get; init; } = "";
    public int Year { get; init; }
    public string Environment { get; init; } = "test";
    public string UsernameVariable { get; init; } = "";
    public string PasswordVariable { get; init; } = "";
    public bool Enabled { get; init; }
}

public sealed record ReadSettings
{
    public string WorkerPath { get; init; } = Path.Combine(
        AppContext.BaseDirectory, "odbc-worker",
        "ServiceQueryEngine.OdbcWorker.exe");
    public int CollectionMinutes { get; init; } = 30;
    public Dictionary<string, ReadConnection> Connections { get; init; } = [];
}

public sealed record ReadValue(string Type, string? Value);
public sealed record ReadPlan(string Sql, ReadValue[] Values);
public sealed record ReadChunk(Dictionary<string, JsonElement>[] Rows,
    long? LastKey, bool Complete, string Hash, int Bytes);
public sealed record ReadWorkerRequest(string Action,
    ReadConnection? Connection = null, ReadContract? Contract = null,
    Dictionary<string, JsonElement>? Parameters = null, long? After = null,
    int Limit = 100, int Timeout = 5);
public sealed record ReadWorkerReply(bool Success, ReadChunk? Chunk = null,
    string? SchemaHash = null, string? Error = null,
    ReadSchemaColumn[]? Schema = null, double DurationMs = 0);
public sealed record ReadSchemaColumn(string Name, string Type, int Size,
    int Precision, int Scale, bool Nullable);

public sealed class ReadFailure(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public static class ReadJson
{
    public const int MaxBytes = 1_048_576;
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling =
            System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    public static string Write<T>(T value) =>
        JsonSerializer.Serialize(value, Options);
    public static T Parse<T>(string text) =>
        JsonSerializer.Deserialize<T>(text, Options)
        ?? throw new ReadFailure("invalid_input");
    public static string Hash<T>(T value) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(Write(value))));
    public static void Require(bool condition, string code)
    {
        if (!condition) { throw new ReadFailure(code); }
    }
}
