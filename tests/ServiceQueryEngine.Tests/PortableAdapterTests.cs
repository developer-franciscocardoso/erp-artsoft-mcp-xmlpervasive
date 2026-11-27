using ServiceQueryEngine;

namespace ServiceQueryEngine.Tests;

public sealed class PortableAdapterTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(),
        "sqe adapter " + Guid.NewGuid().ToString("N"));

    public PortableAdapterTests()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "adapter.php"), """
            <?php
            $revision = hash_file('sha256', __FILE__);
            while ($line = fgets(STDIN)) {
                $r = json_decode($line, true, flags: JSON_THROW_ON_ERROR);
                if ($r['action'] === 'list') {
                    $reply = ['success' => true, 'inventory' => [
                        'connections' => [['code' => 'demo', 'name' => 'Demo',
                            'year' => 2026, 'enabled' => true,
                            'revision' => $revision]], 'defaultCompany' => null]];
                } elseif ($r['revision'] !== $revision) {
                    $reply = ['success' => false, 'error' => 'context_changed'];
                } else {
                    $reply = ['success' => true, 'company' => 'demo',
                        'revision' => $revision, 'data' => '<result/>'];
                }
                echo json_encode($reply)."\n";
                flush();
            }
            """);
    }

    private ProjectSettings Configuration() => new()
    {
        Root = root, AdapterExecutable = "php",
        AdapterArguments = [Path.Combine(root, "adapter.php")],
        AdapterSourceFiles = ["adapter.php"], Environment = "test"
    };

    [Fact]
    public async Task CustomAdapterWorksWithoutLaravelAndPinsContext()
    {
        using var bridge = new ProjectBridge(new Settings
        {
            Projects = new() { ["portable"] = Configuration() }
        });
        var inventory = await bridge.List("portable", default);
        var context = new ProjectContext("portable", "demo", 2026,
            "test", inventory.Connections.Single().Revision);
        Assert.Equal("<result/>", await bridge.Read(context,
            "ArtDB/_DbTables", "<root/>", default));
        var error = await Assert.ThrowsAsync<EngineException>(() =>
            bridge.Read(context with { Company = "other" },
                "ArtDB/_DbTables", "<root/>", default));
        Assert.Equal("context_changed", error.Code);
    }

    [Fact]
    public async Task AdapterChangeRestartsProcessAndRejectsOldRevision()
    {
        using var bridge = new ProjectBridge(new Settings
        {
            Projects = new() { ["portable"] = Configuration() }
        });
        var before = await bridge.List("portable", default);
        var context = new ProjectContext("portable", "demo", 2026,
            "test", before.Connections.Single().Revision);
        File.AppendAllText(Path.Combine(root, "adapter.php"), "\n// change");
        var after = await bridge.List("portable", default);
        Assert.NotEqual(context.Revision,
            after.Connections.Single().Revision);
        var error = await Assert.ThrowsAsync<EngineException>(() =>
            bridge.Read(context, "ArtDB/_DbTables", "<root/>", default));
        Assert.Equal("context_changed", error.Code);
    }

    [Fact]
    public void BuiltInAdapterStillRequiresLaravel()
    {
        Assert.Throws<EngineException>(() =>
            new ProjectSettings { Root = root }.Validate());
    }

    [Fact]
    public void MissingAdapterSourcesFailBeforeStartingProcess()
    {
        var config = Configuration() with
        {
            AdapterSourceFiles = ["missing.php"]
        };
        Assert.Equal("invalid_adapter",
            Assert.Throws<EngineException>(() => config.Validate()).Code);
    }

    [Fact]
    public async Task ReplacedRegistrationCannotReuseOldContext()
    {
        var replacement = Path.Combine(root, "another project");
        Directory.CreateDirectory(replacement);
        File.Copy(Path.Combine(root, "adapter.php"),
            Path.Combine(replacement, "adapter.php"));
        var settings = new Settings
        {
            Projects = new() { ["portable"] = Configuration() }
        };
        ProjectContext context;
        using (var original = new ProjectBridge(settings))
        {
            var inventory = await original.List("portable", default);
            context = new("portable", "demo", 2026, "test",
                inventory.Connections.Single().Revision);
        }
        settings.Projects["portable"] = Configuration() with
        {
            Root = replacement,
            AdapterArguments = [Path.Combine(replacement, "adapter.php")]
        };
        using var changed = new ProjectBridge(settings);
        var current = await changed.List("portable", default);
        Assert.NotEqual(context.Revision,
            current.Connections.Single().Revision);
        var error = await Assert.ThrowsAsync<EngineException>(() =>
            changed.Read(context, "ArtDB/_DbTables", "<root/>", default));
        Assert.Equal("context_changed", error.Code);
    }

    [Fact]
    public void OfflineProjectPassesStructuralValidationOnly()
    {
        var config = Configuration() with
        {
            Root = Path.Combine(root, "offline")
        };
        config.Validate(checkFiles: false);
        Assert.Equal("invalid_project",
            Assert.Throws<EngineException>(() => config.Validate()).Code);
    }

    public void Dispose() => Directory.Delete(root, true);
}
