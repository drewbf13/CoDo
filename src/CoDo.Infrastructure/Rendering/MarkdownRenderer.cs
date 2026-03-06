using CoDo.Application.Abstractions;
using CoDo.Domain.Configuration;
using CoDo.Domain.Generation;

namespace CoDo.Infrastructure.Rendering;

public sealed class MarkdownRenderer : IRenderer
{
    public GeneratedDoc Render(Config config, SectionHit hit, string generatedMarkdown)
    {
        var safeRel = hit.FilePath.TrimStart('.', '/');
        var displayTitle = GetDisplayTitle(config, hit, safeRel);
        var name = $"{safeRel}__{Slug(hit.SectionName)}.md";

        var md = (generatedMarkdown ?? string.Empty).Trim();
        if (md.StartsWith("# "))
        {
            var lines = md.Split('\n');
            if (lines.Length > 0)
            {
                lines[0] = $"# {displayTitle}";
                md = string.Join('\n', lines);
            }
        }
        else
        {
            md = $"# {displayTitle}\n\n## {hit.SectionName}\n\n{md}";
        }

        return new GeneratedDoc(name, md);
    }

    private static string Slug(string value)
    {
        var cleaned = new string(value.ToLowerInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')
            .ToArray());

        while (cleaned.Contains("--", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("--", "-", StringComparison.Ordinal);
        }

        return cleaned.Trim('-');
    }

    private static string GetDisplayTitle(Config config, SectionHit hit, string fallback)
    {
        var source = config.Sources.FirstOrDefault(s => s.Name.Equals(hit.SourceName, StringComparison.OrdinalIgnoreCase));
        if (source?.Aliases is not { Count: > 0 })
        {
            return fallback;
        }

        var normPath = hit.FilePath.Replace('\\', '/').TrimStart('.', '/');

        foreach (var kvp in source.Aliases)
        {
            var key = (kvp.Key ?? string.Empty).TrimStart('.', '/').Replace('\\', '/');
            if (key.Length == 0)
            {
                continue;
            }

            if (normPath.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return kvp.Value;
            }

            if (normPath.EndsWith(key, StringComparison.OrdinalIgnoreCase))
            {
                return kvp.Value;
            }

            var keyIndex = normPath.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (keyIndex >= 0)
            {
                var beforeChar = keyIndex > 0 ? normPath[keyIndex - 1] : '/';
                if (beforeChar is '/' or '\\' || keyIndex == 0)
                {
                    return kvp.Value;
                }
            }
        }

        return fallback;
    }
}

