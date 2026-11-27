using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServiceQueryEngine;

var settings = Settings.Load();
var store = new KnowledgeStore(Settings.StorePath);
var catalog = new CatalogStore(Settings.StorePath);
using var bridge = new ProjectBridge(settings);
var live = new LiveKnowledge(store, catalog, settings, bridge);
var engine = new Engine(store, settings, new HttpQueryTransport(), live);
using var reads = new ReadCoordinator(store, catalog, settings);

if (args.Length > 0)
{
    try
    {
        switch (args)
        {
            case ["import-read-contract", var file]:
                ReadAdministration.Import(store, file);
                break;
            case ["inspect-read-contract", var connection, var id]:
                Console.WriteLine(ReadJson.Write(await ReadAdministration.Inspect(
                    store, catalog, settings, connection, id)));
                break;
            case ["review-read-contract", var connection, var id]:
                await ReadAdministration.Review(store, catalog, settings, connection, id);
                break;
            case ["open-read-window", var connection, var id, var minutes]:
                Console.WriteLine(ReadJson.Write(ReadAdministration.OpenWindow(
                    store, settings, connection, id, int.Parse(minutes))));
                break;
            case ["close-read-window", var id]:
                ReadAdministration.CloseWindow(store, id);
                break;
            case ["import", var file, var operation, var kind]:
                Console.WriteLine(Json.Serialize(
                    Documentation.Import(engine, file, operation, kind)));
                break;
            case ["import-catalog", var file]:
                Documentation.ImportCatalog(store, file);
                break;
            case ["review-finding", var id, var target]:
                LocalReview.Finding(store, id, target);
                break;
            case ["review-operation", var id, var environment]:
                LocalReview.Operation(store, id, environment);
                break;
            case ["review-project-operation", var id, var contextKey]:
                LocalReview.ProjectOperation(store, id, contextKey);
                break;
            case ["resolve-project", var project, var company]:
                Console.WriteLine(Json.Serialize(await live.Resolve(
                    project, company, null, CancellationToken.None)));
                break;
            case ["catalog-pilot", var project, var company]:
                var selected = await live.Resolve(project, company, null,
                    CancellationToken.None);
                Guard.Require(selected.Context != null,
                    "selection_required", selected.Reason);
                Console.WriteLine(Json.Serialize(await live.Refresh(
                    selected.Context!, 1, false, null,
                    CancellationToken.None)));
                break;
            case ["approve-mutation", var id]:
                LocalReview.Approve(store, id);
                break;
            default:
                throw new EngineException("invalid_command",
            "Comando inválido.");
        }
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error is EngineException e
            ? e.Message : error is ReadFailure read ? read.Code
            : "Erro local; detalhes sensíveis omitidos.");
        Environment.ExitCode = 1;
    }
    return;
}

var builder = Host.CreateApplicationBuilder();
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o =>
    o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddSingleton(engine);
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(live);
builder.Services.AddSingleton(reads);
builder.Services.AddSingleton(new ReadPolicy(store, settings));
builder.Services.AddMcpServer().WithStdioServerTransport()
    .WithTools<QueryTools>().WithTools<CatalogTools>().WithTools<ReadTools>();
await builder.Build().RunAsync();
