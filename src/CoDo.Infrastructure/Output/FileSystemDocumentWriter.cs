using CoDo.Application.Abstractions;
using CoDo.Domain.Configuration;
using CoDo.Domain.Generation;
using Microsoft.Extensions.Logging;

namespace CoDo.Infrastructure.Output;

public sealed class FileSystemDocumentWriter : IDocumentWriter
{
    private readonly ILogger<FileSystemDocumentWriter> _logger;

    public FileSystemDocumentWriter(ILogger<FileSystemDocumentWriter> logger)
    {
        _logger = logger;
    }

    public async Task WriteAsync(Config config, IReadOnlyCollection<GeneratedDoc> documents, CancellationToken cancellationToken)
    {
        if (documents.Count == 0)
        {
            _logger.LogInformation("No documents to write.");
            return;
        }

        Directory.CreateDirectory(config.Output.Path);

        foreach (var doc in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var destination = Path.Combine(config.Output.Path, doc.RelPath);
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(destination, doc.Markdown, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Wrote {Document}", destination);
        }
    }
}

