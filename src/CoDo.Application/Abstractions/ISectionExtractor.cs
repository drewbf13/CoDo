using CoDo.Domain.Configuration;
using CoDo.Domain.Generation;

namespace CoDo.Application.Abstractions;

public interface ISectionExtractor
{
    Task<IReadOnlyCollection<SectionHit>> ExtractAsync(Config config, IReadOnlyCollection<string> files, CancellationToken cancellationToken);
}

