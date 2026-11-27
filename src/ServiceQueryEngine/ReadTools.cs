using System.ComponentModel;
using ModelContextProtocol.Server;

namespace ServiceQueryEngine;

[McpServerToolType]
public sealed class ReadTools(Engine engine, ReadCoordinator reads,
    Settings settings, ReadPolicy policy)
{
    [McpServerTool(Name = "suggest_read_sql", UseStructuredContent = true,
        ReadOnly = true)]
    [Description("Mostrar o SQL parametrizado da primeira página de um " +
        "contrato ODBC revisto. A linha extra permite detetar continuação.")]
    public Task<Result> Suggest(ReadInput input) => Call("suggest_read_sql", () =>
    {
        var contract = policy.Check(input);
        var plan = ReadSql.Compile(contract, input.Parameters, input.Limit, null);
        return Task.FromResult(new Result
        {
            Context = input.Context, VerificationStatus = "reviewed_read_contract",
            Data = new
            {
                contract.Id, plan.Sql, input.Limit,
                Parameters = contract.Filters
                    .Where(f => input.Parameters.ContainsKey(f.Name))
                    .Select(f => new { f.Name, f.Type }).ToArray()
            }
        });
    });

    [McpServerTool(Name = "list_read_connections", UseStructuredContent = true,
        ReadOnly = true)]
    [Description("Listar contextos ODBC explicitamente configurados, sem " +
        "credenciais e sem consultar o ERP.")]
    public Task<Result> List() => Call("list_read_connections", () =>
        Task.FromResult(new Result
        {
            Data = settings.Reads.Connections.Where(p => p.Value.Enabled)
                .Select(p => reads.Resolve(p.Key)).ToArray()
        }));

    [McpServerTool(Name = "read_page", UseStructuredContent = true,
        ReadOnly = true)]
    [Description("Ler página ODBC de contrato revisto. Repetir o cursor de " +
        "entrada repete o lote; enviar o cursor devolvido confirma o anterior. " +
        "Não garante uma fotografia global entre páginas.")]
    public Task<Result> Page(ReadInput input, CancellationToken token,
        string? cursor = null) => Call("read_page", async () =>
            ResultFor(await reads.Page(input, cursor, token)));

    [McpServerTool(Name = "begin_read", UseStructuredContent = true,
        ReadOnly = true)]
    [Description("Abrir recolha integral de contrato revisto numa janela " +
        "sem alterações confirmada localmente. Não aceita uma simples " +
        "declaração do agente como prova de consistência.")]
    public Task<Result> Begin(ReadInput input, string window,
        CancellationToken token) => Call("begin_read", async () =>
            ResultFor(await reads.Begin(input, true, window, token)));

    [McpServerTool(Name = "read_batch", UseStructuredContent = true,
        ReadOnly = true)]
    [Description("Receber lote ou repetir lote não confirmado. O cursor " +
        "de saída confirma o lote anterior. A confirmação do último lote " +
        "devolve completed e liberta a sessão.")]
    public Task<Result> Batch(ProjectContext context, string cursor,
        CancellationToken token) => Call("read_batch", async () =>
            ResultFor(await reads.Fetch(context, cursor, token)));

    [McpServerTool(Name = "close_read", UseStructuredContent = true,
        ReadOnly = true)]
    [Description("Cancelar a sessão de leitura e libertar os recursos. " +
        "Os dados já recebidos não representam uma recolha completa.")]
    public Task<Result> Close(ProjectContext context, string session,
        CancellationToken token) => Call("close_read", async () =>
            ResultFor(await reads.Close(context, session, token)));

    private static Result ResultFor(ReadBatch batch) => new()
    {
        Context = batch.Context, Status = batch.State, Data = batch,
        ResultCount = batch.Rows.Length,
        VerificationStatus = "reviewed_read_contract"
    };

    private Task<Result> Call(string action, Func<Task<Result>> operation) =>
        engine.Call(action, async () =>
        {
            try { return await operation(); }
            catch (ReadFailure error)
            {
                throw new EngineException(error.Code,
                    "Leitura não concluída: " + error.Code + ".");
            }
        });
}
