using System.Collections.Concurrent;
using CoDo.Application.Abstractions;
using CoDo.Domain.Configuration;
using CoDo.Domain.Generation;
using Microsoft.Extensions.Logging;

namespace CoDo.Application.Services;

public sealed class DocumentationGenerationService
{
    private readonly IConfigProvider _configProvider;
    private readonly IFileDiscoveryService _fileDiscoveryService;
    private readonly ISectionExtractor _sectionExtractor;
    private readonly IPromptService _promptService;
    private readonly IRenderer _renderer;
    private readonly IDocumentWriter _documentWriter;
    private readonly ILogger<DocumentationGenerationService> _logger;

    public DocumentationGenerationService(
        IConfigProvider configProvider,
        IFileDiscoveryService fileDiscoveryService,
        ISectionExtractor sectionExtractor,
        IPromptService promptService,
        IRenderer renderer,
        IDocumentWriter documentWriter,
        ILogger<DocumentationGenerationService> logger)
    {
        _configProvider = configProvider;
        _fileDiscoveryService = fileDiscoveryService;
        _sectionExtractor = sectionExtractor;
        _promptService = promptService;
        _renderer = renderer;
        _documentWriter = documentWriter;
        _logger = logger;
    }

    public async Task<DocumentationGenerationResult> GenerateAsync(DocumentationGenerationRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var config = await _configProvider.LoadAsync(request.ConfigPath, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Discovering files...");
        var files = await _fileDiscoveryService.DiscoverAsync(config, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Found {FileCount} candidate file(s).", files.Count);

        _logger.LogInformation("Extracting sections...");
        var hits = await _sectionExtractor.ExtractAsync(config, files, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Extracted {SectionCount} section(s).", hits.Count);

        var docs = new ConcurrentBag<GeneratedDoc>();
        var errors = new ConcurrentBag<string>();

        var parallelOptions = new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = Math.Max(1, config.Run.Parallelism)
        };

        await Parallel.ForEachAsync(hits, parallelOptions, async (hit, token) =>
        {
            try
            {
                var md = await _promptService.GenerateAsync(config, hit, token).ConfigureAwait(false);
                var doc = _renderer.Render(config, hit, md);
                docs.Add(doc);
            }
            catch (Exception ex)
            {
                var message = $"{hit.FilePath}::{hit.SectionName}: {ex.Message}";
                errors.Add(message);
                _logger.LogError(ex, "Generation failed for {FilePath}::{SectionName}", hit.FilePath, hit.SectionName);

                if (config.Run.FailOnUnmatchedSections)
                {
                    throw;
                }
            }
        }).ConfigureAwait(false);

        var orderedDocs = docs
            .OrderBy(d => d.RelPath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _logger.LogInformation("Writing {DocumentCount} doc(s) to {OutputPath} ...", orderedDocs.Count, config.Output.Path);
        await _documentWriter.WriteAsync(config, orderedDocs, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Done.");

        return new DocumentationGenerationResult(
            config,
            files.Count,
            hits.Count,
            orderedDocs.Count,
            errors.ToArray());
    }
}

