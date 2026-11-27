using System.Text.RegularExpressions;

namespace ServiceQueryEngine;

public sealed class ExecutionPolicy(KnowledgeStore store, Settings settings)
{
    public EndpointSettings Check(Operation op, QueryInput input, bool mutation)
    {
        Guard.Environment(input.Environment);
        Guard.Require(op.Status == FindingStatus.VERIFIED,
            "unverified_operation",
            "Operação não verificada; execução bloqueada.");
        Guard.Require(op.Kind == (mutation ? OperationKind.Mutation
            : OperationKind.ReadOnly), "operation_classification",
            "A classificação não permite esta execução.");
        Guard.Require(!mutation || settings.MutationsEnabled,
            "mutations_disabled",
            "Mutações desativadas na configuração local.");
        Guard.Require((op.Environments ?? []).Contains(input.Environment),
            "unverified_environment",
            "Operação não revista para este ambiente.");
        Guard.Require(op.EvidenceIds.Length > 0 && op.EvidenceIds.All(Verified),
            "unverified_evidence",
            "Evidência não verificada ou com conflitos.");
        Guard.Require(op.Adapter is "artsoft" or "http",
            "unsupported_adapter",
            "Não existe transporte verificado para o formato.");
        Guard.Require(op.Format == (op.Adapter == "artsoft" ? "xml" : "json"),
            "unsupported_format", "Formato incompatível com o transporte.");
        Guard.Require(op.Method is "GET" or "POST" or "PUT"
            or "PATCH" or "DELETE",
            "invalid_method", "Método não suportado.");
        Guard.Require(op.Adapter != "artsoft" || op.Method == "POST",
            "invalid_method", "O conector observado utiliza POST.");
        Guard.Require(op.Adapter != "http" || mutation || op.Method == "GET",
            "unverified_method", "Leitura HTTP limitada a GET revisto.");
        Guard.Require(op.Method != "GET" || op.Parameters.Length == 0
            && input.Parameters.Count == 0 && op.Template == "{}",
            "unsupported_get_parameters",
            "GET suporta apenas rotas fixas, sem corpo nem parâmetros.");
        Guard.Require(Regex.IsMatch(op.Path,
            @"\A[A-Za-z0-9_/-]+\z", RegexOptions.None,
            TimeSpan.FromMilliseconds(100)) && !op.Path.StartsWith('/'),
            "invalid_path", "Caminho fora do endpoint configurado.");
        Guard.Require(op.ResponseRoot != null, "unknown_response_schema",
            "Falta contrato mínimo da resposta.");
        return settings.Endpoint(input.Environment, op.Adapter);
    }

    private bool Verified(string id)
    {
        var evidence = store.Get<Evidence>("evidence", id);
        return evidence?.Status == FindingStatus.VERIFIED
            && store.Conflicts(id).Length == 0;
    }

    public Approval Request(Operation op, QueryInput input, string payload)
    {
        var endpoint = Check(op, input, true);
        Guard.Require(Redaction.Clean(payload) == Redaction.Canonical(payload)
            && Redaction.Clean(Json.Serialize(input.Parameters)) ==
                Json.Serialize(input.Parameters), "sensitive_approval",
            "Remova dados sensíveis antes de criar o pedido de aprovação.");
        var approval = new Approval(Guid.NewGuid().ToString("N"), op.Id,
            input.Environment, QueryGenerator.PayloadHash(payload, input),
            Redaction.Hash(Json.Serialize(op)),
            Redaction.Hash(Json.Serialize(endpoint)), "pending", null,
            DateTimeOffset.UtcNow.AddMinutes(10));
        store.Put("approval", approval.Id, approval);
        store.Put("approval_request", approval.Id,
            new MutationSnapshot(input, payload, endpoint));
        return approval;
    }

    public void ConsumeApproval(string id, Operation op, QueryInput input,
        string payload, EndpointSettings endpoint)
    {
        var approval = store.Get<Approval>("approval", Guard.Text(id, 64));
        Guard.Require(approval is { State: "approved", Approver: not null }
            && approval.ExpiresAt > DateTimeOffset.UtcNow,
            "approval_required", "Aprovação humana válida necessária.");
        Guard.Require(approval!.Operation == op.Id
            && approval.Environment == input.Environment
            && approval.PayloadHash == QueryGenerator.PayloadHash(payload,
            input)
            && approval.OperationHash == Redaction.Hash(Json.Serialize(op))




            && approval.EnvironmentHash ==
                Redaction.Hash(Json.Serialize(endpoint)),
            "approval_mismatch", "O pedido difere do conteúdo aprovado.");
        store.Consume("approval", id);
    }
}
