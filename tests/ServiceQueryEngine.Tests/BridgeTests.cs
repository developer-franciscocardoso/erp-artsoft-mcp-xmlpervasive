using ServiceQueryEngine;

namespace ServiceQueryEngine.Tests;

public sealed class BridgeTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(),
        "sqe-project-" + Guid.NewGuid().ToString("N"));

    public BridgeTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "vendor"));
        Directory.CreateDirectory(Path.Combine(root, "bootstrap"));
        File.WriteAllText(Path.Combine(root, "vendor", "autoload.php"),
            "<?php");
        File.WriteAllText(Path.Combine(root, "bootstrap", "app.php"), """
            <?php
            namespace App\Models {
                class XmlServiceConfiguration {
                    public $code = 'a'; public $name = 'Company A';
                    public $year = 2026; public $enabled = true;
                    static function query() { return new self; }
                    function get() { return $this; }
                    function all() { return [new self]; }
                    function getRawOriginal($key) {
                        return $key === 'password' ? 'secret-fixture'
                            : ($this->$key ?? 'value');
                    }
                }
            }
            namespace App\Services\ARTSOFT {
                class ArtsoftService {
                    private int $count = 0;
                    function __construct($company, $timeout) {}
                    function doRequest($service, $payload) {
                        $this->count++;
                        return ['success' => true, 'company' => 'a',
                            'data' => '<r count="'.$this->count.'"/>'];
                    }
                }
            }
            namespace {
                function config($key) {
                    return $key === 'template.xml_service_enabled';
                }
                return new class {
                    function make($class) { return $this; }
                    function bootstrap() {}
                };
            }
            """);
    }

    [Fact]
    public async Task RealWorkerPinsCompanyKeepsSessionAndHidesCredentials()
    {
        using var bridge = new ProjectBridge(new Settings
        {
            Projects = new() { ["fixture"] = new() { Root = root } }
        });
        var inventory = await bridge.List("fixture", default);
        Assert.DoesNotContain("secret-fixture", Json.Serialize(inventory));
        Assert.Null(inventory.DefaultCompany);
        var context = new ProjectContext("fixture", "a", 2026,
            "production", inventory.Connections.Single().Revision);
        Assert.Contains("count=\"1\"", await bridge.Read(context,
            "ArtDB/_DbTables", "<root/>", default));
        Assert.Contains("count=\"2\"", await bridge.Read(context,
            "ArtDB/_DbTables", "<root/>", default));
        var changed = await Assert.ThrowsAsync<EngineException>(() =>
            bridge.Read(context with { Company = "b" },
                "ArtDB/_DbTables", "<root/>", default));
        Assert.Equal("context_changed", changed.Code);
    }

    [Fact]
    public async Task WorkerRejectsUnlistedServices()
    {
        using var bridge = new ProjectBridge(new Settings
        {
            Projects = new() { ["fixture"] = new() { Root = root } }
        });
        var inventory = await bridge.List("fixture", default);
        var context = new ProjectContext("fixture", "a", 2026,
            "production", inventory.Connections.Single().Revision);
        var error = await Assert.ThrowsAsync<EngineException>(() =>
            bridge.Read(context, "DocFch/DocInsert", "<root/>", default));
        Assert.Equal("unsupported_service", error.Code);
    }

    [Fact]
    public async Task ApplicationChangeRestartsWorkerAndInvalidatesContext()
    {
        using var bridge = new ProjectBridge(new Settings
        {
            Projects = new() { ["fixture"] = new() { Root = root } }
        });
        var before = await bridge.List("fixture", default);
        var context = new ProjectContext("fixture", "a", 2026,
            "production", before.Connections.Single().Revision);
        File.AppendAllText(Path.Combine(root, "bootstrap", "app.php"),
            "\n// changed application\n");
        var after = await bridge.List("fixture", default);
        Assert.NotEqual(before.Connections.Single().Revision,
            after.Connections.Single().Revision);
        var error = await Assert.ThrowsAsync<EngineException>(() =>
            bridge.Read(context, "ArtDB/_DbTables", "<root/>", default));
        Assert.Equal("context_changed", error.Code);
    }

    public void Dispose() => Directory.Delete(root, true);
}
