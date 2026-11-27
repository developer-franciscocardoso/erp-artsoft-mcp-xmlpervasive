using System.Security;
using System.Text.RegularExpressions;

namespace ServiceQueryEngine;

public static class QueryGenerator
{
    public static string Generate(Operation op, QueryInput input)
    {
        Guard.Environment(input.Environment);
        Guard.Require(op.Template != null, "unknown_schema",
            "Não existe modelo sustentado por evidência.");
        Guard.Require(op.Status is not FindingStatus.UNKNOWN
            and not FindingStatus.CONTRADICTED && op.EvidenceIds.Length > 0,
            "unknown_schema", "Modelo sem evidência utilizável.");
        Guard.Require(input.Parameters != null && input.Parameters.Count <= 30,
            "invalid_input", "Parâmetros inválidos.");
        var names = op.Parameters.Select(p => p.Name).ToHashSet();
        var pattern = op.Format == "sql" ? @"@([A-Za-z_]\w*)"
            : @"\{\{([A-Za-z_]\w*)\}\}";
        var referenced = Regex.Matches(op.Template!, pattern)
            .Select(m => m.Groups[1].Value).ToHashSet();
        Guard.Require(referenced.SetEquals(names), "invalid_template",
            "O modelo e a declaração de parâmetros não correspondem.");
        if (op.Format == "xml") { Formats.Xml(op.Template!); }
        Guard.Require(input.Parameters!.Keys.All(names.Contains),
            "unknown_parameter", "Parâmetro não documentado.");
        foreach (var spec in op.Parameters) { Validate(spec,
            input.Parameters); }
        var output = Regex.Replace(op.Template!, @"\{\{([A-Za-z_][\w]*)\}\}",
            match => Encode(op.Format, input.Parameters.GetValueOrDefault(
                match.Groups[1].Value) ?? ""));
        Guard.Require(!output.Contains("{{"), "unknown_parameter",
            "Modelo contém parâmetros desconhecidos.");
        ValidatePayload(op.Format, output);
        return output;
    }

    private static void Validate(ParameterSpec spec,
        Dictionary<string, string> values)
    {
        if (!values.TryGetValue(spec.Name, out var value))
        {
            Guard.Require(!spec.Required, "missing_parameter",
                "Falta um parâmetro obrigatório.");
            return;
        }
        Guard.Text(value, Math.Clamp(spec.MaxLength, 1, 4096));
        Guard.Require(!Redaction.SensitiveKey(spec.Name), "sensitive_parameter",
            "Credenciais não podem ser parâmetros de consulta.");
        var valid = spec.Type switch
        {
            "string" => true,
            "integer" => long.TryParse(value, out _),
            "date" => DateOnly.TryParseExact(value, "yyyy-MM-dd", out _),
            _ => false
        };
        Guard.Require(valid, "invalid_parameter",
            "Tipo de parâmetro inválido.");
    }

    private static string Encode(string format, string value) => format switch
    {
        "xml" => SecurityElement.Escape(value)!,
        "json" => Json.Serialize(value)[1..^1],
        "sql" => throw new EngineException("unsafe_sql",
            "SQL utiliza parâmetros @nome, nunca interpolação."),
        _ => throw new EngineException("unsupported_format",
            "Formato inválido.")
    };

    public static void ValidatePayload(string format, string payload)
    {
        if (format == "sql") { Formats.ValidateSql(payload); return; }
        Formats.Parse(format, payload, 1000);
    }

    public static string PayloadHash(string payload, QueryInput input) =>
        Redaction.Hash(Json.Serialize(new
        {
            payload,
            parameters = input.Parameters.OrderBy(p => p.Key).ToArray()
        }));
}
