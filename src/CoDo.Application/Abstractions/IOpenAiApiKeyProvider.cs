namespace CoDo.Application.Abstractions;

/// <summary>
/// Provides OpenAI API key from various sources (file, environment variable).
/// </summary>
public interface IOpenAiApiKeyProvider
{
    /// <summary>
    /// Gets the OpenAI API key, checking file storage first, then environment variable.
    /// </summary>
    string? GetApiKey();

    /// <summary>
    /// Sets the OpenAI API key, storing it in file storage.
    /// </summary>
    Task SetApiKeyAsync(string apiKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks if an API key is available.
    /// </summary>
    bool HasApiKey();
}

