namespace CoDo.Domain.Database;

public sealed record DatabaseOverviewPromptInput(
    DatabaseDocumentationConfig Config,
    DatabaseSchemaSnapshot Schema,
    string AggregatedContext,
    IReadOnlyList<DatabaseRelationship> Relationships);

public sealed record DatabaseTablePromptInput(
    DatabaseDocumentationConfig Config,
    DatabaseTable Table,
    IReadOnlyList<DatabaseRelationship> Relationships,
    string? Notes,
    IReadOnlyList<string> ContextDocuments,
    string AggregatedContext);

public sealed record DatabaseQueryPromptInput(
    DatabaseDocumentationConfig Config,
    DatabaseSchemaSnapshot Schema,
    IReadOnlyList<DatabaseRelationship> Relationships,
    DatabaseQueryRequest Request,
    string AggregatedContext,
    string? SavedQueryPrompt,
    string? SavedQueryId);

public sealed record DatabaseQueryRefinementInput(
    DatabaseDocumentationConfig Config,
    DatabaseSchemaSnapshot Schema,
    IReadOnlyList<DatabaseRelationship> Relationships,
    DatabaseQueryRefinementRequest Request,
    string AggregatedContext,
    string? SavedQueryPrompt,
    string? SavedQueryId);

