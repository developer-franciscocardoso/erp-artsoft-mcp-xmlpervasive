using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ServiceQueryEngine;

public static class Redaction
{
    private const string Sensitive =
        "password|passwd|pwd|secret|token|authorization|cookie|digest|" +
        "api[_-]?key|email|phone|telefone|nif|iban|salary|salario";

    public static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static bool SensitiveKey(string key) => Regex.IsMatch(key,
        Sensitive, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    public static string Clean(string value)
    {
        var trimmed = value.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('[')
            || trimmed.StartsWith('"'))
        {
            try { return Json.Serialize(Scrub(JsonNode.Parse(value))); }
            catch (System.Text.Json.JsonException)
            {
                return "[REDACTED_UNPARSEABLE_JSON]";
            }
        }
        if (trimmed.StartsWith('<') && !trimmed.StartsWith("<?php"))
        {
            try { return CleanXml(value); }
            catch (EngineException) { return "[REDACTED_UNPARSEABLE_XML]"; }
        }
        return CleanText(value);
    }

    public static string Canonical(string value)
    {
        var trimmed = value.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('[')
            || trimmed.StartsWith('"'))
        {
            return Json.Serialize(JsonNode.Parse(value));
        }
        if (trimmed.StartsWith('<'))
        {
            return Formats.Xml(value).ToString(SaveOptions.DisableFormatting);
        }
        return value;
    }

    private static string CleanXml(string value)
    {
        var document = Formats.Xml(value);
        foreach (var element in document.Descendants().ToArray())
        {
            if (SensitiveKey(element.Name.LocalName))
            {
                element.Value = "[REDACTED]";
            }
            foreach (var attribute in element.Attributes())
            {
                attribute.Value = SensitiveKey(attribute.Name.LocalName)
                    ? "[REDACTED]" : CleanText(attribute.Value);
            }
        }
        foreach (var text in document.DescendantNodes().OfType<XText>())
        {
            text.Value = CleanText(text.Value);
        }
        foreach (var comment in document.DescendantNodes().OfType<XComment>())
        {
            comment.Value = CleanText(comment.Value);
        }
        foreach (var instruction in document.DescendantNodes()
            .OfType<XProcessingInstruction>())
        {
            instruction.Data = CleanText(instruction.Data);
        }
        return document.ToString(SaveOptions.DisableFormatting);
    }

    private static string CleanText(string value)
    {
        var clean = value;
        var options = RegexOptions.IgnoreCase | RegexOptions.Singleline;
        clean = Regex.Replace(clean, @"\b(Bearer|Basic)\s+[^\s""<>]+",
            "$1 [REDACTED]", options, TimeSpan.FromMilliseconds(200));
        clean = Regex.Replace(clean,
            $"(<(?:{Sensitive})\\b[^>]*>).*?(</[^>]+>)",
            "$1[REDACTED]$2", options, TimeSpan.FromMilliseconds(200));
        clean = Regex.Replace(clean,
            $"((?:{Sensitive})[\\\"']?\\s*[:=]\\s*)" +
            "(\"(?:\\\\.|[^\"])*\"|'[^']*'|[^\\s,;<>]+)",
            "$1\"[REDACTED]\"", options, TimeSpan.FromMilliseconds(200));
        clean = Regex.Replace(clean,
            @"\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b",
            "[REDACTED]", options, TimeSpan.FromMilliseconds(200));
        return clean;
    }

    public static object? Data(object? data)
    {
        var node = JsonNode.Parse(Json.Serialize(data));
        return Scrub(node);
    }

    private static JsonNode? Scrub(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            return JsonValue.Create(Clean(text));
        }
        if (node is JsonObject obj) { ScrubObject(obj); }
        if (node is JsonArray array)
        {
            for (var i = 0; i < array.Count; i++)
            {
                var child = Scrub(array[i]);
                if (!ReferenceEquals(child, array[i])) { array[i] = child; }
            }
        }
        return node;
    }

    private static void ScrubObject(JsonObject obj)
    {
        // XML node representation carries the field name separately.
        var xmlName = obj["name"]?.ToString();
        if (xmlName != null && SensitiveKey(xmlName))
        {
            obj["nodes"] = new JsonArray("[REDACTED]");
        }
        foreach (var key in obj.Select(x => x.Key).ToArray())
        {
            ScrubProperty(obj, key);
        }
    }

    private static void ScrubProperty(JsonObject obj, string key)
    {
        if (SensitiveKey(key)) { obj[key] = "[REDACTED]"; return; }
        if (obj[key] is JsonValue v && v.TryGetValue<string>(out var text))
        {
            obj[key] = Clean(text);
            return;
        }
        var child = Scrub(obj[key]);
        if (!ReferenceEquals(child, obj[key])) { obj[key] = child; }
    }
}
