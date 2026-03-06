using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CoDo.Application.Abstractions;
using CoDo.Domain.Database;
using Microsoft.Extensions.Logging;

namespace CoDo.Infrastructure.Llm;

public sealed class OpenAiDatabasePromptService : IDatabasePromptService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly HttpClient _httpClient;
    private readonly ILogger<OpenAiDatabasePromptService> _logger;
    private readonly IOpenAiApiKeyProvider _apiKeyProvider;

    public OpenAiDatabasePromptService(HttpClient httpClient, IOpenAiApiKeyProvider apiKeyProvider, ILogger<OpenAiDatabasePromptService> logger)
    {
        _httpClient = httpClient;
        _apiKeyProvider = apiKeyProvider;
        _logger = logger;
    }

    public Task<string> GenerateDatabaseOverviewAsync(DatabaseOverviewPromptInput input, CancellationToken cancellationToken)
    {
        var prompt = BuildOverviewPrompt(input);
        return SendAsync(input.Config.Prompting, prompt, cancellationToken);
    }

    public Task<string> GenerateTableDocumentationAsync(DatabaseTablePromptInput input, CancellationToken cancellationToken)
    {
        var prompt = BuildTablePrompt(input);
        return SendAsync(input.Config.Prompting, prompt, cancellationToken);
    }

    public async Task<DatabaseQueryResponse> GenerateReadOnlyQueryAsync(DatabaseQueryPromptInput input, CancellationToken cancellationToken)
    {
        var prompt = BuildQueryPrompt(input);
        var response = await SendAsync(input.Config.Prompting, prompt, cancellationToken).ConfigureAwait(false);
        var payload = ExtractJsonPayload(response);

        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            var sql = root.TryGetProperty("sql", out var sqlElement) ? sqlElement.GetString() ?? string.Empty : string.Empty;
            var explanation = root.TryGetProperty("explanation", out var expElement) ? expElement.GetString() ?? string.Empty : string.Empty;

            var trimmedSql = sql.Trim();
            return new DatabaseQueryResponse(
                trimmedSql,
                trimmedSql,
                explanation.Trim(),
                !string.IsNullOrWhiteSpace(input.SavedQueryId),
                input.SavedQueryId);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to parse JSON response from OpenAI for SQL generation. Returning raw content.");
            var fallback = payload.Trim();
            return new DatabaseQueryResponse(
                fallback,
                fallback,
                string.Empty,
                !string.IsNullOrWhiteSpace(input.SavedQueryId),
                input.SavedQueryId);
        }
    }

    public async Task<DatabaseQueryResponse> RefineQueryAsync(DatabaseQueryRefinementInput input, CancellationToken cancellationToken)
    {
        var prompt = BuildRefinementPrompt(input);
        var response = await SendAsync(input.Config.Prompting, prompt, cancellationToken).ConfigureAwait(false);
        var payload = ExtractJsonPayload(response);

        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            var sql = root.TryGetProperty("sql", out var sqlElement) ? sqlElement.GetString() ?? string.Empty : string.Empty;
            var explanation = root.TryGetProperty("explanation", out var expElement) ? expElement.GetString() ?? string.Empty : string.Empty;

            var trimmedSql = sql.Trim();

            return new DatabaseQueryResponse(
                trimmedSql,
                trimmedSql,
                explanation.Trim(),
                !string.IsNullOrWhiteSpace(input.SavedQueryId),
                input.SavedQueryId);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to parse JSON response from OpenAI for SQL refinement. Returning raw content.");
            var fallback = payload.Trim();

            return new DatabaseQueryResponse(
                fallback,
                fallback,
                string.Empty,
                !string.IsNullOrWhiteSpace(input.SavedQueryId),
                input.SavedQueryId);
        }
    }

    private async Task<string> SendAsync(DatabasePrompting prompting, string prompt, CancellationToken cancellationToken)
    {
        if (!string.Equals(prompting.Provider, "openai", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException($"LLM provider '{prompting.Provider}' is not supported for database documentation.");
        }

        var systemPrompt = string.IsNullOrWhiteSpace(prompting.SystemPrompt)
            ? "You are a senior database architect. Produce accurate, concise documentation and read-only T-SQL when asked."
            : prompting.SystemPrompt;

        var body = new
        {
            model = prompting.Model,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = prompt }
            },
            temperature = prompting.Temperature,
            max_tokens = prompting.MaxTokens
        };

        var apiKey = _apiKeyProvider.GetApiKey()
                     ?? throw new InvalidOperationException("OPENAI_API_KEY not set. Set it via TUI menu or environment variable.");

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions")
                {
                    Content = new StringContent(JsonSerializer.Serialize(body, SerializerOptions), Encoding.UTF8, "application/json")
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

        throw new InvalidOperationException("OpenAI request failed after retries.");
    }

    private static string BuildOverviewPrompt(DatabaseOverviewPromptInput input)
    {
        var template = input.Config.Prompting.Templates.DatabaseOverview ?? DefaultOverviewTemplate;
        var relationshipsJson = JsonSerializer.Serialize(input.Relationships.Select(r => new
        {
            r.Name,
            r.Type,
            From = $"{r.FromSchema}.{r.FromTable}.{r.FromColumn}",
            To = $"{r.ToSchema}.{r.ToTable}.{r.ToColumn}",
            r.Description
        }), SerializerOptions);

        var tablesJson = JsonSerializer.Serialize(input.Schema.Tables.Select(t => new
        {
            t.Schema,
            t.Name,
            t.Type,
            ColumnCount = t.Columns.Count
        }), SerializerOptions);

        return template
            .Replace("{{context}}", input.AggregatedContext ?? string.Empty, StringComparison.Ordinal)
            .Replace("{{tables_json}}", tablesJson, StringComparison.Ordinal)
            .Replace("{{relationships_json}}", relationshipsJson, StringComparison.Ordinal);
    }

    private static string BuildTablePrompt(DatabaseTablePromptInput input)
    {
        var template = input.Config.Prompting.Templates.TableOverview ?? DefaultTableTemplate;
        var columnsJson = JsonSerializer.Serialize(input.Table.Columns.Select(c => new
        {
            c.Name,
            c.DataType,
            c.IsNullable,
            c.IsPrimaryKey,
            c.IsForeignKey,
            c.DefaultValue,
            c.Description
        }), SerializerOptions);

        var relationshipsJson = JsonSerializer.Serialize(input.Relationships.Select(r => new
        {
            r.Type,
            From = $"{r.FromSchema}.{r.FromTable}.{r.FromColumn}",
            To = $"{r.ToSchema}.{r.ToTable}.{r.ToColumn}",
            r.Description
        }), SerializerOptions);

        var note = input.Notes ?? "";
        var contextDocuments = input.ContextDocuments is { Count: > 0 }
            ? string.Join("\n---\n", input.ContextDocuments)
            : string.Empty;

        return template
            .Replace("{{table_name}}", $"{input.Table.Schema}.{input.Table.Name}", StringComparison.Ordinal)
            .Replace("{{table_type}}", input.Table.Type, StringComparison.Ordinal)
            .Replace("{{context}}", input.AggregatedContext ?? string.Empty, StringComparison.Ordinal)
            .Replace("{{columns_json}}", columnsJson, StringComparison.Ordinal)
            .Replace("{{relationships_json}}", relationshipsJson, StringComparison.Ordinal)
            .Replace("{{notes}}", note, StringComparison.Ordinal)
            .Replace("{{context_documents}}", contextDocuments, StringComparison.Ordinal);
    }

    private static string BuildQueryPrompt(DatabaseQueryPromptInput input)
    {
        var template = input.Config.Prompting.Templates.QueryGeneration ?? DefaultQueryTemplate;

        var tablesJson = JsonSerializer.Serialize(input.Schema.Tables.Select(t => new
        {
            t.Schema,
            t.Name,
            Columns = t.Columns.Select(c => new { c.Name, c.DataType, c.IsNullable })
        }), SerializerOptions);

        var relationshipsJson = JsonSerializer.Serialize(input.Relationships.Select(r => new
        {
            From = $"{r.FromSchema}.{r.FromTable}.{r.FromColumn}",
            To = $"{r.ToSchema}.{r.ToTable}.{r.ToColumn}",
            r.Type,
            r.Description
        }), SerializerOptions);

        var parametersJson = input.Request.Parameters is { Count: > 0 }
            ? JsonSerializer.Serialize(input.Request.Parameters, SerializerOptions)
            : "{}";

        return template
            .Replace("{{request}}", input.Request.Prompt, StringComparison.Ordinal)
            .Replace("{{saved_template}}", input.SavedQueryPrompt ?? string.Empty, StringComparison.Ordinal)
            .Replace("{{parameters_json}}", parametersJson, StringComparison.Ordinal)
            .Replace("{{context}}", input.AggregatedContext ?? string.Empty, StringComparison.Ordinal)
            .Replace("{{schema_json}}", tablesJson, StringComparison.Ordinal)
            .Replace("{{relationships_json}}", relationshipsJson, StringComparison.Ordinal);
    }

    private static string BuildRefinementPrompt(DatabaseQueryRefinementInput input)
    {
        var template = input.Config.Prompting.Templates.QueryRefinement ?? DefaultQueryRefinementTemplate;

        var tablesJson = JsonSerializer.Serialize(input.Schema.Tables.Select(t => new
        {
            t.Schema,
            t.Name,
            Columns = t.Columns.Select(c => new { c.Name, c.DataType, c.IsNullable })
        }), SerializerOptions);

        var relationshipsJson = JsonSerializer.Serialize(input.Relationships.Select(r => new
        {
            From = $"{r.FromSchema}.{r.FromTable}.{r.FromColumn}",
            To = $"{r.ToSchema}.{r.ToTable}.{r.ToColumn}",
            r.Type,
            r.Description
        }), SerializerOptions);

        var parametersJson = input.Request.Parameters is { Count: > 0 }
            ? JsonSerializer.Serialize(input.Request.Parameters, SerializerOptions)
            : "{}";

        var resolved = string.IsNullOrWhiteSpace(input.Request.ExistingResolvedSql)
            ? input.Request.ExistingSql
            : input.Request.ExistingResolvedSql;

        return template
            .Replace("{{context}}", input.AggregatedContext ?? string.Empty, StringComparison.Ordinal)
            .Replace("{{schema_json}}", tablesJson, StringComparison.Ordinal)
            .Replace("{{relationships_json}}", relationshipsJson, StringComparison.Ordinal)
            .Replace("{{parameters_json}}", parametersJson, StringComparison.Ordinal)
            .Replace("{{previous_sql}}", input.Request.ExistingSql, StringComparison.Ordinal)
            .Replace("{{previous_resolved_sql}}", resolved ?? string.Empty, StringComparison.Ordinal)
            .Replace("{{previous_explanation}}", input.Request.ExistingExplanation ?? string.Empty, StringComparison.Ordinal)
            .Replace("{{new_prompt}}", input.Request.Prompt, StringComparison.Ordinal)
            .Replace("{{saved_template}}", input.SavedQueryPrompt ?? string.Empty, StringComparison.Ordinal);
    }

    private const string DefaultOverviewTemplate = """
Document the database using the supplied information.
- Provide a high-level overview and intended purpose.
- Call out important schemas and entity groups.
- Mention critical relationships or data flows.
- Prefer concise Markdown.

CONTEXT:
{{context}}

TABLES (JSON):
{{tables_json}}

RELATIONSHIPS (JSON):
{{relationships_json}}
""";

    private const string DefaultTableTemplate = """
You document SQL Server tables. Provide:
- Purpose of the table and notable business rules.
- Any special behaviors hinted by columns or relationships.
- Call out important columns.
- Use Markdown sections/bullets.

DATABASE CONTEXT:
{{context}}

TABLE: {{table_name}} ({{table_type}})

TABLE NOTES:
{{notes}}

RELATED CONTEXT DOCUMENTS:
{{context_documents}}

COLUMNS (JSON):
{{columns_json}}

RELATIONSHIPS (JSON):
{{relationships_json}}
""";

    private const string DefaultQueryTemplate = """
You generate read-only T-SQL queries. Requirements:
- NEVER modify data (no INSERT/UPDATE/DELETE/MERGE/EXECUTE).
- Prefer SELECT with necessary joins.
- Apply WHERE clauses based on provided parameters.
- Return JSON with two fields: `sql` and `explanation`.

DATABASE CONTEXT:
{{context}}

SCHEMA SNAPSHOT (JSON):
{{schema_json}}

RELATIONSHIPS (JSON):
{{relationships_json}}

PARAMETERS (JSON):
{{parameters_json}}

SAVED QUERY TEMPLATE (if any):
{{saved_template}}

REQUEST:
{{request}}
""";

    private const string DefaultQueryRefinementTemplate = """
You previously generated the following read-only T-SQL query. Adjust it according to the new request while keeping it read-only and consistent with database conventions.

CURRENT SQL:
{{previous_sql}}

SQL WITH PARAMETERS APPLIED:
{{previous_resolved_sql}}

PREVIOUS EXPLANATION:
{{previous_explanation}}

NEW INSTRUCTIONS:
{{new_prompt}}

DATABASE CONTEXT:
{{context}}

SCHEMA SNAPSHOT (JSON):
{{schema_json}}

RELATIONSHIPS (JSON):
{{relationships_json}}

PARAMETERS (JSON):
{{parameters_json}}

SAVED QUERY TEMPLATE (if any):
{{saved_template}}

Respond with JSON containing `sql` and `explanation`.
""";

    private static string ExtractJsonPayload(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var trimmed = raw.Trim();
        trimmed = StripCodeFence(trimmed);

        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');

        if (start >= 0 && end >= start)
        {
            return trimmed.Substring(start, end - start + 1).Trim();
        }

        return trimmed;
    }

    private static string StripCodeFence(string value)
    {
        if (!value.StartsWith("```", StringComparison.Ordinal))
        {
            return value;
        }

        var newline = value.IndexOf('\n');
        if (newline < 0)
        {
            return value;
        }

        var withoutFence = value[(newline + 1)..];
        withoutFence = withoutFence.TrimEnd();

        if (withoutFence.EndsWith("```", StringComparison.Ordinal))
        {
            withoutFence = withoutFence[..^3];
        }
        else if (withoutFence.EndsWith("\n```", StringComparison.Ordinal))
        {
            withoutFence = withoutFence[..^4];
        }

        return withoutFence.Trim();
    }
}

