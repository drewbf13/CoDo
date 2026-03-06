using CoDo.Domain.Database;

namespace CoDo.Application.Abstractions;

public interface IDatabaseDocumentWriter
{
    Task WriteAsync(DatabaseDocumentationConfig config, IReadOnlyList<RegionedDocument> documents, CancellationToken cancellationToken);
}

