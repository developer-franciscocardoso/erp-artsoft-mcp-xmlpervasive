using System.Diagnostics;
using ServiceQueryEngine;
using Xunit.Abstractions;
using Microsoft.Data.Sqlite;

namespace ServiceQueryEngine.Tests;

public sealed class CatalogTests(ITestOutputHelper output) : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(),
        "sqe-catalog-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly ProjectContext context =
        new("p", "a", 2026, "test", "v1");

    [Fact]
    public void VersionsPreserveHistoryAndInvalidateDependentExamples()
    {
        var store = new CatalogStore(path);
        store.Save(context, "table", "Employee", "<a/>", ["e1"]);
        store.SaveExample(context, "query", ["Employee"], "passed", "e2");
        store.Save(context, "table", "Employee", "<b/>", ["e3"]);
        Assert.Equal(2, store.History(context.Key, "table", "Employee")
            .Length);
        Assert.Equal("revalidation_required",
            store.Examples(context.Key).Single().TestStatus);
        Assert.Empty(store.Search(context with { Company = "b" },
            "Employee", 20, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void FailedRefreshPreservesContentButMarksItUncertain()
    {
        var store = new CatalogStore(path);
        store.Save(context, "table", "Employee", "<a/>", ["e1"]);
        store.Invalidate(context.Key, "table", "Employee", "unavailable");
        var item = store.Get(context.Key, "table", "Employee")!;
        Assert.Equal("<a />", item.Content);
        Assert.Equal("unavailable", item.State);
    }

    [Fact]
    public void ExistingEvidenceSurvivesMigrationAndReopening()
    {
        var legacy = new KnowledgeStore(path);
        legacy.Put("evidence", "old", new { claim = "legacy" });
        _ = new CatalogStore(path);
        _ = new KnowledgeStore(path);
        Assert.NotNull(legacy.Get<object>("evidence", "old"));
        var store = new CatalogStore(path);
        store.Save(context, "table", "Employee", "<a/>", ["e1"]);
        Assert.NotNull(store.Get(context.Key, "table", "Employee"));
    }

    [Fact]
    public async Task ActiveOwnerCannotBeReplacedEvenAfterLeaseTimeout()
    {
        var first = new CatalogStore(path);
        var second = new CatalogStore(path);
        Assert.True(first.Acquire(context.Key, "first",
            TimeSpan.FromMilliseconds(1)));
        await Task.Delay(20);
        try
        {
            Assert.False(second.Acquire(context.Key, "second",
                TimeSpan.FromSeconds(1)));
            first.Release(context.Key, "wrong-owner");
            Assert.False(second.Acquire(context.Key, "second",
                TimeSpan.FromSeconds(1)));
        }
        finally { first.Release(context.Key, "first"); }
        Assert.True(second.Acquire(context.Key, "second",
            TimeSpan.FromSeconds(1)));
        second.Release(context.Key, "second");
    }

    [Fact]
    public void FutureDatabaseVersionIsNotSilentlyDowngraded()
    {
        _ = new KnowledgeStore(path);
        using var db = new SqliteConnection("Data Source=" + path
            + ";Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA user_version=99";
        command.ExecuteNonQuery();
        Assert.Throws<EngineException>(() => new CatalogStore(path));
        command.CommandText = "PRAGMA user_version";
        Assert.Equal(99L, command.ExecuteScalar());
    }

    [Theory]
    [InlineData("<r errcnt='1'><i/></r>")]
    [InlineData("<r><error>failure</error></r>")]
    [InlineData("<r truncated='true'><i/></r>")]
    public void FunctionalErrorsAndPartialResponsesNeverPass(string xml)
    {
        Assert.Throws<EngineException>(() =>
            ResponseChecks.Check(xml, "r", new("query")));
    }

    [Fact]
    public void EmptyResultCannotSatisfyRequiredRows()
    {
        Assert.Throws<EngineException>(() => ResponseChecks.Check(
            "<r/>", "r", new("query", MinimumRows: 1)));
    }

    [Fact]
    public void MissingExpectedFieldsFailEvenWithValidXml()
    {
        Assert.Throws<EngineException>(() => ResponseChecks.Check(
            "<r><i/></r>", "r", new("query",
                RequiredPaths: ["/r/i/@code"])));
    }

    [Fact]
    public void TenThousandEntriesSearchLocallyWithinBudget()
    {
        var store = new CatalogStore(path);
        store.SaveBatch(context, Enumerable.Range(0, 10000).Select(i =>
            new CatalogWrite("field", "field" + i,
                "<field name='field" + i + "'>admission date</field>",
                ["fixture"])).ToArray());
        var times = new List<double>();
        for (var i = 0; i < 30; i++)
        {
            var watch = Stopwatch.StartNew();
            var result = store.Search(context, "admission", 20,
                TimeSpan.FromHours(1));
            times.Add(watch.Elapsed.TotalMilliseconds);
            Assert.Equal(20, result.Length);
        }
        times.Sort();
        output.WriteLine("Local search: 10000 entries, 30 samples, p95="
            + times[28].ToString("F2") + " ms");
        Assert.True(times[28] < 200, "p95=" + times[28] + " ms");
    }

    public void Dispose()
    {
        if (Directory.Exists(path + ".locks"))
        {
            Directory.Delete(path + ".locks", true);
        }
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            File.Delete(path + suffix);
        }
    }
}
