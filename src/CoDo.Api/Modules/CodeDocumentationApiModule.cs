using CoDo.Application.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace CoDo.Api.Modules;

public sealed class CodeDocumentationApiModule : IApiModule
{
    public string Name => "code-docs";

    public string Description => "Generates Markdown documentation for source code sections.";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/code-docs")
            .WithTags("Code Documentation");

        group.MapPost("/generate", async (GenerateRequest request, DocumentationGenerationService service, CancellationToken cancellationToken) =>
        {
            try
            {
                var result = await service.GenerateAsync(new DocumentationGenerationRequest(request.ConfigPath), cancellationToken).ConfigureAwait(false);

                return Results.Ok(new GenerateResponse(
                    result.Config.Output.Path,
                    result.FileCount,
                    result.SectionCount,
                    result.DocumentCount,
                    result.Errors));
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
        .WithSummary("Generate documentation for configured code sections")
        .WithDescription("Runs the CoDo code documentation pipeline and returns summary statistics.");

    }

    private sealed record GenerateRequest(string? ConfigPath);

    private sealed record GenerateResponse(
        string OutputPath,
        int Files,
        int Sections,
        int Documents,
        IReadOnlyCollection<string> Errors)
    {
        public bool HasErrors => Errors.Count > 0;
    }
}

