using System.Diagnostics;

namespace ServiceQueryEngine;

public interface IReadWorker : IDisposable
{
    Task<ReadWorkerReply> Call(ReadWorkerRequest request,
        CancellationToken token);
}

public interface IReadWorkerFactory
{
    IReadWorker Create(ReadConnection connection);
}

public sealed class ReadWorkerFactory(ReadSettings settings) : IReadWorkerFactory
{
    public IReadWorker Create(ReadConnection connection) =>
        new ReadWorkerProcess(settings.WorkerPath, connection);
}

public sealed class ReadWorkerProcess(string path, ReadConnection connection)
    : IReadWorker
{
    private Process? process;
    private ReadProcessLimit? limit;

    public async Task<ReadWorkerReply> Call(ReadWorkerRequest request,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(request.Timeout));
        try
        {
            if (process == null)
            {
                Start();
                var opened = await Exchange(new("open", connection),
                    timeout.Token);
                ReadJson.Require(opened.Success,
                    opened.Error ?? "worker_open_failed");
            }
            var reply = await Exchange(request, timeout.Token);
            ReadJson.Require(reply.Success, reply.Error ?? "worker_error");
            return reply;
        }
        catch (OperationCanceledException)
        {
            Dispose();
            throw new ReadFailure(token.IsCancellationRequested
                ? "read_cancelled" : "read_timeout");
        }
        catch (ReadFailure) { Dispose(); throw; }
        catch { Dispose(); throw new ReadFailure("worker_unavailable"); }
    }

    private void Start()
    {
        ReadJson.Require(OperatingSystem.IsWindows()
            && Path.IsPathFullyQualified(path) && File.Exists(path),
            "worker_not_installed");
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(path)!
        };
        process = Process.Start(info)
            ?? throw new ReadFailure("worker_start");
        limit = new ReadProcessLimit(process);
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
    }

    private async Task<ReadWorkerReply> Exchange(ReadWorkerRequest request,
        CancellationToken token)
    {
        await ReadWire.Send(process!.StandardInput.BaseStream, request, token);
        return await ReadWire.Receive<ReadWorkerReply>(
            process.StandardOutput.BaseStream, token);
    }

    public void Dispose()
    {
        limit?.Dispose();
        limit = null;
        if (process == null) { return; }
        try { if (!process.HasExited) { process.Kill(true); } }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); process = null; }
    }
}
