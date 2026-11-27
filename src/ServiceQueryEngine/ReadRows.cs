using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ServiceQueryEngine;

public static class ReadRows
{
    public static object? ConvertValue(object value, ReadColumn column)
    {
        if (value is DBNull) { return null; }
        return column.Type switch
        {
            "string" when value is string text => text,
            "int64" when value is byte or short or int or long
                or ushort or uint => Convert.ToInt64(value),
            "decimal" when value is byte or short or int or long or decimal
                or double or float => Convert.ToDecimal(value,
                    CultureInfo.InvariantCulture)
                    / (decimal)Math.Pow(10, column.DecimalPlaces),
            "date" when value is DateTime date => date.ToString(
                "yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture),
            "bool" when value is bool flag => flag,
            "binary" when value is byte[] bytes =>
                Convert.ToBase64String(bytes),
            _ => throw new ReadFailure("column_type_mismatch")
        };
    }

    public static ReadChunk Pack(
        IEnumerable<Dictionary<string, object?>> source, string key,
        int limit, int maxBytes = ReadJson.MaxBytes - 4096,
        long? after = null)
    {
        var rows = new List<Dictionary<string, JsonElement>>();
        var bytes = 2;
        var last = after;
        var complete = true;
        foreach (var row in source)
        {
            ReadJson.Require(row.TryGetValue(key, out var identity)
                && identity is long, "invalid_row_key");
            var id = (long)identity!;
            ReadJson.Require(last == null || id > last, "non_increasing_key");
            var encoded = ReadJson.Write(row);
            var size = Encoding.UTF8.GetByteCount(encoded);
            ReadJson.Require(size + 2 <= maxBytes, "row_limit");
            size += rows.Count == 0 ? 0 : 1;
            if (rows.Count == limit || bytes + size > maxBytes)
            {
                complete = false;
                break;
            }
            rows.Add(ReadJson.Parse<Dictionary<string, JsonElement>>(encoded));
            bytes += size;
            last = id;
        }
        var result = rows.ToArray();
        return new(result, last, complete, ReadJson.Hash(result), bytes);
    }
}
