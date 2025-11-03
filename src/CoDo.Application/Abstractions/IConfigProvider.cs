using CoDo.Domain.Configuration;

namespace CoDo.Application.Abstractions;

public interface IConfigProvider
{
    Task<Config> LoadAsync(string? overridePath, CancellationToken cancellationToken);
}

