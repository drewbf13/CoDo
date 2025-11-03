using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CoDo.Application.Abstractions;
using CoDo.Domain.Database;
using Markdig;
using Microsoft.Extensions.Logging;

namespace CoDo.Infrastructure.Output;

public sealed class RegionedHtmlDocumentWriter : IDatabaseDocumentWriter
{
    private static readonly Regex ManualRegionRegex = new("<!--\\s*BEGIN MANUAL:(?<begin>[^>]+)\\s*-->\\s*(?<content>.*?)\\s*<!--\\s*END MANUAL:(?<end>[^>]+)\\s*-->", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly MarkdownPipeline MarkdownPipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .UseMathematics()
        .UseDiagrams()
        .Build();

    private readonly ILogger<RegionedHtmlDocumentWriter> _logger;

    public RegionedHtmlDocumentWriter(ILogger<RegionedHtmlDocumentWriter> logger)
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

            // Change extension from .md to .html
            var relPath = document.RelPath;
            if (relPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                relPath = relPath.Substring(0, relPath.Length - 3) + ".html";
            }
            else if (!relPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            {
                relPath += ".html";
            }

            var destination = Path.Combine(config.Output.Root, relPath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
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
        var htmlContent = new StringBuilder();
        htmlContent.AppendLine("<!DOCTYPE html>");
        htmlContent.AppendLine("<html lang=\"en\">");
        htmlContent.AppendLine("<head>");
        htmlContent.AppendLine("    <meta charset=\"UTF-8\">");
        htmlContent.AppendLine("    <meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\">");
        htmlContent.AppendLine("    <title>Database Documentation</title>");
        htmlContent.AppendLine("    <style>");
        htmlContent.AppendLine(GetDefaultStyles());
        htmlContent.AppendLine("    </style>");
        htmlContent.AppendLine("    <script src=\"https://cdn.jsdelivr.net/npm/mermaid@10/dist/mermaid.min.js\"></script>");
        htmlContent.AppendLine("    <script>mermaid.initialize({startOnLoad:true});</script>");
        htmlContent.AppendLine("</head>");
        htmlContent.AppendLine("<body>");
        htmlContent.AppendLine("    <div class=\"container\">");

        var markdownContent = document.Template;

        foreach (var region in document.Regions)
        {
            var token = $"{{{{region:{region.Id}}}}}";
            var replacement = region switch
            {
                GeneratedDocumentRegion generated => BuildGeneratedBlock(generated.Id, generated.Content),
                ManualDocumentRegion manual => BuildManualBlock(manual.Id, manual.Placeholder, existingContent),
                _ => string.Empty
            };

            markdownContent = markdownContent.Replace(token, replacement, StringComparison.Ordinal);
        }

        // Convert markdown to HTML
        var htmlBody = Markdown.ToHtml(markdownContent.Trim(), MarkdownPipeline);
        htmlContent.AppendLine(htmlBody);

        htmlContent.AppendLine("    </div>");
        htmlContent.AppendLine("</body>");
        htmlContent.AppendLine("</html>");

        return htmlContent.ToString();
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

    private static string GetDefaultStyles()
    {
        return @"
        * {
            margin: 0;
            padding: 0;
            box-sizing: border-box;
        }
        body {
            font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, 'Helvetica Neue', Arial, sans-serif;
            line-height: 1.6;
            color: #333;
            background-color: #f5f5f5;
            padding: 20px;
        }
        .container {
            max-width: 1200px;
            margin: 0 auto;
            background-color: white;
            padding: 40px;
            border-radius: 8px;
            box-shadow: 0 2px 4px rgba(0,0,0,0.1);
        }
        h1 {
            color: #2c3e50;
            border-bottom: 3px solid #3498db;
            padding-bottom: 10px;
            margin-bottom: 20px;
        }
        h2 {
            color: #34495e;
            margin-top: 30px;
            margin-bottom: 15px;
            border-bottom: 2px solid #ecf0f1;
            padding-bottom: 8px;
        }
        h3 {
            color: #555;
            margin-top: 20px;
            margin-bottom: 10px;
        }
        table {
            width: 100%;
            border-collapse: collapse;
            margin: 20px 0;
            background-color: white;
        }
        th {
            background-color: #3498db;
            color: white;
            padding: 12px;
            text-align: left;
            font-weight: 600;
        }
        td {
            padding: 10px 12px;
            border-bottom: 1px solid #ecf0f1;
        }
        tr:hover {
            background-color: #f8f9fa;
        }
        code {
            background-color: #f4f4f4;
            padding: 2px 6px;
            border-radius: 3px;
            font-family: 'Courier New', monospace;
            font-size: 0.9em;
        }
        pre {
            background-color: #2c3e50;
            color: #ecf0f1;
            padding: 15px;
            border-radius: 5px;
            overflow-x: auto;
            margin: 15px 0;
        }
        pre code {
            background-color: transparent;
            padding: 0;
            color: inherit;
        }
        blockquote {
            border-left: 4px solid #3498db;
            padding-left: 15px;
            margin: 15px 0;
            color: #666;
            font-style: italic;
        }
        a {
            color: #3498db;
            text-decoration: none;
        }
        a:hover {
            text-decoration: underline;
        }
        .mermaid {
            margin: 20px 0;
            text-align: center;
        }
        ";
    }
}

