using System.Diagnostics;

namespace ServiceQueryEngine;

public sealed record BridgeReply(bool Success,
    ConnectionInventory? Inventory = null, string? Company = null,
    string? Revision = null, string? Data = null, string? Error = null,
    bool Transient = false);

public interface IProjectBridge
{
    Task<ConnectionInventory> List(string project, CancellationToken token);
    Task<string> Read(ProjectContext context, string service, string payload,
        CancellationToken token);
}

public sealed class ProjectBridge(Settings settings) : IProjectBridge,
    IDisposable
{
    private readonly Dictionary<string, Process> processes = [];
    private readonly Dictionary<string, string> stamps = [];
    private readonly SemaphoreSlim gate = new(1);

    public async Task<ConnectionInventory> List(string project,
        CancellationToken token)
    {
        var prefix = RevisionPrefix(project);
        var reply = await Call(project, new { action = "list" }, token);
        var inventory = reply.Inventory ?? throw new EngineException(
            "bridge_protocol", "Inventário em falta.");
        Guard.Require(prefix == RevisionPrefix(project), "context_changed",
            "Project registration or source changed during inventory.");
        return inventory with
        {
            Connections = inventory.Connections.Select(connection =>
                connection with { Revision = prefix + connection.Revision })
                .ToArray()
        };
    }

    public async Task<string> Read(ProjectContext context, string service,
        string payload, CancellationToken token)
    {
        var prefix = RevisionPrefix(context.Project);
        Guard.Require(context.Revision.StartsWith(prefix,
            StringComparison.Ordinal), "context_changed",
            "Project registration or source changed; resolve again.");
        var revision = context.Revision[prefix.Length..];
        var reply = await Call(context.Project, new
        {
            action = "read", company = context.Company,
            year = context.Year, revision, service,
            payload, timeout = settings.TimeoutSeconds
        }, token);
        Guard.Require(reply.Company == context.Company
            && reply.Revision == revision
            && prefix == RevisionPrefix(context.Project), "context_changed",
            "A resposta não corresponde ao contexto selecionado.");
        return reply.Data ?? throw new EngineException(
            "bridge_protocol", "Resposta em falta.");
    }

    private string RevisionPrefix(string project)
    {
        Guard.Require(settings.Projects.TryGetValue(project, out var config),
            "unknown_project", "Register the project before using it.");
        config!.Validate();
        return SourceStamp(config) + ":";
    }

    private async Task<BridgeReply> Call(string project, object message,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource
            .CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds + 5));
        await gate.WaitAsync(timeout.Token);
        try
        {
            var process = Start(project);
            await process.StandardInput.WriteLineAsync(
                Json.Serialize(message).AsMemory(), timeout.Token);
            await process.StandardInput.FlushAsync(timeout.Token);
            var line = await ReadBounded(process.StandardOutput,
                timeout.Token);
            var reply = Json.Read<BridgeReply>(line);
            Guard.Require(reply.Success, reply.Transient
                ? "transient_read" : reply.Error ?? "bridge_error",
                "O adaptador recusou ou não concluiu a operação.");
            return reply;
        }
        catch
        {
            Stop(project);
            throw;
        }
        finally { gate.Release(); }
    }

    private Process Start(string project)
    {
        Guard.Require(settings.Projects.TryGetValue(project, out var config),
            "unknown_project", "Registe o projeto antes de o utilizar.");
        config!.Validate();
        var stamp = SourceStamp(config);
        if (processes.TryGetValue(project, out var existing)
            && !existing.HasExited && stamps.GetValueOrDefault(project)
                == stamp) { return existing; }
        Stop(project);
        var info = new ProcessStartInfo(
            config.AdapterExecutable ?? config.PhpExecutable)
        {
            WorkingDirectory = config.Root, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (config.AdapterExecutable == null)
        {
            info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,
                "bridge", "project.php"));
            info.ArgumentList.Add(config.Root);
            info.ArgumentList.Add(config.DefaultCompanyConfigKey ?? "");
        }
        else
        {
            foreach (var argument in config.AdapterArguments)
            {
                info.ArgumentList.Add(argument);
            }
        }
        var process = Process.Start(info) ?? throw new EngineException(
            "bridge_start", "Não foi possível iniciar o adaptador.");
        // Drain without persisting potentially sensitive application logs.
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        processes[project] = process;
        stamps[project] = stamp;
        return process;
    }

    private static string SourceStamp(ProjectSettings settings)
    {
        var root = settings.Root;
        string[] paths = ["bootstrap/app.php", "bootstrap/cache/config.php",
            "app/Services/ARTSOFT/ArtsoftService.php",
            "app/Services/ARTSOFT/ArtsoftConnector.php",
            "app/Models/XmlServiceConfiguration.php"];
        var files = paths.Select(p => Path.Combine(root, p))
            .Concat(settings.AdapterSourceFiles.Select(p =>
                Path.GetFullPath(p, root)));
        var config = Path.Combine(root, "config");
        if (Directory.Exists(config))
        {
            files = files.Concat(Directory.GetFiles(config, "*.php"));
        }
        var hashes = files.Order().Select(p => File.Exists(p)
            ? Redaction.Hash(File.ReadAllText(p)) : "missing");
        var env = new FileInfo(Path.Combine(root, ".env"));
        return Redaction.Hash(Json.Serialize(settings) + "|"
            + string.Join('|', hashes) + "|"
            + (env.Exists ? env.LastWriteTimeUtc.Ticks + ":" + env.Length
                : "missing"));
    }

    private static async Task<string> ReadBounded(StreamReader reader,
        CancellationToken token)
    {
        var text = new System.Text.StringBuilder();
        var buffer = new char[1];
        while (await reader.ReadAsync(buffer, token) != 0)
        {
            if (buffer[0] == '\n') { return text.ToString(); }
            text.Append(buffer[0]);
            Guard.Require(text.Length <= Formats.MaxBytes * 8,
                "response_limit", "Resposta do adaptador demasiado grande.");
        }
        throw new EngineException("bridge_closed", "Adaptador terminou.");
    }

    private void Stop(string project)
    {
        if (!processes.Remove(project, out var process)) { return; }
        stamps.Remove(project);
        try { if (!process.HasExited) { process.Kill(true); } }
        finally { process.Dispose(); }
    }

    public void Dispose()
    {
        foreach (var project in processes.Keys.ToArray()) { Stop(project); }
        gate.Dispose();
    }
}
