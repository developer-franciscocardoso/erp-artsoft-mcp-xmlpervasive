namespace ServiceQueryEngine;

public sealed record ProjectOperationReview(string ContextKey,
    string Operation, string OperationHash, string Reviewer);

public sealed class ProjectReadPolicy(KnowledgeStore store)
{
    public Operation Check(ProjectContext context, string operation)
    {
        var op = store.Get<Operation>("operation", operation);
        Guard.Require(op != null, "unknown_operation",
            "Operação desconhecida; execução bloqueada.");
        Guard.Require(op!.Status == FindingStatus.VERIFIED
            && op.Kind == OperationKind.ReadOnly
            && (op.Environments ?? []).Contains(context.Environment),
            "unverified_operation", "Leitura não revista neste ambiente.");
        Guard.Require(op.EvidenceIds.Length > 0
            && op.EvidenceIds.All(Verified), "unverified_evidence",
            "Evidência não revista ou com conflitos.");
        Guard.Require(op.Adapter == "artsoft" && op.Format == "xml"
            && op.Method == "POST" && op.ResponseRoot != null
            && op.Path is "ArtDB/_DbTables" or "ArtDB/_TblDesc"
                or "Queries/Query", "unsupported_service",
            "Serviço sem suporte no adaptador do projeto.");
        Guard.Require(op.Knowledge is not null, "unknown_assertions",
            "Faltam as condições de aceitação e descoberta.");
        var review = store.Get<ProjectOperationReview>("project_review",
            context.Key + ":" + op.Id);
        Guard.Require(review != null && review.ContextKey == context.Key
            && review.Operation == op.Id && review.Reviewer.Length > 0
            && review.OperationHash == Redaction.Hash(Json.Serialize(op)),
            "project_review_required",
            "Contrato ainda não revisto para esta ligação e configuração.");
        return op;
    }

    private bool Verified(string id) =>
        store.Get<Evidence>("evidence", id)?.Status == FindingStatus.VERIFIED
        && store.Conflicts(id).Length == 0;
}
