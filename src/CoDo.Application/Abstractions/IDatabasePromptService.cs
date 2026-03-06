using CoDo.Domain.Database;

namespace CoDo.Application.Abstractions;

public interface IDatabasePromptService
{
    Task<string> GenerateDatabaseOverviewAsync(DatabaseOverviewPromptInput input, CancellationToken cancellationToken);

    Task<string> GenerateTableDocumentationAsync(DatabaseTablePromptInput input, CancellationToken cancellationToken);

    Task<DatabaseQueryResponse> GenerateReadOnlyQueryAsync(DatabaseQueryPromptInput input, CancellationToken cancellationToken);

    Task<DatabaseQueryResponse> RefineQueryAsync(DatabaseQueryRefinementInput input, CancellationToken cancellationToken);
}

