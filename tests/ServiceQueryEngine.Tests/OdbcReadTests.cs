using System.Text.Json;
using ServiceQueryEngine;

namespace ServiceQueryEngine.Tests;

public sealed class OdbcReadTests
{
    public static ReadContract Contract() => new(
        "negotiations", "STKRFT",
        [new("id", "r", "AI_StkRft", "int64"),
         new("article", "r", "CodCodigo", "string")], "id",
        [new("client", "r", "NrTerc", "int64")], [],
        new string('a', 64), ["equivalence"]);

    [Fact]
    public void QueryBindsValuesAndUsesKeysetRatherThanOffset()
    {
        var plan = ReadSql.Compile(Contract(), new()
        {
            ["client"] = JsonSerializer.SerializeToElement(42)
        }, 100, 1700);
        Assert.Contains("TOP 101", plan.Sql);
        Assert.Contains("\"AI_StkRft\" > ?", plan.Sql);
        Assert.DoesNotContain("OFFSET", plan.Sql);
        Assert.DoesNotContain("42", plan.Sql);
        Assert.Equal(["42", "1700"],
            plan.Values.Select(v => v.Value!).ToArray());
    }

    [Theory]
    [InlineData("STKRFT; DELETE FROM STKRFT")]
    [InlineData("STKRFT --")]
    public void SqlIdentifiersCannotContainStatements(string table)
    {
        Assert.Throws<ReadFailure>(() => ReadSql.Validate(
            Contract() with { Table = table }));
    }

    [Fact]
    public void UnknownParametersAndInvalidTypesAreRejected()
    {
        Assert.Throws<ReadFailure>(() => ReadSql.Compile(Contract(),
            new() { ["unknown"] = JsonSerializer.SerializeToElement(1) },
            100, null));
        Assert.Throws<ReadFailure>(() => ReadSql.Compile(Contract(),
            new() { ["client"] = JsonSerializer.SerializeToElement("1 OR 1=1") },
            100, null));
    }

    [Fact]
    public void SchemaFingerprintIncludesUnprojectedFilterColumns()
    {
        var sql = ReadSql.DependencySchemaSql(Contract());
        Assert.Contains("\"r\".\"NrTerc\"", sql);
        Assert.Contains("WHERE 1 = 0", sql);
        Assert.Single(ReadSql.Dependencies(Contract()));
    }

    [Fact]
    public void DecimalScalingIsExplicitAndNullsArePreserved()
    {
        var money = new ReadColumn("price", "r", "Price", "decimal", 2);
        Assert.Equal(12.34m, ReadRows.ConvertValue(1234, money));
        Assert.Null(ReadRows.ConvertValue(DBNull.Value, money));
        Assert.Equal(0m, ReadRows.ConvertValue(0, money));
        Assert.Throws<ReadFailure>(() => ReadRows.ConvertValue(20261118,
            new("date", "r", "Date", "date")));
    }

    [Fact]
    public void DecimalFiltersDoNotSilentlyInterpretCommaAsThousands()
    {
        var contract = Contract() with
        {
            Filters = [new("price", "r", "Price", "decimal")]
        };
        Assert.Throws<ReadFailure>(() => ReadSql.Compile(contract, new()
        {
            ["price"] = JsonSerializer.SerializeToElement("1,23")
        }, 100, null));
    }

    [Fact]
    public void BatchAcceptsExactUtf8ByteBoundary()
    {
        Dictionary<string, object?> row = new()
        { ["id"] = 1L, ["article"] = "ação" };
        var expected = System.Text.Encoding.UTF8.GetByteCount(
            ReadJson.Write(new[] { row }));
        var batch = ReadRows.Pack([row], "id", 1, expected);
        Assert.Single(batch.Rows);
        Assert.True(batch.Complete);
        Assert.Equal(expected, batch.Bytes);
    }

    [Fact]
    public void BatchByteCountMatchesSerializedRows()
    {
        var rows = Enumerable.Range(1, 3).Select(i =>
            new Dictionary<string, object?> { ["id"] = (long)i });
        var batch = ReadRows.Pack(rows, "id", 3);
        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(
            ReadJson.Write(batch.Rows)), batch.Bytes);
    }

    [Fact]
    public void BatchStopsAtByteLimitWithoutLosingTheNextRow()
    {
        var rows = Enumerable.Range(1, 5).Select(i =>
            new Dictionary<string, object?>
            { ["id"] = (long)i, ["article"] = new string('x', 100) });
        var batch = ReadRows.Pack(rows, "id", 5, 300);
        Assert.Equal(2, batch.Rows.Length);
        Assert.False(batch.Complete);
        Assert.Equal(2, batch.LastKey);
    }

    [Fact]
    public void DuplicateKeysAndOversizedRowsFailWithoutTruncation()
    {
        Dictionary<string, object?> row = new()
        { ["id"] = 1L, ["article"] = "data" };
        Assert.Throws<ReadFailure>(() =>
            ReadRows.Pack([row, row], "id", 100, 1024));
        Assert.Throws<ReadFailure>(() =>
            ReadRows.Pack([row], "id", 100, 5));
    }

    [Fact]
    public async Task WireRejectsOversizedFramesBeforeAllocatingPayload()
    {
        using var input = new MemoryStream(BitConverter.GetBytes(
            ReadJson.MaxBytes + 1));
        await Assert.ThrowsAsync<ReadFailure>(() =>
            ReadWire.Receive<ReadWorkerReply>(input,
                CancellationToken.None));
    }

    [Fact]
    public async Task WirePreservesUnicodeAndFrameBoundaries()
    {
        using var stream = new MemoryStream();
        await ReadWire.Send(stream, new ReadWorkerReply(false,
            Error: "ação"), CancellationToken.None);
        await ReadWire.Send(stream, new ReadWorkerReply(true),
            CancellationToken.None);
        stream.Position = 0;
        Assert.Equal("ação", (await ReadWire.Receive<ReadWorkerReply>(
            stream, CancellationToken.None)).Error);
        Assert.True((await ReadWire.Receive<ReadWorkerReply>(
            stream, CancellationToken.None)).Success);
    }
}
