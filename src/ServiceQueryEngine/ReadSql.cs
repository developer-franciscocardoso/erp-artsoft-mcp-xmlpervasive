using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ServiceQueryEngine;

public static class ReadSql
{
    private static string Identifier(string value)
    {
        ReadJson.Require(value != null && Regex.IsMatch(value,
            @"\A[A-Za-z_][A-Za-z0-9_]{0,63}\z",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)),
            "invalid_identifier");
        return "\"" + value + "\"";
    }

    private static string Field(string table, string column) =>
        Identifier(table) + "." + Identifier(column);

    public static void Validate(ReadContract contract)
    {
        _ = Identifier(contract.Id);
        _ = Identifier(contract.Table);
        ReadJson.Require(contract.Columns.Length is > 0 and <= 128
            && contract.Joins.Length <= 8 && contract.Filters.Length <= 32,
            "invalid_contract");
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "r" };
        foreach (var join in contract.Joins)
        {
            _ = Identifier(join.Table);
            _ = Field(join.Alias, join.RightColumn);
            _ = Field(join.LeftTable, join.LeftColumn);
            ReadJson.Require(aliases.Contains(join.LeftTable)
                && aliases.Add(join.Alias)
                && join.Kind is "left" or "inner", "invalid_join");
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in contract.Columns)
        {
            _ = Identifier(column.Name);
            _ = Field(column.Table, column.Column);
            ReadJson.Require(names.Add(column.Name)
                && aliases.Contains(column.Table)
                && column.Type is "string" or "int64" or "decimal"
                    or "date" or "bool" or "binary"
                && column.DecimalPlaces is >= 0 and <= 9
                && (column.DecimalPlaces == 0 || column.Type == "decimal"),
                "invalid_column");
        }
        ReadJson.Require(contract.Columns.Any(c => c.Name == contract.Key
            && c.Table == "r" && c.Type == "int64"), "invalid_key");
        names.Clear();
        foreach (var filter in contract.Filters)
        {
            _ = Identifier(filter.Name);
            _ = Field(filter.Table, filter.Column);
            ReadJson.Require(names.Add(filter.Name)
                && aliases.Contains(filter.Table)
                && filter.Comparison is "eq" or "ge" or "le"
                && filter.Type is "string" or "int64" or "decimal" or "date",
                "invalid_filter");
        }
        ReadJson.Require(Regex.IsMatch(contract.SchemaHash,
            @"\A[a-f0-9]{64}\z"), "invalid_schema_hash");
        ReadJson.Require(contract.EvidenceIds.Length is > 0 and <= 32,
            "missing_evidence");
    }

    private static string Select(ReadContract contract, string top)
    {
        var fields = contract.Columns.Select(c =>
            Field(c.Table, c.Column) + " AS " + Identifier(c.Name));
        var sql = "SELECT " + top + string.Join(", ", fields)
            + " FROM " + Identifier(contract.Table) + " \"r\"";
        foreach (var join in contract.Joins)
        {
            sql += (join.Kind == "left" ? " LEFT JOIN " : " INNER JOIN ")
                + Identifier(join.Table) + " " + Identifier(join.Alias)
                + " ON " + Field(join.LeftTable, join.LeftColumn)
                + " = " + Field(join.Alias, join.RightColumn);
        }
        return sql;
    }

    public static string SchemaSql(ReadContract contract)
    {
        Validate(contract);
        return Select(contract, "") + " WHERE 1 = 0";
    }

    public static ReadColumn[] Dependencies(ReadContract contract)
    {
        var projected = contract.Columns.Select(c => (c.Table, c.Column))
            .ToHashSet();
        var fields = contract.Filters.Select(f => (f.Table, f.Column))
            .Concat(contract.Joins.SelectMany(j => new[]
            {
                (Table: j.LeftTable, Column: j.LeftColumn),
                (Table: j.Alias, Column: j.RightColumn)
            })).Distinct().Where(f => !projected.Contains(f)).ToArray();
        return fields.Select((f, i) => new ReadColumn("dependency_" + i,
            f.Table, f.Column)).ToArray();
    }

    public static string DependencySchemaSql(ReadContract contract)
    {
        Validate(contract);
        return Select(contract with { Columns = Dependencies(contract) }, "")
            + " WHERE 1 = 0";
    }

    public static ReadPlan Compile(ReadContract contract,
        Dictionary<string, JsonElement> parameters, int limit, long? after)
    {
        Validate(contract);
        ReadJson.Require(limit is >= 1 and <= 1000, "invalid_limit");
        ReadJson.Require(parameters.Keys.All(k =>
            contract.Filters.Any(f => f.Name == k)), "unknown_parameter");
        var clauses = new List<string>();
        var values = new List<ReadValue>();
        foreach (var filter in contract.Filters)
        {
            if (!parameters.TryGetValue(filter.Name, out var value))
            {
                ReadJson.Require(!filter.Required, "missing_parameter");
                continue;
            }
            var op = filter.Comparison switch
                { "ge" => ">=", "le" => "<=", _ => "=" };
            clauses.Add(Field(filter.Table, filter.Column) + " " + op + " ?");
            values.Add(Value(filter.Type, value));
        }
        var key = contract.Columns.Single(c => c.Name == contract.Key);
        if (after != null)
        {
            clauses.Add(Field(key.Table, key.Column) + " > ?");
            values.Add(new("int64", after.Value.ToString(
                CultureInfo.InvariantCulture)));
        }
        var sql = Select(contract, "TOP " + (limit + 1) + " ");
        if (clauses.Count > 0) { sql += " WHERE " + string.Join(" AND ", clauses); }
        sql += " ORDER BY " + Field(key.Table, key.Column);
        return new(sql, values.ToArray());
    }

    private static ReadValue Value(string type, JsonElement value)
    {
        var text = value.ValueKind == JsonValueKind.String
            ? value.GetString()! : value.GetRawText();
        ReadJson.Require(text.Length <= 4096, "parameter_limit");
        var valid = type switch
        {
            "string" => value.ValueKind == JsonValueKind.String,
            "int64" => long.TryParse(text, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out _),
            "decimal" => decimal.TryParse(text,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out _),
            "date" => DateTime.TryParseExact(text, "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            _ => false
        };
        ReadJson.Require(valid, "invalid_parameter");
        return new(type, text);
    }
}
