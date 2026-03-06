using CoDo.Application.Abstractions;
using CoDo.Domain.Configuration;
using Microsoft.Extensions.Logging;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace CoDo.Infrastructure.Configuration;

public sealed class YamlConfigProvider : IConfigProvider
{
    private static readonly string[] DefaultCandidates =
    [
        "codo.yaml",
        "codo.sample.yaml"
    ];

    private readonly ILogger<YamlConfigProvider> _logger;

    public YamlConfigProvider(ILogger<YamlConfigProvider> logger)
    {
        _logger = logger;
    }

    public async Task<Config> LoadAsync(string? overridePath, CancellationToken cancellationToken)
    {
        var path = ResolvePath(overridePath);

        _logger.LogInformation("Loading configuration from {ConfigPath}.", path);

        await using var stream = File.OpenRead(path);
        using var reader = new StreamReader(stream);
        var yaml = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .Build();

        return deserializer.Deserialize<Config>(yaml)
               ?? throw new InvalidOperationException($"Config file '{path}' is empty or invalid.");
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

        throw new FileNotFoundException("Unable to locate configuration file.", overridePath ?? DefaultCandidates.First());
    }
}

