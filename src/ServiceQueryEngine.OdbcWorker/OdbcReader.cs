using System.Data;
using System.Data.Odbc;
using System.Globalization;

namespace ServiceQueryEngine;

internal sealed class OdbcReader : IDisposable
{
    private OdbcConnection? connection;

    public ReadWorkerReply Execute(ReadWorkerRequest request)
    {
        if (request.Action == "open")
        {
            Open(request.Connection ?? throw new ReadFailure("connection_missing"));
            return new(true);
        }
        ReadJson.Require(connection?.State == ConnectionState.Open,
            "connection_closed");
        var contract = request.Contract
            ?? throw new ReadFailure("contract_missing");
        ReadJson.Require(request.Timeout is >= 1 and <= 15, "invalid_timeout");
        var schema = Schema(contract, request.Timeout);
        var schemaHash = ReadJson.Hash(schema);
        if (request.Action == "schema")
        {
            return new(true, SchemaHash: schemaHash, Schema: schema);
        }
        ReadJson.Require(request.Action == "read", "invalid_action");
        ReadJson.Require(schemaHash == contract.SchemaHash, "schema_changed");
        var plan = ReadSql.Compile(contract, request.Parameters ?? [],
            request.Limit, request.After);
        using var command = connection!.CreateCommand();
        command.CommandText = plan.Sql;
        command.CommandTimeout = request.Timeout;
        foreach (var value in plan.Values) { Bind(command, value); }
        using var reader = command.ExecuteReader(CommandBehavior.SequentialAccess);
        var chunk = ReadRows.Pack(Rows(reader, contract), contract.Key,
            request.Limit, after: request.After);
        return new(true, Chunk: chunk, SchemaHash: schemaHash);
    }

    private void Open(ReadConnection settings)
    {
        ReadJson.Require(connection == null, "already_open");
        ReadJson.Require(settings.Enabled && settings.Dsn.Length is > 0 and <= 128,
            "connection_disabled");
        var username = Environment.GetEnvironmentVariable(settings.UsernameVariable);
        var password = Environment.GetEnvironmentVariable(settings.PasswordVariable);
        ReadJson.Require(!string.IsNullOrEmpty(username)
            && !string.IsNullOrEmpty(password), "credentials_missing");
        var builder = new OdbcConnectionStringBuilder
        {
            ["DSN"] = settings.Dsn, ["UID"] = username,
            ["PWD"] = password, ["OPENMODE"] = "1"
        };
        connection = new OdbcConnection(builder.ConnectionString);
        connection.Open();
    }

    private ReadSchemaColumn[] Schema(ReadContract contract, int timeout)
    {
        var result = SchemaQuery(ReadSql.SchemaSql(contract), timeout);
        if (ReadSql.Dependencies(contract).Length == 0) { return result; }
        return [.. result, .. SchemaQuery(
            ReadSql.DependencySchemaSql(contract), timeout)];
    }

    private ReadSchemaColumn[] SchemaQuery(string sql, int timeout)
    {
        using var command = connection!.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = timeout;
        using var reader = command.ExecuteReader();
        var schema = reader.GetSchemaTable()
            ?? throw new ReadFailure("schema_missing");
        return schema.Rows.Cast<DataRow>().Select(row => new ReadSchemaColumn(
            (string)row["ColumnName"], ((Type)row["DataType"]).FullName!,
            Number(row, "ColumnSize"), Number(row, "NumericPrecision"),
            Number(row, "NumericScale"), (bool)row["AllowDBNull"])).ToArray();
    }

    private static int Number(DataRow row, string name) =>
        row[name] is DBNull ? 0 : Convert.ToInt32(row[name],
            CultureInfo.InvariantCulture);

    private static IEnumerable<Dictionary<string, object?>> Rows(
        OdbcDataReader reader, ReadContract contract)
    {
        while (reader.Read())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < contract.Columns.Length; i++)
            {
                var column = contract.Columns[i];
                row.Add(column.Name, ReadRows.ConvertValue(
                    reader.GetValue(i), column));
            }
            yield return row;
        }
    }

    private static void Bind(OdbcCommand command, ReadValue value)
    {
        var type = value.Type switch
        {
            "int64" => OdbcType.BigInt, "decimal" => OdbcType.Decimal,
            "date" => OdbcType.Date, _ => OdbcType.VarChar
        };
        object parsed = value.Type switch
        {
            "int64" => long.Parse(value.Value!, CultureInfo.InvariantCulture),
            "decimal" => decimal.Parse(value.Value!, CultureInfo.InvariantCulture),
            "date" => DateTime.ParseExact(value.Value!, "yyyy-MM-dd",
                CultureInfo.InvariantCulture),
            _ => value.Value!
        };
        command.Parameters.Add(new OdbcParameter("", type) { Value = parsed });
    }

    public void Dispose() => connection?.Dispose();
}
