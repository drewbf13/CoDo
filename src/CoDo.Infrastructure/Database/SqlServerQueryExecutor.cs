using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using CoDo.Application.Abstractions;
using CoDo.Domain.Database;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace CoDo.Infrastructure.Database;

public sealed class SqlServerQueryExecutor : IDatabaseQueryExecutor
{
    private const int DefaultMaxRows = 200;

    private static readonly string[] ForbiddenCommands =
    {
        "INSERT",
        "UPDATE",
        "DELETE",
        "MERGE",
        "EXEC",
        "EXECUTE",
        "CREATE",
        "ALTER",
        "DROP",
        "TRUNCATE"
    };

    private readonly ILogger<SqlServerQueryExecutor> _logger;

    public SqlServerQueryExecutor(ILogger<SqlServerQueryExecutor> logger)
    {
        _logger = logger;
    }

    public async Task<DatabaseQueryExecutionResult> ExecuteAsync(
        DatabaseDocumentationConfig config,
        string sql,
        string resolvedSql,
        IReadOnlyDictionary<string, string?> parameters,
        IReadOnlyDictionary<string, DatabaseQueryParameter>? parameterMetadata,
        int maxRows,
        CancellationToken cancellationToken)
    {
        EnsureReadOnly(sql);

        var limit = maxRows > 0 ? maxRows : DefaultMaxRows;
        var connectionString = BuildConnectionString(config.Connection);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.CommandTimeout = 60;

        AddParameters(command, parameters, parameterMetadata);

        var columns = new List<string>();
        var rows = new List<IReadOnlyDictionary<string, object?>>();

        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);

        var fieldCount = reader.FieldCount;
        for (var i = 0; i < fieldCount; i++)
        {
            columns.Add(reader.GetName(i));
        }

        var fetched = 0;
        while (fetched < limit && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < fieldCount; i++)
            {
                row[columns[i]] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
            fetched++;
        }

        var truncated = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Executed SQL query returning {RowCount} row(s). Truncated: {Truncated}", fetched, truncated);

        return new DatabaseQueryExecutionResult(
            columns,
            rows,
            fetched,
            truncated,
            sql,
            resolvedSql);
    }

    private static void EnsureReadOnly(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            throw new InvalidOperationException("No SQL was generated for execution.");
        }

        var canonical = Regex.Replace(sql, @"\s+", " ").Trim().ToUpperInvariant();

        if (!(canonical.StartsWith("SELECT ", StringComparison.Ordinal) || canonical.StartsWith("WITH ", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("Only read-only SELECT statements can be executed.");
        }

        foreach (var keyword in ForbiddenCommands)
        {
            if (canonical.Contains(keyword, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Detected disallowed keyword '{keyword}' in SQL. Execution aborted.");
            }
        }
    }

    private static void AddParameters(
        SqlCommand command,
        IReadOnlyDictionary<string, string?> parameters,
        IReadOnlyDictionary<string, DatabaseQueryParameter>? parameterMetadata)
    {
        if (parameters.Count == 0)
        {
            return;
        }

        foreach (var kvp in parameters)
        {
            var name = NormalizeParameterName(kvp.Key);
            var value = kvp.Value;

            DatabaseQueryParameter? metadata = null;
            if (parameterMetadata is not null && parameterMetadata.TryGetValue(TrimParameterKey(kvp.Key), out var meta))
            {
                metadata = meta;
            }

            var parameter = CreateSqlParameter(name, value, metadata);
            command.Parameters.Add(parameter);
        }
    }

    private static SqlParameter CreateSqlParameter(string name, string? value, DatabaseQueryParameter? metadata)
    {
        if (value is null)
        {
            return new SqlParameter(name, DBNull.Value);
        }

        if (TryMapFromMetadata(metadata, value, out var parameter) || TryInferParameter(value, out parameter))
        {
            parameter.ParameterName = name;
            return parameter;
        }

        return new SqlParameter(name, SqlDbType.NVarChar)
        {
            Value = value
        };
    }

    private static bool TryMapFromMetadata(DatabaseQueryParameter? metadata, string value, out SqlParameter parameter)
    {
        parameter = null!;

        if (metadata?.Type is null)
        {
            return false;
        }

        var type = metadata.Type.Trim().ToLowerInvariant();

        return type switch
        {
            "int" or "int32" => TryCreate<int>(value, SqlDbType.Int, int.TryParse, out parameter),
            "bigint" or "int64" => TryCreate<long>(value, SqlDbType.BigInt, long.TryParse, out parameter),
            "smallint" or "int16" => TryCreate<short>(value, SqlDbType.SmallInt, short.TryParse, out parameter),
            "tinyint" or "byte" => TryCreate<byte>(value, SqlDbType.TinyInt, byte.TryParse, out parameter),
            "bit" or "bool" or "boolean" => TryCreate<bool>(value, SqlDbType.Bit, bool.TryParse, out parameter),
            "decimal" or "numeric" or "money" => TryCreate<decimal>(value, SqlDbType.Decimal, TryParseDecimal, out parameter),
            "float" or "double" => TryCreate<double>(value, SqlDbType.Float, TryParseDouble, out parameter),
            "uniqueidentifier" or "guid" => TryCreate<Guid>(value, SqlDbType.UniqueIdentifier, Guid.TryParse, out parameter),
            "date" => TryCreate<DateTime>(value, SqlDbType.Date, TryParseDate, out parameter),
            "datetime" or "datetime2" => TryCreate<DateTime>(value, SqlDbType.DateTime2, TryParseDateTime, out parameter),
            "datetimeoffset" => TryCreate<DateTimeOffset>(value, SqlDbType.DateTimeOffset, TryParseDateTimeOffset, out parameter),
            "time" => TryCreate<TimeSpan>(value, SqlDbType.Time, TimeSpan.TryParse, out parameter),
            _ => false
        };
    }

    private static bool TryInferParameter(string value, out SqlParameter parameter)
    {
        if (TryCreate<int>(value, SqlDbType.Int, int.TryParse, out parameter) ||
            TryCreate<long>(value, SqlDbType.BigInt, long.TryParse, out parameter) ||
            TryCreate<bool>(value, SqlDbType.Bit, bool.TryParse, out parameter) ||
            TryCreate<decimal>(value, SqlDbType.Decimal, TryParseDecimal, out parameter) ||
            TryCreate<Guid>(value, SqlDbType.UniqueIdentifier, Guid.TryParse, out parameter) ||
            TryCreate<DateTimeOffset>(value, SqlDbType.DateTimeOffset, TryParseDateTimeOffset, out parameter) ||
            TryCreate<DateTime>(value, SqlDbType.DateTime2, TryParseDateTime, out parameter))
        {
            return true;
        }

        parameter = new SqlParameter(NormalizeParameterName("p"), SqlDbType.NVarChar)
        {
            Value = value
        };

        return true;
    }

    private static bool TryCreate<T>(
        string value,
        SqlDbType dbType,
        TryParseHandler<T> parser,
        out SqlParameter parameter)
    {
        if (parser(value, out var typed))
        {
            parameter = new SqlParameter(string.Empty, dbType)
            {
                Value = typed!
            };
            return true;
        }

        parameter = null!;
        return false;
    }

    private static string NormalizeParameterName(string name) =>
        string.IsNullOrWhiteSpace(name) ? "@p" : (name.StartsWith("@", StringComparison.Ordinal) ? name : "@" + name);

    private static string TrimParameterKey(string name) =>
        string.IsNullOrWhiteSpace(name) ? string.Empty : name.Trim().TrimStart('@');

    private static string BuildConnectionString(DatabaseConnection connection)
    {
        var builder = new SqlConnectionStringBuilder(connection.ConnectionString)
        {
            TrustServerCertificate = connection.TrustServerCertificate
        };

        return builder.ConnectionString;
    }

    private static bool TryParseDecimal(string value, out decimal result) =>
        decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out result);

    private static bool TryParseDouble(string value, out double result) =>
        double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out result);

    private static bool TryParseDate(string value, out DateTime result) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AllowWhiteSpaces, out result);

    private static bool TryParseDateTime(string value, out DateTime result) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AllowWhiteSpaces, out result);

    private static bool TryParseDateTimeOffset(string value, out DateTimeOffset result) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out result);

    private delegate bool TryParseHandler<T>(string value, out T result);
}

