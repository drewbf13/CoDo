using CoDo.Domain.Database;

namespace CoDo.Application.Abstractions;

public interface IDatabaseQueryExecutor
{
    Task<DatabaseQueryExecutionResult> ExecuteAsync(
        DatabaseDocumentationConfig config,
        string sql,
        string resolvedSql,
        IReadOnlyDictionary<string, string?> parameters,
        IReadOnlyDictionary<string, DatabaseQueryParameter>? parameterMetadata,
        int maxRows,
        CancellationToken cancellationToken);
}
