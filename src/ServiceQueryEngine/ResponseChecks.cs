using System.Collections;
using System.Xml.Linq;
using System.Xml.XPath;

namespace ServiceQueryEngine;

public static class ResponseChecks
{
    public static XDocument Check(string payload, string? root,
        KnowledgeContract contract)
    {
        var xml = Formats.Xml(payload);
        Guard.Require(root != null && xml.Root!.Name.ToString() == root,
            "schema_mismatch", "Raiz diferente do contrato revisto.");
        Guard.Require(!xml.Descendants().Any(IsError), "service_error",
            "O serviço devolveu um erro funcional.");
        Guard.Require(!xml.Descendants().Attributes().Any(a =>
            a.Name.LocalName.ToLowerInvariant() is "truncated" or "partial"
            && a.Value.ToLowerInvariant() is "true" or "1"),
            "partial_response", "Resposta explicitamente incompleta.");
        var count = xml.XPathSelectElements(contract.ItemPath).Count();
        Guard.Require(count >= contract.MinimumRows
            && count <= contract.MaximumRows, "row_assertion",
            "Contagem fora das condições de aceitação revistas.");
        foreach (var path in contract.RequiredPaths ?? [])
        {
            var values = xml.XPathEvaluate(path) as IEnumerable;
            Guard.Require(values != null && values.Cast<object>().Any(),
                "field_assertion", "Falta um campo esperado.");
        }
        return xml;
    }

    private static bool IsError(XElement node)
    {
        if (node.Name.LocalName.ToLowerInvariant()
            is "error" or "exception") { return true; }
        return node.Attributes().Any(a =>
            a.Name.LocalName.ToLowerInvariant() is "errcnt" or "error"
                or "err"
            && a.Value.Trim().ToLowerInvariant() is not
                ("" or "0" or "false"));
    }
}
