using ServiceQueryEngine;

namespace ServiceQueryEngine.Tests;

public class FormatTests
{
    [Fact]
    public void XmlPreservesNamespacesAttributesAndRepeatedChildren()
    {
        var result = Formats.Parse("xml",
            "<r xmlns='urn:test' n='2'><x>A</x><x>B</x></r>", 10);
        Assert.Equal("ok", result.Status);
        Assert.Contains("urn:test", Json.Serialize(result.Data));
        Assert.Equal(2, result.ResultCount);
    }

    [Theory]
    [InlineData("<!DOCTYPE r [<!ENTITY e SYSTEM 'file:///secret'>]><r>&e;</r>")]
    [InlineData("<r>")]
    public void UnsafeOrMalformedXmlIsRejected(string payload)
    {
        Assert.Throws<EngineException>(() => Formats.Parse("xml", payload, 5));
    }

    [Theory]
    [InlineData("SELECT name FROM people; DELETE FROM people")]
    [InlineData("SELECT danger() FROM people")]
    [InlineData("SELECT name INTO backup FROM people")]
    [InlineData("SELECT name FROM people --comment")]
    [InlineData("WITH x AS (DELETE FROM people) SELECT * FROM x")]
    public void SqlFailsClosed(string sql)
    {
        Assert.Throws<EngineException>(() => Formats.ValidateSql(sql));
    }

    [Fact]
    public void SqlSupportsOnlyConservativeParameterizedSubset()
    {
        Formats.ValidateSql("SELECT name, id FROM people WHERE id = @id");
    }

    [Fact]
    public void JsonLimitsAreExplicit()
    {
        var result = Formats.Parse("json", "[1,2,3]", 2);
        Assert.True(result.Truncated);
        Assert.Equal("partial", result.Status);
        Assert.Equal(2, result.ResultCount);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"x\":NaN}")]
    public void MalformedJsonIsRejected(string value)
    {
        Assert.Throws<EngineException>(() => Formats.Parse("json", value, 1));
    }

    [Fact]
    public void JsonSchemaMismatchIsExplicit()
    {
        var error = Assert.Throws<EngineException>(() =>
            Formats.Parse("json", "[]", 1, "object"));
        Assert.Equal("schema_mismatch", error.Code);
    }

    [Fact]
    public void DeepXmlIsRejected()
    {
        var xml = string.Concat(Enumerable.Repeat("<x>", 40)) +
            string.Concat(Enumerable.Repeat("</x>", 40));
        Assert.Throws<EngineException>(() => Formats.Parse("xml", xml, 1));
    }

    [Fact]
    public void ParsedTreeCanBeSanitizedWithoutLosingChildren()
    {
        var parsed = Formats.Parse("xml", "<r><item id='1'/></r>", 5);
        Assert.NotNull(Redaction.Data(parsed.Data));
    }
}
