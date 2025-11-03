using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Linq;
using CoDo.Application.Abstractions;
using CoDo.Domain.Configuration;
using CoDo.Domain.Generation;
using Microsoft.Extensions.Logging;

namespace CoDo.Infrastructure.Llm;

public sealed class OpenAiPromptService : IPromptService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<OpenAiPromptService> _logger;
    private readonly IOpenAiApiKeyProvider _apiKeyProvider;

    public OpenAiPromptService(HttpClient httpClient, IOpenAiApiKeyProvider apiKeyProvider, ILogger<OpenAiPromptService> logger)
    {
        _httpClient = httpClient;
        _apiKeyProvider = apiKeyProvider;
        _logger = logger;
    }

    public async Task<string> GenerateAsync(Config config, SectionHit hit, CancellationToken cancellationToken)
    {
        if (!string.Equals(config.Llm.Provider, "openai", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException($"LLM provider '{config.Llm.Provider}' not supported.");
        }

        var prompt = BuildPrompt(config, hit);
        var apiKey = _apiKeyProvider.GetApiKey()
                     ?? throw new InvalidOperationException("OPENAI_API_KEY not set. Set it via TUI menu or environment variable.");

        var body = new
        {
            model = config.Llm.Model,
            messages = new object[]
            {
                new { role = "system", content = config.Llm.SystemPrompt ?? string.Empty },
                new { role = "user", content = prompt }
            },
            temperature = config.Llm.Temperature,
            max_tokens = config.Llm.MaxTokens
        };

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions")
                {
                    Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
                };

                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

                using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var json = await JsonDocument.ParseAsync(contentStream, cancellationToken: cancellationToken).ConfigureAwait(false);

                return json.RootElement
                    .GetProperty("choices")[0]
                    .GetProperty("message")
                    .GetProperty("content")
                    .GetString() ?? string.Empty;
            }
            catch (Exception ex) when (attempt < 3)
            {
                _logger.LogWarning(ex, "OpenAI request failed (attempt {Attempt}/3). Retrying...", attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException("LLM request failed after retries.");
    }

    private static string BuildPrompt(Config config, SectionHit hit)
    {
        var includes = string.Join(",", config.Style.Include ?? Enumerable.Empty<string>());
        var template = config.Llm.PromptTemplate ?? "Document:\nFILE={{file_path}}\nSECTION={{section_name}}\nCODE:\n```{{language}}\n{{code}}\n```";

        return template
            .Replace("{{file_path}}", hit.FilePath)
            .Replace("{{section_name}}", hit.SectionName)
            .Replace("{{language}}", hit.Language)
            .Replace("{{code}}", hit.Code)
            .Replace("{{context}}", hit.Context ?? string.Empty)
            .Replace("{{preset}}", config.Style.Preset)
            .Replace("{{tone}}", config.Style.Tone)
            .Replace("{{audience}}", config.Style.Audience)
            .Replace("{{includes}}", includes);
    }
}

