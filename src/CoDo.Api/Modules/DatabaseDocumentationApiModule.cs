using CoDo.Application.Services;
using CoDo.Domain.Database;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace CoDo.Api.Modules;

public sealed class DatabaseDocumentationApiModule : IApiModule
{
    public string Name => "db-docs";

    public string Description => "Database documentation generation and SQL assistant.";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/db-docs")
            .WithTags("Database Documentation");

        group.MapPost("/generate", async (DatabaseGenerateRequest request, DatabaseDocumentationService service, CancellationToken cancellationToken) =>
        {
            try
            {
                var result = await service.GenerateAsync(new DatabaseDocumentationRequest(request.ConfigPath), cancellationToken).ConfigureAwait(false);

                return Results.Ok(new DatabaseGenerateResponse(
                    result.Config.Output.Root,
                    result.Config.Output.OverviewFile,
                    result.TableCount,
                    result.RelationshipCount,
                    result.GeneratedDocuments));
            }
            catch (OperationCanceledException)
            {
                return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithSummary("Generate database documentation")
        .WithDescription("Runs database introspection and writes Markdown documentation with hashed regions.");

        group.MapGet("/queries", async (string? configPath, DatabaseDocumentationService service, CancellationToken cancellationToken) =>
        {
            try
            {
                var templates = await service.GetQueryTemplatesAsync(configPath, cancellationToken).ConfigureAwait(false);
                return Results.Ok(templates.Select(t => new QueryTemplateResponse(t.Id, t.Description ?? t.Prompt, t.Parameters)));
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithSummary("List saved queries")
        .WithDescription("Returns saved natural-language to SQL query templates defined in queries.yaml.");

        group.MapPost("/queries/run", async (DatabaseQueryExecutionRequest request, DatabaseDocumentationService service, CancellationToken cancellationToken) =>
        {
            try
            {
                var queryRequest = new DatabaseQueryRequest(
                    request.Prompt,
                    request.Parameters ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                    request.UseSavedQuery,
                    request.QueryId,
                    request.Execute,
                    request.MaxRows);

                var response = await service.GenerateQueryAsync(queryRequest, request.ConfigPath, cancellationToken).ConfigureAwait(false);
                return Results.Ok(response);
            }
            catch (OperationCanceledException)
            {
                return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithSummary("Generate read-only SQL")
        .WithDescription("Generates read-only SQL using either saved templates or ad-hoc prompts.");

        group.MapPost("/queries/refine", async (DatabaseQueryRefinementExecutionRequest request, DatabaseDocumentationService service, CancellationToken cancellationToken) =>
        {
            try
            {
                var refinementRequest = new DatabaseQueryRefinementRequest(
                    request.Prompt,
                    request.ExistingSql,
                    request.ExistingResolvedSql,
                    request.ExistingExplanation,
                    request.Parameters ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                    request.UseSavedQuery,
                    request.QueryId,
                    request.Execute,
                    request.MaxRows);

                var response = await service.RefineQueryAsync(refinementRequest, request.ConfigPath, cancellationToken).ConfigureAwait(false);
                return Results.Ok(response);
            }
            catch (OperationCanceledException)
            {
                return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithSummary("Refine existing SQL query")
        .WithDescription("Refines an existing SQL query based on new natural language instructions.");
    }

    private sealed record DatabaseGenerateRequest(string? ConfigPath);

    private sealed record DatabaseGenerateResponse(
        string OutputRoot,
        string OverviewFile,
        int Tables,
        int Relationships,
        IReadOnlyCollection<string> Documents);

    private sealed record QueryTemplateResponse(
        string Id,
        string Description,
        IReadOnlyList<DatabaseQueryParameter> Parameters);

    private sealed record DatabaseQueryExecutionRequest(
        string Prompt,
        bool UseSavedQuery,
        string? QueryId,
        string? ConfigPath,
        IReadOnlyDictionary<string, string>? Parameters,
        bool Execute = false,
        int? MaxRows = null);

    private sealed record DatabaseQueryRefinementExecutionRequest(
        string Prompt,
        string ExistingSql,
        string? ExistingResolvedSql = null,
        string? ExistingExplanation = null,
        bool UseSavedQuery = false,
        string? QueryId = null,
        string? ConfigPath = null,
        IReadOnlyDictionary<string, string>? Parameters = null,
        bool Execute = false,
        int? MaxRows = null);
}

