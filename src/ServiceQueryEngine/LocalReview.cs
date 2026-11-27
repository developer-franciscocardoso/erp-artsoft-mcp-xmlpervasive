namespace ServiceQueryEngine;

public static class LocalReview
{
    public static void ProjectOperation(KnowledgeStore store, string id,
        string contextKey)
    {
        var context = store.Get<ProjectContext>("project_context", contextKey);
        var op = store.Get<Operation>("operation", id);
        Guard.Require(context != null && op is
            { Status: FindingStatus.VERIFIED, Kind: OperationKind.ReadOnly,
                Knowledge: not null },
            "unverified_operation", "Contexto ou contrato não revisto.");
        Guard.Require((op!.Environments ?? []).Contains(context!.Environment)
            && op.EvidenceIds.Length > 0 && op.EvidenceIds.All(e =>
                store.Get<Evidence>("evidence", e)?.Status
                    == FindingStatus.VERIFIED
                && store.Conflicts(e).Length == 0),
            "unverified_evidence", "Ambiente/evidências não revistos.");
        var reason = Confirm(new { context, op });
        var review = new ProjectOperationReview(contextKey, id,
            Redaction.Hash(Json.Serialize(op)), Environment.UserName);
        store.Put("project_review", contextKey + ":" + id, review, true);
        store.Put("project_review_history", Guid.NewGuid().ToString("N"),
            new { review, reason, timestamp = DateTimeOffset.UtcNow });
        store.Audit("human_project_review", id, context.Environment,
            "verified");
    }

    private static string Confirm(object details)
    {
        Guard.Require(!Console.IsInputRedirected, "interactive_review_required",
            "Abra uma consola humana interativa para rever este pedido.");
        Console.WriteLine(Json.Serialize(details));
        Console.WriteLine("Motivo da revisão:");
        var reason = Guard.Text(Console.ReadLine(), 2000);
        Console.WriteLine("Escreva APROVAR para confirmar os dados " +
            "apresentados:");
        Guard.Require(Console.ReadLine() == "APROVAR", "review_cancelled",
            "Revisão cancelada.");
        return Redaction.Clean(reason);
    }

    public static void Finding(KnowledgeStore store, string id, string target)
    {
        Guard.Require(Enum.TryParse<FindingStatus>(target, out var status)
            && Enum.IsDefined(status), "invalid_status", "Estado inválido.");
        var evidence = store.Get<Evidence>("evidence", id);
        Guard.Require(evidence != null, "not_found", "Evidência inexistente.");
        var conflicts = store.Conflicts(id);
        var reason = Confirm(new { evidence, conflicts, target });
        var review = new Review(Guid.NewGuid().ToString("N"), id,
            Redaction.Hash(Json.Serialize(evidence)), status,
            Environment.UserName, reason, conflicts,
            DateTimeOffset.UtcNow.AddMinutes(10));
        store.Put("review", review.Id, review);
        store.Audit("human_review", evidence!.Operation, "local", target);
        Console.WriteLine(Json.Serialize(review));
    }

    public static void Approve(KnowledgeStore store, string id)
    {
        var approval = store.Get<Approval>("approval", id);
        Guard.Require(approval is { State: "pending" } &&
            approval.ExpiresAt > DateTimeOffset.UtcNow, "approval_expired",
            "Pedido inexistente, expirado ou já revisto.");
        var snapshot = ApprovalSnapshot(store, approval!);
        var reason = Confirm(new { approval, snapshot });
        store.Put("approval", id, approval! with
        {
            State = "approved",
            Approver = Environment.UserName
        }, true);
        store.Put("approval_review", id, new
        {
            reason,
            reviewer = Environment.UserName,
            timestamp = DateTimeOffset.UtcNow
        });
        store.Audit("human_approval", approval!.Operation,
            approval.Environment, "approved", approval.PayloadHash);
    }

    public static MutationSnapshot ApprovalSnapshot(KnowledgeStore store,
        Approval approval)
    {
        var snapshot = store.Get<MutationSnapshot>("approval_request",
            approval.Id);
        Guard.Require(snapshot != null
            && snapshot.Query.Operation == approval.Operation
            && snapshot.Query.Environment == approval.Environment
            && QueryGenerator.PayloadHash(snapshot.Payload, snapshot.Query) ==
                approval.PayloadHash
            && Redaction.Hash(Json.Serialize(snapshot.Endpoint)) ==
                approval.EnvironmentHash,
            "approval_mismatch",
            "O conteúdo apresentado não corresponde ao pedido.");
        return snapshot!;
    }

    public static void Operation(KnowledgeStore store, string id,
        string environment)
    {
        Guard.Environment(environment);
        var op = store.Get<Operation>("operation", id);
        Guard.Require(op != null && op.Kind != OperationKind.Unknown &&
            op.Template != null && op.EvidenceIds.Length > 0,
            "unknown_schema",
            "Contrato incompleto ou classificação desconhecida.");
        var evidence = op!.EvidenceIds.Select(e =>
            store.Get<Evidence>("evidence", e)).ToArray();
        Guard.Require(evidence.All(e => e?.Status == FindingStatus.VERIFIED &&
            store.Conflicts(e.Id).Length == 0), "unverified_evidence",
            "Evidência precisa de revisão e não pode ter conflitos.");
        var reason = Confirm(new { op, environment, evidence });
        store.Put("operation_review", Guid.NewGuid().ToString("N"), new
        {
            op,
            environment,
            reason,
            reviewer = Environment.UserName,
            timestamp = DateTimeOffset.UtcNow
        });
        store.Put("operation", id, op with
        {
            Status = FindingStatus.VERIFIED,
            Environments = (op.Environments ?? []).Append(environment)
                .Distinct().ToArray()
        }, true);
        store.Audit("operation_review", id, environment, "verified");
    }
}
