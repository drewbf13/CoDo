using CoDo.Application.Abstractions;
using CoDo.Domain.Database;
using Microsoft.Extensions.Logging;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace CoDo.Infrastructure.Configuration;

public sealed class DatabaseYamlConfigProvider : IDatabaseConfigProvider
{
    private static readonly string[] DefaultCandidates =
    [
        ".codo/db/dbdocs.yaml",
        "dbdocs.yaml",
        "dbdocs.sample.yaml"
    ];

    private readonly ILogger<DatabaseYamlConfigProvider> _logger;

    public DatabaseYamlConfigProvider(ILogger<DatabaseYamlConfigProvider> logger)
    {
        _logger = logger;
    }

    public async Task<DatabaseDocumentationConfig> LoadAsync(string? pathOverride, DatabaseExecutionContext? context = null, CancellationToken cancellationToken = default)
    {
        var path = ResolvePath(pathOverride);

        _logger.LogInformation("Loading database documentation configuration from {ConfigPath}.", path);

        await using var stream = File.OpenRead(path);
        using var reader = new StreamReader(stream);
        var yaml = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        var config = deserializer.Deserialize<DatabaseDocumentationConfig>(yaml)
                     ?? throw new InvalidOperationException($"Database config '{path}' is empty or invalid.");

        config.RawYaml = yaml;
        config.BaseDirectory = Path.GetDirectoryName(path);

        return config;
    }

    private static string ResolvePath(string? overridePath)
    {
        var candidates = new List<string>();

        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            candidates.Add(overridePath);
        }

        candidates.AddRange(DefaultCandidates);

        foreach (var candidate in candidates)
        {
            var fullPath = Path.GetFullPath(candidate);
            if (File.Exists(fullPath))
            {
                return fullPath;
            }
        }

        throw new FileNotFoundException("Unable to locate database documentation configuration file.", overridePath ?? DefaultCandidates.First());
    }
}

