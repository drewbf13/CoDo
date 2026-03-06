using CoDo.Domain.Configuration;
using CoDo.Domain.Generation;

namespace CoDo.Application.Abstractions;

public interface IPromptService
{
    Task<string> GenerateAsync(Config config, SectionHit hit, CancellationToken cancellationToken);
}

