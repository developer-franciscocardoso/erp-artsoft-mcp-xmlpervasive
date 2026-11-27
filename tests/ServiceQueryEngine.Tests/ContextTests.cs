using ServiceQueryEngine;

namespace ServiceQueryEngine.Tests;

public sealed class ContextTests
{
    private static ConnectionInfo C(string code, int year = 2026,
        bool enabled = true) => new(code, code, year, enabled, "revision");

    [Fact]
    public void MultipleCompaniesNeverSelectFirst()
    {
        var result = ContextResolver.Resolve("p", "production",
            new([C("a"), C("b")], null), null, null, 2026);
        Assert.Equal("selection_required", result.Status);
        Assert.Null(result.Context);
        Assert.Equal(2, result.Candidates.Length);
    }

    [Fact]
    public void ExplicitCompanyOverridesDefaultAndUsesRequestedYear()
    {
        var result = ContextResolver.Resolve("p", "production",
            new([C("a"), C("b", 2025)], "a"), "b", 2025, 2026);
        Assert.Equal("b", result.Context!.Company);
        Assert.Equal(2025, result.Context.Year);
    }

    [Fact]
    public void UniqueCurrentYearIsSelectedWithoutParsingNames()
    {
        var result = ContextResolver.Resolve("p", "production",
            new([C("old2026", 2025), C("current")], null),
            null, null, 2026);
        Assert.Equal("current", result.Context!.Company);
    }

    [Theory]
    [InlineData(2025, true)]
    [InlineData(2026, false)]
    public void InvalidDefaultDoesNotSilentlySelectAnother(int year,
        bool enabled)
    {
        var result = ContextResolver.Resolve("p", "production",
            new([C("default", year, enabled), C("other")], "default"),
            null, null, 2026);
        Assert.Equal("selection_required", result.Status);
        Assert.Null(result.Context);
    }

    [Fact]
    public void NoCurrentYearDoesNotChooseHistoricalCompany()
    {
        var result = ContextResolver.Resolve("p", "production",
            new([C("historical", 2025)], null), null, null, 2026);
        Assert.Equal("selection_required", result.Status);
    }

    [Fact]
    public void ContextIdentityIncludesYearEnvironmentAndRevision()
    {
        var context = new ProjectContext("p", "a", 2026,
            "production", "revision");
        Assert.NotEqual(context.Key, (context with { Year = 2025 }).Key);
        Assert.NotEqual(context.Key,
            (context with { Environment = "test" }).Key);
        Assert.NotEqual(context.Key,
            (context with { Revision = "changed" }).Key);
    }

    [Fact]
    public void ExplicitCodeMatchesCaseWithoutChangingCanonicalIdentifier()
    {
        var result = ContextResolver.Resolve("p", "production",
            new([C("ep2026"), C("epe2026")], null), "EP2026", null, 2026);
        Assert.Equal("ep2026", result.Context!.Company);
    }
}
