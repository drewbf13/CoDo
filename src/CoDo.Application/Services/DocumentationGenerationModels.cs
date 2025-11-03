using CoDo.Domain.Configuration;

namespace CoDo.Application.Services;

public sealed record DocumentationGenerationRequest(string? ConfigPath = null);

public sealed record DocumentationGenerationResult(
    Config Config,
    int FileCount,
    int SectionCount,
    int DocumentCount,
    IReadOnlyCollection<string> Errors)
{
    public bool HasErrors => Errors.Count > 0;
}

