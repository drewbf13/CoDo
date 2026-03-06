namespace CoDo.Domain.Database;

public sealed record DatabaseSchemaSnapshot(
    IReadOnlyList<DatabaseTable> Tables,
    IReadOnlyList<DatabaseRelationship> Relationships,
    DateTimeOffset RetrievedAt);

public sealed record DatabaseTable(
    string Schema,
    string Name,
    string Type,
    string? Description,
    IReadOnlyList<DatabaseColumn> Columns,
    IReadOnlyList<DatabaseIndex> Indexes);

public sealed record DatabaseColumn(
    string Name,
    string DataType,
    bool IsNullable,
    string? DefaultValue,
    bool IsPrimaryKey,
    bool IsForeignKey,
    int? MaxLength,
    int? NumericPrecision,
    int? NumericScale,
    string? Description);

public sealed record DatabaseIndex(
    string Name,
    bool IsUnique,
    IReadOnlyList<string> Columns);

public sealed record DatabaseRelationship(
    string Name,
    string FromSchema,
    string FromTable,
    string FromColumn,
    string ToSchema,
    string ToTable,
    string ToColumn,
    string Type,
    string? Description,
    bool IsDeclarative);

public static class DatabaseRelationshipTypes
{
    public const string ForeignKey = "foreign-key";
    public const string Logical = "logical";
    public const string Convention = "convention";
}

