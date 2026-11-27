using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ServiceQueryEngine;

public static class Formats
{
    public const int MaxBytes = 1_048_576;

    public static XDocument Xml(string payload)
    {
        Guard.Text(payload, MaxBytes);
        try
        {
            using var input = new StringReader(payload);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxBytes,
                MaxCharactersFromEntities = 0
            });
            var document = XDocument.Load(reader,
            LoadOptions.PreserveWhitespace);
            Guard.Require(document.Descendants().All(x =>
                x.Ancestors().Take(33).Count() <= 32),
                "xml_depth", "XML excede a profundidade permitida.");
            return document;
        }
        catch (XmlException)
        {
            throw new EngineException("malformed_xml",
                "XML inválido ou DTD/entidades externas proibidas.");
        }
    }

    public static void ValidateSql(string sql)
    {
        Guard.Text(sql, 16384);
        const string identifier = @"[A-Za-z_][A-Za-z0-9_]*";
        var pattern = $@"\ASELECT {identifier}(, *{identifier})* " +
            $@"FROM {identifier}( WHERE {identifier} = @{identifier})?\z";
        Guard.Require(Regex.IsMatch(sql, pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100)), "unsafe_sql",
            "SQL fora do subconjunto conservador permitido.");
    }

    public static Result Parse(string format, string payload, int limit,
        string? expectedRoot = null)
    {
        Guard.Require(limit is >= 1 and <= 1000, "invalid_limit",
            "O limite deve estar entre 1 e 1000.");
        Guard.Text(payload, MaxBytes);
        return format switch
        {
            "xml" => ParseXml(payload, limit, expectedRoot),
            "json" => ParseJson(payload, limit, expectedRoot),
            _ => throw new EngineException("unsupported_format",
                "Não existe parser para este formato.")
        };
    }

    private static Result ParseXml(string payload, int limit, string? root)
    {
        var doc = Xml(payload);
        var element = doc.Root!;
        Guard.Require(root == null || element.Name.ToString() == root,
            "schema_mismatch", "A raiz XML difere do contrato.");
        var schema = doc.Descendants().Select(x => x.Name.ToString())
            .Distinct().Take(100).ToArray();
        var count = element.Elements().Count();
        var truncated = count > limit;
        var data = XmlNode(element, limit);
        return new Result
        {
            Data = data,
            ResponseSchema = new { root = element.Name.ToString(), schema },
            ResultCount = Math.Min(count, limit),
            Truncated = truncated,
            Status = truncated ? "partial" : "ok",
            Unknowns = ["Tipos e semântica de negócio não inferidos do XML."],
            Warnings = truncated ? ["Elementos da raiz limitados."] : []
        };
    }

    private static object XmlNode(XElement node, int? limit = null) => new
    {
        name = node.Name.ToString(),
        attributes = node.Attributes().ToDictionary(
            a => a.Name.ToString(), a => a.Value),
        nodes = XmlContent(node, limit ?? int.MaxValue).ToArray()
    };

    private static IEnumerable<object> XmlContent(XElement element, int limit)
    {
        var children = 0;
        foreach (var node in element.Nodes())
        {
            if (node is XElement && ++children > limit) { yield break; }
            yield return node is XElement child ? XmlNode(child) : new
            {
                type = node.NodeType.ToString(),
                text = node is XText t ? t.Value : node.ToString()
            };
        }
    }

    private static Result ParseJson(string payload, int limit, string? root)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(payload, documentOptions: new()
            {
                MaxDepth = 32
            });
        }
        catch (System.Text.Json.JsonException)
        {
            throw new EngineException("malformed_json", "JSON inválido.");
        }
        var kind = node switch
        {
            JsonArray => "array",
            JsonObject => "object",
            null => "null",
            _ => "value"
        };
        Guard.Require(root == null || root == kind, "schema_mismatch",
            "O tipo JSON difere do contrato.");
        var count = node is JsonArray array ? array.Count : 1;
        var truncated = count > limit;
        if (node is JsonArray items && truncated)
        {
            node = new JsonArray(items.Take(limit)
                .Select(x => x?.DeepClone()).ToArray());
        }
        return new Result
        {
            Data = node,
            ResponseSchema = new { type = kind },
            ResultCount = Math.Min(count, limit),
            Truncated = truncated,
            Status = truncated ? "partial" : "ok",
            Warnings = truncated ? ["Itens da lista limitados."] : [],
            Unknowns = ["Esquema descritivo; não é um esquema de negócio."]
        };
    }
}
