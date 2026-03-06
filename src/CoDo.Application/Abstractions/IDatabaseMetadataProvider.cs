using CoDo.Domain.Database;

namespace CoDo.Application.Abstractions;

public interface IDatabaseMetadataProvider
{
    Task<DatabaseSchemaSnapshot> LoadAsync(DatabaseDocumentationConfig config, CancellationToken cancellationToken);
}

