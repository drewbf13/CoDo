using CoDo.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace CoDo.Infrastructure.Llm;

public sealed class FileSystemOpenAiApiKeyProvider : IOpenAiApiKeyProvider
{
    private static readonly string ApiKeyFileName = ".codo/openai-api-key.txt";
    
    private readonly ILogger<FileSystemOpenAiApiKeyProvider> _logger;
    private readonly string _apiKeyFilePath;

    public FileSystemOpenAiApiKeyProvider(ILogger<FileSystemOpenAiApiKeyProvider> logger)
    {
        _logger = logger;
        _apiKeyFilePath = Path.GetFullPath(ApiKeyFileName);
    }

    public string? GetApiKey()
    {
        // Check file first
        if (File.Exists(_apiKeyFilePath))
        {
            try
            {
                var key = File.ReadAllText(_apiKeyFilePath).Trim();
                if (!string.IsNullOrWhiteSpace(key))
                {
                    _logger.LogDebug("Loaded OpenAI API key from file");
                    return key;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read API key from file {FilePath}", _apiKeyFilePath);
            }
        }

        // Fall back to environment variable
        var envKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        if (!string.IsNullOrWhiteSpace(envKey))
        {
            _logger.LogDebug("Loaded OpenAI API key from environment variable");
            return envKey;
        }

        return null;
    }

    public async Task SetApiKeyAsync(string apiKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("API key cannot be null or empty.", nameof(apiKey));
        }

        var directory = Path.GetDirectoryName(_apiKeyFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(_apiKeyFilePath, apiKey.Trim(), cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Saved OpenAI API key to {FilePath}", _apiKeyFilePath);
    }

    public bool HasApiKey()
    {
        return GetApiKey() is not null;
    }
}

