using System.Diagnostics;
using ServiceQueryEngine;

using var input = Console.OpenStandardInput();
using var output = Console.OpenStandardOutput();
using var database = new OdbcReader();
while (true)
{
    ReadWorkerRequest request;
    try
    {
        request = await ReadWire.Receive<ReadWorkerRequest>(input,
            CancellationToken.None);
    }
    catch (EndOfStreamException) { break; }
    catch { Environment.ExitCode = 1; break; }
    var watch = Stopwatch.StartNew();
    ReadWorkerReply reply;
    try { reply = database.Execute(request); }
    catch (ReadFailure error)
    {
        reply = new(false, Error: error.Code);
    }
    catch (System.Data.Odbc.OdbcException)
    {
        reply = new(false, Error: "odbc_error");
    }
    catch { reply = new(false, Error: "worker_error"); }
    reply = reply with { DurationMs = watch.Elapsed.TotalMilliseconds };
    await ReadWire.Send(output, reply, CancellationToken.None);
    if (!reply.Success) { break; }
}
