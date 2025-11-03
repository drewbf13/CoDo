using CoDo.Domain.Configuration;
using CoDo.Domain.Generation;

namespace CoDo.Application.Abstractions;

public interface IDocumentWriter
{
    Task WriteAsync(Config config, IReadOnlyCollection<GeneratedDoc> documents, CancellationToken cancellationToken);
}

