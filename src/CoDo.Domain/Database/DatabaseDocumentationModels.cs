namespace CoDo.Domain.Database;

public sealed record DatabaseDocumentationRequest(string? ConfigPath, bool ForceRegenerate = false, string? Format = null);

public sealed record DatabaseDocumentationResult(
    DatabaseDocumentationConfig Config,
    int TableCount,
    int RelationshipCount,
    IReadOnlyList<string> GeneratedDocuments,
    IReadOnlyList<string> Errors);

public sealed record DatabaseQueryRequest(
    string Prompt,
    IReadOnlyDictionary<string, string>? Parameters,
    bool UseSavedQuery = false,
    string? QueryId = null,
    bool Execute = false,
    int? MaxRows = null,
    string? ExistingSql = null,
    string? Refinement = null);

public sealed record DatabaseQueryResponse(
    string Sql,
    string ResolvedSql,
    string Explanation,
    bool FromSavedQuery,
    string? QueryId,
    DatabaseQueryExecutionResult? Execution = null);

public sealed record DatabaseQueryExecutionResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    int RowCount,
    bool Truncated,
    string Sql,
    string ResolvedSql);

public sealed record DatabaseQueryRefinementRequest(
    string Prompt,
    string ExistingSql,
    string? ExistingResolvedSql = null,
    string? ExistingExplanation = null,
    IReadOnlyDictionary<string, string>? Parameters = null,
    bool UseSavedQuery = false,
    string? QueryId = null,
    bool Execute = false,
    int? MaxRows = null);

