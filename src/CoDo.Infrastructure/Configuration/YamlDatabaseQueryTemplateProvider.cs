using CoDo.Application.Abstractions;
using CoDo.Domain.Database;
using Microsoft.Extensions.Logging;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace CoDo.Infrastructure.Configuration;

public sealed class YamlDatabaseQueryTemplateProvider : IDatabaseQueryTemplateProvider
{
    private readonly ILogger<YamlDatabaseQueryTemplateProvider> _logger;

    public YamlDatabaseQueryTemplateProvider(ILogger<YamlDatabaseQueryTemplateProvider> logger)
    {
        _logger = logger;
    }

    public async Task<DatabaseQueryTemplateFile?> LoadAsync(DatabaseDocumentationConfig config, DatabaseExecutionContext? context = null, CancellationToken cancellationToken = default)
    {
        var path = config.Queries?.QueriesPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var resolved = ResolvePath(config.BaseDirectory, path);
        if (!File.Exists(resolved))
        {
            _logger.LogWarning("Queries file {QueriesPath} was not found; skipping saved queries.", resolved);
            return null;
        }

        _logger.LogInformation("Loading database query templates from {QueriesPath}.", resolved);

        await using var stream = File.OpenRead(resolved);
        using var reader = new StreamReader(stream);
        var yaml = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        return deserializer.Deserialize<DatabaseQueryTemplateFile>(yaml);
    }

    private static string ResolvePath(string? baseDirectory, string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
        {
            return relativePath;
        }

        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return Path.GetFullPath(relativePath);
        }

        return Path.GetFullPath(Path.Combine(baseDirectory, relativePath));
    }
}

