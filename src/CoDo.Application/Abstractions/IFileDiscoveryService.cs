using CoDo.Domain.Configuration;

namespace CoDo.Application.Abstractions;

public interface IFileDiscoveryService
{
    Task<IReadOnlyCollection<string>> DiscoverAsync(Config config, CancellationToken cancellationToken);
}

