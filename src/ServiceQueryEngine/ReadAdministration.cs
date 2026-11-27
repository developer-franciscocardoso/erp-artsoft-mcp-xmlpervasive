namespace ServiceQueryEngine;

public static class ReadAdministration
{
    public static void Import(KnowledgeStore store, string file)
    {
        var info = new FileInfo(file);
        ReadJson.Require(info.Exists && info.Length <= 65536, "contract_limit");
        var contract = ReadJson.Parse<ReadContract>(File.ReadAllText(file));
        ReadSql.Validate(contract);
        store.Put("read_contract", contract.Id, contract, true);
        store.Audit("read_contract_import", contract.Id, "local", "unreviewed");
    }

    public static async Task<ReadWorkerReply> Inspect(KnowledgeStore store,
        CatalogStore catalog, Settings settings, string connection, string contractId)
    {
        using var reads = new ReadCoordinator(store, catalog, settings);
        return await reads.Inspect(connection, contractId, CancellationToken.None);
    }

    public static async Task Review(KnowledgeStore store, CatalogStore catalog,
        Settings settings,
        string connection, string contractId)
    {
        var context = new ReadPolicy(store, settings).Resolve(connection);
        var contract = store.Get<ReadContract>("read_contract", contractId)
            ?? throw new ReadFailure("unknown_read_contract");
        ReadSql.Validate(contract);
        ReadJson.Require(contract.EvidenceIds.All(id =>
            store.Get<Evidence>("evidence", id)?.Status == FindingStatus.VERIFIED
            && store.Conflicts(id).Length == 0), "unverified_evidence");
        var evidenceHash = ReadPolicy.EvidenceHash(store, contract);
        var schema = await Inspect(store, catalog, settings, connection, contractId);
        ReadJson.Require(schema.SchemaHash == contract.SchemaHash, "schema_changed");
        Confirm(new { context, contract, schema },
            "Confirmar equivalência de valores, relações, filtros e cobertura; " +
            "chave única, não nula, indexada e estável; ausência de N+1.");
        ReadJson.Require(ReadPolicy.EvidenceHash(store, contract) == evidenceHash
            && new ReadPolicy(store, settings).Resolve(connection) == context
            && ReadJson.Hash(store.Get<ReadContract>("read_contract", contractId))
                == ReadJson.Hash(contract), "review_changed");
        store.Put("read_review", context.Key + ":" + contract.Id,
            new ReadReview(context.Key, contract.Id, ReadJson.Hash(contract),
                Environment.UserName, DateTimeOffset.UtcNow, evidenceHash), true);
        store.Audit("human_read_review", contract.Id, context.Environment,
            "verified");
    }

    public static ReadWindow OpenWindow(KnowledgeStore store, Settings settings,
        string connection, string contractId, int minutes)
    {
        ReadJson.Require(minutes >= 1
            && minutes <= settings.Reads.CollectionMinutes, "invalid_window");
        var context = new ReadPolicy(store, settings).Resolve(connection);
        var contract = store.Get<ReadContract>("read_contract", contractId)
            ?? throw new ReadFailure("unknown_read_contract");
        var review = store.Get<ReadReview>("read_review",
            context.Key + ":" + contract.Id);
        ReadJson.Require(review?.ContractHash == ReadJson.Hash(contract),
            "read_review_required");
        Confirm(new { context, contract.Id, minutes },
            "Confirmar que TODOS os escritores (ERP, Btrieve, integrações e " +
            "tarefas) estão suspensos para TODAS as tabelas do contrato até " +
            "ao fim da janela. Este comando não suspende nenhum escritor.");
        var now = DateTimeOffset.UtcNow;
        var window = new ReadWindow(Guid.NewGuid().ToString("N"), context.Key,
            ReadJson.Hash(contract), Environment.UserName, now,
            now.AddMinutes(minutes));
        store.Put("read_window", window.Id, window);
        store.Audit("human_read_window", contractId, context.Environment,
            "quiescent_window");
        return window;
    }

    public static void CloseWindow(KnowledgeStore store, string id)
    {
        var window = store.Get<ReadWindow>("read_window", id)
            ?? throw new ReadFailure("unknown_read_window");
        store.Put("read_window", id,
            window with { ExpiresAt = DateTimeOffset.UtcNow }, true);
    }

    private static void Confirm(object details, string statement)
    {
        ReadJson.Require(!Console.IsInputRedirected, "interactive_review_required");
        Console.WriteLine(ReadJson.Write(details));
        Console.WriteLine(statement);
        Console.WriteLine("Escreva APROVAR para confirmar:");
        ReadJson.Require(Console.ReadLine() == "APROVAR", "review_cancelled");
    }
}
