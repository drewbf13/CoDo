using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CoDo.Application.Abstractions;
using CoDo.Domain.Database;
using Microsoft.Extensions.Logging;

namespace CoDo.Infrastructure.Output;

public sealed class RegionedMarkdownDocumentWriter : IDatabaseDocumentWriter
{
    private static readonly Regex ManualRegionRegex = new("<!--\\s*BEGIN MANUAL:(?<begin>[^>]+)\\s*-->\\s*(?<content>.*?)\\s*<!--\\s*END MANUAL:(?<end>[^>]+)\\s*-->", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline);

    private readonly ILogger<RegionedMarkdownDocumentWriter> _logger;

    public RegionedMarkdownDocumentWriter(ILogger<RegionedMarkdownDocumentWriter> logger)
    {
        _logger = logger;
    }

    public async Task WriteAsync(DatabaseDocumentationConfig config, IReadOnlyList<RegionedDocument> documents, CancellationToken cancellationToken)
    {
        if (documents.Count == 0)
        {
            _logger.LogInformation("No database documents to write.");
            return;
        }

        Directory.CreateDirectory(config.Output.Root);

        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var destination = Path.Combine(config.Output.Root, document.RelPath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string? existingContent = null;
            if (File.Exists(destination))
            {
                existingContent = await File.ReadAllTextAsync(destination, cancellationToken).ConfigureAwait(false);
            }

            var composed = ComposeDocument(document, existingContent);
            await File.WriteAllTextAsync(destination, composed, cancellationToken).ConfigureAwait(false);

            _logger.LogInformation("Wrote database documentation: {Destination}", destination);
        }
    }

    private static string ComposeDocument(RegionedDocument document, string? existingContent)
    {
        var content = document.Template;

        foreach (var region in document.Regions)
        {
            var token = $"{{{{region:{region.Id}}}}}";
            var replacement = region switch
            {
                GeneratedDocumentRegion generated => BuildGeneratedBlock(generated.Id, generated.Content),
                ManualDocumentRegion manual => BuildManualBlock(manual.Id, manual.Placeholder, existingContent),
                _ => string.Empty
            };

            content = content.Replace(token, replacement, StringComparison.Ordinal);
        }

        content = NormalizeForWrite(content.Trim());
        if (!content.EndsWith(Environment.NewLine, StringComparison.Ordinal))
        {
            content += Environment.NewLine;
        }

        return content;
    }

    private static string BuildGeneratedBlock(string regionId, string content)
    {
        var trimmed = content.Trim();
        var canonical = NormalizeForHash(trimmed);
        var hash = ComputeSha256(canonical);
        var rendered = NormalizeForWrite(trimmed);

        var builder = new StringBuilder();
        builder.Append("<!-- BEGIN GENERATED:").Append(regionId).Append(" HASH:").Append(hash).Append(" -->");
        builder.Append(Environment.NewLine);
        builder.Append(rendered);
        if (!rendered.EndsWith(Environment.NewLine, StringComparison.Ordinal))
        {
            builder.Append(Environment.NewLine);
        }
        builder.Append("<!-- END GENERATED:").Append(regionId).Append(" -->");
        builder.Append(Environment.NewLine);
        return builder.ToString();
    }

    private static string BuildManualBlock(string regionId, string placeholder, string? existingContent)
    {
        var manualContent = ExtractManualContent(existingContent, regionId);
        var body = string.IsNullOrWhiteSpace(manualContent) ? placeholder : manualContent;
        var trimmed = body.Trim();
        body = NormalizeForWrite(trimmed);

        var builder = new StringBuilder();
        builder.Append("<!-- BEGIN MANUAL:").Append(regionId).Append(" -->");
        builder.Append(Environment.NewLine);
        builder.Append(body);
        if (!body.EndsWith(Environment.NewLine, StringComparison.Ordinal))
        {
            builder.Append(Environment.NewLine);
        }
        builder.Append("<!-- END MANUAL:").Append(regionId).Append(" -->");
        builder.Append(Environment.NewLine);
        return builder.ToString();
    }

    private static string? ExtractManualContent(string? existingContent, string regionId)
    {
        if (string.IsNullOrWhiteSpace(existingContent))
        {
            return null;
        }

        foreach (Match match in ManualRegionRegex.Matches(existingContent))
        {
            if (!match.Groups["begin"].Success || !match.Groups["end"].Success)
            {
                continue;
            }

            var begin = match.Groups["begin"].Value.Trim();
            var end = match.Groups["end"].Value.Trim();

            if (!string.Equals(begin, regionId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(end, regionId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return match.Groups["content"].Value.Trim();
        }

        return null;
    }

    private static string NormalizeForWrite(string value)
    {
        return value
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Replace("\n", Environment.NewLine, StringComparison.Ordinal);
    }

    private static string NormalizeForHash(string value)
    {
        return value
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);
    }

    private static string ComputeSha256(string value)
    {
        var buffer = Encoding.UTF8.GetBytes(value);
        var hash = SHA256.HashData(buffer);
        return Convert.ToHexString(hash);
    }
}

