using System.Data;
using System.Text.RegularExpressions;
using CoDo.Application.Abstractions;
using CoDo.Domain.Database;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace CoDo.Infrastructure.Database;

public sealed class SqlServerMetadataProvider : IDatabaseMetadataProvider
{
    private readonly ILogger<SqlServerMetadataProvider> _logger;

    public SqlServerMetadataProvider(ILogger<SqlServerMetadataProvider> logger)
    {
        _logger = logger;
    }

    public async Task<DatabaseSchemaSnapshot> LoadAsync(DatabaseDocumentationConfig config, CancellationToken cancellationToken)
    {
        var connectionString = BuildConnectionString(config.Connection);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var tableRows = await LoadTablesAsync(connection, cancellationToken).ConfigureAwait(false);
        var columnRows = await LoadColumnsAsync(connection, cancellationToken).ConfigureAwait(false);
        var primaryKeys = await LoadPrimaryKeysAsync(connection, cancellationToken).ConfigureAwait(false);
        var foreignKeys = await LoadForeignKeysAsync(connection, cancellationToken).ConfigureAwait(false);

        var includeTables = TableFilter.Create(config.IncludeTables);
        var excludeTables = TableFilter.Create(config.ExcludeTables);
        var allowedSchemas = BuildSchemaSet(config.Schemas);

        var columnLookup = columnRows
            .GroupBy(r => $"{r.Schema}.{r.Table}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var fkColumnSet = new HashSet<(string Schema, string Table, string Column)>(foreignKeys
            .Select(fk => (fk.FromSchema, fk.FromTable, fk.FromColumn)), new TripleComparer());

        var pkColumnSet = new HashSet<(string Schema, string Table, string Column)>(primaryKeys, new TripleComparer());

        var tables = new List<DatabaseTable>();
        var includedTableKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in tableRows)
        {
            if (allowedSchemas is not null && allowedSchemas.Count > 0 && !allowedSchemas.Contains(row.Schema))
            {
                continue;
            }

            var tableKey = $"{row.Schema}.{row.Name}";

            if (includeTables.HasRules && !includeTables.IsMatch(row.Schema, row.Name))
            {
                continue;
            }

            if (excludeTables.IsMatch(row.Schema, row.Name))
            {
                continue;
            }

            columnLookup.TryGetValue(tableKey, out var columnsForTable);
            var columns = columnsForTable?.Select(col => new DatabaseColumn(
                    col.Column,
                    col.DataType,
                    col.IsNullable,
                    col.DefaultValue,
                    pkColumnSet.Contains((row.Schema, row.Name, col.Column)),
                    fkColumnSet.Contains((row.Schema, row.Name, col.Column)),
                    col.MaxLength,
                    col.NumericPrecision,
                    col.NumericScale,
                    col.Description))
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList() ?? new List<DatabaseColumn>();

            var table = new DatabaseTable(
                row.Schema,
                row.Name,
                row.Type,
                row.Description,
                columns,
                Array.Empty<DatabaseIndex>());

            tables.Add(table);
            includedTableKeys.Add(tableKey);
        }

        var filteredRelationships = foreignKeys
            .Where(fk => includedTableKeys.Contains($"{fk.FromSchema}.{fk.FromTable}") &&
                         includedTableKeys.Contains($"{fk.ToSchema}.{fk.ToTable}"))
            .Select(fk => new DatabaseRelationship(
                fk.Name,
                fk.FromSchema,
                fk.FromTable,
                fk.FromColumn,
                fk.ToSchema,
                fk.ToTable,
                fk.ToColumn,
                DatabaseRelationshipTypes.ForeignKey,
                fk.Description,
                false))
            .ToList();

        _logger.LogInformation("Loaded {TableCount} tables and {RelationshipCount} relationships from database.", tables.Count, filteredRelationships.Count);

        return new DatabaseSchemaSnapshot(tables, filteredRelationships, DateTimeOffset.UtcNow);
    }

    private static string BuildConnectionString(DatabaseConnection connection)
    {
        var builder = new SqlConnectionStringBuilder(connection.ConnectionString)
        {
            TrustServerCertificate = connection.TrustServerCertificate
        };

        return builder.ConnectionString;
    }

    private static HashSet<string>? BuildSchemaSet(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return null;
        }

        return new HashSet<string>(values.Select(v => v.Trim()), StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<List<TableRow>> LoadTablesAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        const string sql = """
SELECT
    s.name AS SchemaName,
    o.name AS TableName,
    o.type_desc AS TableType,
    CAST(ep.value AS nvarchar(4000)) AS Description
FROM sys.objects AS o
JOIN sys.schemas AS s ON o.schema_id = s.schema_id
LEFT JOIN sys.extended_properties AS ep
    ON ep.major_id = o.object_id
    AND ep.minor_id = 0
    AND ep.name = 'MS_Description'
WHERE o.type IN ('U', 'V')
  AND o.is_ms_shipped = 0;
""";

        await using var command = new SqlCommand(sql, connection)
        {
            CommandType = CommandType.Text
        };

        var results = new List<TableRow>();

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new TableRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        return results;
    }

    private static async Task<List<ColumnRow>> LoadColumnsAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        const string sql = """
SELECT
    s.name AS SchemaName,
    o.name AS TableName,
    c.name AS ColumnName,
    t.name AS DataType,
    c.max_length,
    c.precision,
    c.scale,
    c.is_nullable,
    CAST(ep.value AS nvarchar(4000)) AS Description,
    dc.definition AS DefaultValue
FROM sys.columns AS c
JOIN sys.objects AS o ON c.object_id = o.object_id
JOIN sys.schemas AS s ON o.schema_id = s.schema_id
JOIN sys.types AS t ON c.user_type_id = t.user_type_id
LEFT JOIN sys.extended_properties AS ep ON ep.major_id = c.object_id AND ep.minor_id = c.column_id AND ep.name = 'MS_Description'
LEFT JOIN sys.default_constraints AS dc ON dc.object_id = c.default_object_id
WHERE o.type IN ('U', 'V')
  AND o.is_ms_shipped = 0;
""";

        await using var command = new SqlCommand(sql, connection)
        {
            CommandType = CommandType.Text
        };

        var results = new List<ColumnRow>();

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new ColumnRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? (int?)null : reader.GetInt16(4),
                reader.IsDBNull(5) ? (int?)null : (int)reader.GetByte(5),
                reader.IsDBNull(6) ? (int?)null : (int)reader.GetByte(6),
                reader.GetBoolean(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9)));
        }

        return results;
    }

    private static async Task<List<(string Schema, string Table, string Column)>> LoadPrimaryKeysAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        const string sql = """
SELECT
    s.name AS SchemaName,
    t.name AS TableName,
    c.name AS ColumnName
FROM sys.indexes AS i
JOIN sys.index_columns AS ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
JOIN sys.tables AS t ON t.object_id = i.object_id
JOIN sys.schemas AS s ON s.schema_id = t.schema_id
WHERE i.is_primary_key = 1;
""";

        await using var command = new SqlCommand(sql, connection)
        {
            CommandType = CommandType.Text
        };

        var results = new List<(string, string, string)>();

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return results;
    }

    private static async Task<List<ForeignKeyRow>> LoadForeignKeysAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        const string sql = """
SELECT
    fk.name AS ConstraintName,
    schFrom.name AS FromSchema,
    tabFrom.name AS FromTable,
    colFrom.name AS FromColumn,
    schTo.name AS ToSchema,
    tabTo.name AS ToTable,
    colTo.name AS ToColumn,
    CAST(ep.value AS nvarchar(4000)) AS Description
FROM sys.foreign_keys AS fk
JOIN sys.foreign_key_columns AS fkc ON fk.object_id = fkc.constraint_object_id
JOIN sys.tables AS tabFrom ON fkc.parent_object_id = tabFrom.object_id
JOIN sys.schemas AS schFrom ON tabFrom.schema_id = schFrom.schema_id
JOIN sys.columns AS colFrom ON colFrom.object_id = tabFrom.object_id AND colFrom.column_id = fkc.parent_column_id
JOIN sys.tables AS tabTo ON fkc.referenced_object_id = tabTo.object_id
JOIN sys.schemas AS schTo ON tabTo.schema_id = schTo.schema_id
JOIN sys.columns AS colTo ON colTo.object_id = tabTo.object_id AND colTo.column_id = fkc.referenced_column_id
LEFT JOIN sys.extended_properties AS ep ON ep.major_id = fk.object_id AND ep.minor_id = 0 AND ep.name = 'MS_Description'
WHERE fk.is_ms_shipped = 0;
""";

        await using var command = new SqlCommand(sql, connection)
        {
            CommandType = CommandType.Text
        };

        var results = new List<ForeignKeyRow>();

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new ForeignKeyRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return results;
    }

    private sealed record TableRow(string Schema, string Name, string Type, string? Description);

    private sealed record ColumnRow(
        string Schema,
        string Table,
        string Column,
        string DataType,
        int? MaxLength,
        int? NumericPrecision,
        int? NumericScale,
        bool IsNullable,
        string? Description,
        string? DefaultValue);

    private sealed record ForeignKeyRow(
        string Name,
        string FromSchema,
        string FromTable,
        string FromColumn,
        string ToSchema,
        string ToTable,
        string ToColumn,
        string? Description);

    private sealed class TripleComparer : IEqualityComparer<(string Schema, string Table, string Column)>
    {
        public bool Equals((string Schema, string Table, string Column) x, (string Schema, string Table, string Column) y)
        {
            return string.Equals(x.Schema, y.Schema, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(x.Table, y.Table, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(x.Column, y.Column, StringComparison.OrdinalIgnoreCase);
        }

        public int GetHashCode((string Schema, string Table, string Column) obj)
        {
            return HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Schema),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Table),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Column));
        }
    }

    private sealed class TableFilter
    {
        private readonly HashSet<string> _exact;
        private readonly List<Regex> _patterns;

        private TableFilter(HashSet<string> exact, List<Regex> patterns)
        {
            _exact = exact;
            _patterns = patterns;
        }

        public bool HasRules => _exact.Count > 0 || _patterns.Count > 0;

        public static TableFilter Create(IReadOnlyList<string>? values)
        {
            var exact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var patterns = new List<Regex>();

            if (values is not null)
            {
                foreach (var raw in values)
                {
                    var value = raw?.Trim();
                    if (string.IsNullOrEmpty(value))
                    {
                        continue;
                    }

                    if (value.Contains('*', StringComparison.Ordinal))
                    {
                        patterns.Add(CreatePattern(value));
                    }
                    else
                    {
                        exact.Add(value);
                    }
                }
            }

            return new TableFilter(exact, patterns);
        }

        public bool IsMatch(string schema, string table)
        {
            if (!HasRules)
            {
                return false;
            }

            var key = $"{schema}.{table}";

            if (_exact.Contains(key))
            {
                return true;
            }

            for (var i = 0; i < _patterns.Count; i++)
            {
                if (_patterns[i].IsMatch(key))
                {
                    return true;
                }
            }

            return false;
        }

        private static Regex CreatePattern(string value)
        {
            var escaped = Regex.Escape(value)
                .Replace("\\*", ".*", StringComparison.Ordinal);

            return new Regex($"^{escaped}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        }
    }
}

