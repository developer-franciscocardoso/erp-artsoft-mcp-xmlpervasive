using ModelContextProtocol.Client;
using ServiceQueryEngine;

namespace ServiceQueryEngine.Tests;

public sealed class McpTests
{
    [Fact]
    public async Task StdioDiscoversAllToolsAndReturnsStructuredResults()
    {
        var path = Path.Combine(Path.GetTempPath(),
            "sqe-mcp-" + Guid.NewGuid().ToString("N") + ".db");
        using var timeout = new CancellationTokenSource(
            TimeSpan.FromSeconds(30));
        try
        {
            var transport = new StdioClientTransport(new()
            {
                Command = "dotnet",
                Arguments = [typeof(Engine).Assembly.Location],
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["SQE_DATABASE"] = path,
                    ["SQE_CONFIG"] = ""
                },
                Name = "service-query-engine-test"
            });
            await using var client = await McpClient.CreateAsync(transport,
                cancellationToken: timeout.Token);
            var tools = await client.ListToolsAsync(
                cancellationToken: timeout.Token);
            Assert.Contains(tools, t => t.Name == "resolve_project_context");
            Assert.Contains(tools, t => t.Name == "refresh_catalog");
            Assert.Contains(tools, t => t.Name == "get_catalog_documentation");
            Assert.Contains(tools, t => t.Name == "read_page");
            Assert.Contains(tools, t => t.Name == "suggest_read_sql");
            Assert.Contains(tools, t => t.Name == "begin_read");
            Assert.Contains(tools, t => t.Name == "read_batch");
            Assert.Contains(tools, t => t.Name == "close_read");
            Assert.All(tools, t => Assert.NotNull(t.ProtocolTool.OutputSchema));
            var response = await client.CallToolAsync("search_documentation",
                new Dictionary<string, object?> { ["query"] = "fixture" },
                cancellationToken: timeout.Token);
            Assert.NotNull(response.StructuredContent);
            Assert.Contains("resultCount",
            response.StructuredContent!.Value.GetRawText());
            var blocked = await client.CallToolAsync("execute_query",
                new Dictionary<string, object?>
                {
                    ["input"] = new QueryInput("unknown", "test", [])
                }, cancellationToken: timeout.Token);
            Assert.Contains("unknown_operation",
                blocked.StructuredContent!.Value.GetRawText());
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                File.Delete(path + suffix);
            }
        }
    }
}
