using CoDo.Application.Abstractions;
using CoDo.Domain.Configuration;
using CoDo.Infrastructure.Git;
using Microsoft.Extensions.FileSystemGlobbing;
using Microsoft.Extensions.FileSystemGlobbing.Abstractions;
using Microsoft.Extensions.Logging;

namespace CoDo.Infrastructure.Discovery;

public sealed class FileDiscoveryService : IFileDiscoveryService
{
    private readonly GitService _gitService;
    private readonly ILogger<FileDiscoveryService> _logger;

    public FileDiscoveryService(GitService gitService, ILogger<FileDiscoveryService> logger)
    {
        _gitService = gitService;
        _logger = logger;
    }

    public Task<IReadOnlyCollection<string>> DiscoverAsync(Config config, CancellationToken cancellationToken)
    {
        var all = new List<string>();

        foreach (var source in config.Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (effectiveRoot, repoRootForDiff) = ResolveRoots(source);

            if (!Directory.Exists(effectiveRoot))
            {
                _logger.LogWarning("Source root {Root} does not exist for source {SourceName}.", effectiveRoot, source.Name);
                continue;
            }

            var matcher = new Matcher(StringComparison.OrdinalIgnoreCase);
            if (source.Include is { Count: > 0 })
            {
                foreach (var include in source.Include)
                {
                    matcher.AddInclude(include);
                }
            }
            else
            {
                matcher.AddInclude("**/*.*");
            }

            if (source.Exclude is { Count: > 0 })
            {
                foreach (var exclude in source.Exclude)
                {
                    matcher.AddExclude(exclude);
                }
            }

            var res = matcher.Execute(new DirectoryInfoWrapper(new DirectoryInfo(effectiveRoot)));
            var files = res.Files
                .Select(f => Path.GetFullPath(Path.Combine(effectiveRoot, f.Path)))
                .ToList();

            if (config.Run.Incremental)
            {
                files = _gitService.FilterChanged(files, repoRoot: repoRootForDiff);
            }

            all.AddRange(files);
        }

        var distinct = all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return Task.FromResult<IReadOnlyCollection<string>>(distinct);
    }

    private (string EffectiveRoot, string RepoRoot) ResolveRoots(Source source)
    {
        if (!string.IsNullOrWhiteSpace(source.Repo))
        {
            var repoRoot = _gitService.MaterializeSource(source.Repo!, source.Ref, source.SubDir);
            return (repoRoot, repoRoot);
        }

        var effective = Path.GetFullPath(source.Root);
        return (effective, Directory.GetCurrentDirectory());
    }
}

