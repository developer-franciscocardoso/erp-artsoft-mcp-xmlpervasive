namespace ServiceQueryEngine;

public static class Documentation
{
    private static readonly HashSet<string> Extensions =
        [".md", ".txt", ".cs", ".php", ".xml", ".json", ".sql", ".http"];

    public static Result Import(Engine engine, string file, string operation,
        string kind)
    {
        Guard.Require(kind is "source" or "document" or "capture",
            "invalid_source", "Tipo de fonte inválido.");
        var info = new FileInfo(Path.GetFullPath(file));
        Guard.Require(info.Exists && info.Length <= Formats.MaxBytes &&
            Extensions.Contains(info.Extension.ToLowerInvariant()) &&
            !info.Name.StartsWith('.') &&
            (info.Attributes & FileAttributes.ReparsePoint) == 0,
            "invalid_source",
            "Fonte inválida, ligação simbólica ou demasiado grande.");
        return engine.Record(new ObservationInput(operation,
            $"Fonte importada ({kind}); não comprova comportamento em " +
            "produção.",
            info.FullName, File.ReadAllText(info.FullName),
            FindingStatus.OBSERVED));
    }

    public static void ImportCatalog(KnowledgeStore store, string file)
    {
        var content = File.ReadAllText(file);
        Guard.Text(content, Formats.MaxBytes);
        var operations = Json.Read<Operation[]>(content);
        Guard.Require(operations.Length <= 100, "invalid_catalog",
            "Catálogo demasiado grande.");
        foreach (var op in operations) { ImportOperation(store, op); }
    }

    private static void ImportOperation(KnowledgeStore store, Operation op)
    {
        Guard.Text(op.Id, 128);
        Guard.Require(op.Template == null || Redaction.Clean(op.Template) ==
            Redaction.Canonical(op.Template), "sensitive_template",
            "O catálogo não pode guardar credenciais ou dados sensíveis.");
        Guard.Require(op.EvidenceIds.Length > 0 && op.EvidenceIds.All(id =>
            store.Get<Evidence>("evidence", id) != null), "unknown_evidence",
            "O catálogo deve referenciar evidência já importada.");
        Guard.Require(op.Parameters.Length <= 30 &&
            op.Parameters.Select(p => p.Name).Distinct().Count() ==
            op.Parameters.Length, "invalid_parameters",
            "Parâmetros inválidos.");
        Guard.Require(store.Get<Operation>("operation", op.Id) == null,
            "operation_exists",
            "Use um novo identificador para rever um contrato.");
        store.Put("operation", op.Id, op with
        {
            Status = op.Template == null ? FindingStatus.UNKNOWN :
                FindingStatus.OBSERVED,
            Environments = []
        });
        store.Audit("catalog_import", op.Id, "local", "observed");
    }
}
