using CoDo.Application.Abstractions;
using CoDo.Domain.Database;

namespace CoDo.Infrastructure.Output;

public sealed class DatabaseDocumentWriterFactory : IDatabaseDocumentWriterFactory
{
    private readonly RegionedMarkdownDocumentWriter _markdownWriter;
    private readonly RegionedHtmlDocumentWriter _htmlWriter;

    public DatabaseDocumentWriterFactory(
        RegionedMarkdownDocumentWriter markdownWriter,
        RegionedHtmlDocumentWriter htmlWriter)
    {
        _markdownWriter = markdownWriter;
        _htmlWriter = htmlWriter;
    }

    public IDatabaseDocumentWriter CreateWriter(DatabaseDocumentationConfig config)
    {
        var format = config.Output.Format?.ToLowerInvariant() ?? "markdown";
        return format switch
        {
            "html" => _htmlWriter,
            "markdown" or _ => _markdownWriter
        };
    }
}

