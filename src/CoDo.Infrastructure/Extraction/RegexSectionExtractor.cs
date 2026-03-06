using System.Text.RegularExpressions;
using CoDo.Application.Abstractions;
using CoDo.Domain.Configuration;
using CoDo.Domain.Generation;

namespace CoDo.Infrastructure.Extraction;

public sealed class RegexSectionExtractor : ISectionExtractor
{
    public Task<IReadOnlyCollection<SectionHit>> ExtractAsync(Config config, IReadOnlyCollection<string> files, CancellationToken cancellationToken)
    {
        var hits = new List<SectionHit>();

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var code = File.ReadAllText(file);
            var lang = InferLang(file);

            var source = FindSource(config, file);
            var rel = MakeRelativePath(file);

            if (source is not null && !string.IsNullOrWhiteSpace(source.Repo) && source.Include is not null)
            {
                rel = ExtractRepoRelativePath(file, source) ?? rel;
            }

            if (source?.Sections is not { Count: > 0 })
            {
                hits.Add(new SectionHit(source?.Name ?? "default", rel, lang, "Full File", code));
                continue;
            }

            foreach (var rule in source.Sections)
            {
                cancellationToken.ThrowIfCancellationRequested();

                switch (rule.Type)
                {
                    case "region":
                        ExtractRegions(source, rel, lang, code, rule, hits);
                        break;
                    case "regex":
                        ExtractRegexMatches(source, rel, lang, code, rule, hits);
                        break;
                    case "ast":
                        // TODO: Implement Roslyn-based extraction.
                        break;
                }
            }
        }

        return Task.FromResult<IReadOnlyCollection<SectionHit>>(hits);
    }

    private static void ExtractRegions(Source source, string rel, string lang, string code, SectionRule rule, ICollection<SectionHit> hits)
    {
        var anchor = string.IsNullOrWhiteSpace(rule.Match) ? "^#region " : rule.Match!;
        var rx = new Regex(@$"(?ms)^(?:{anchor}).*?\n(.*?)^\#endregion\s*$", RegexOptions.Multiline);

        foreach (Match match in rx.Matches(code))
        {
            var body = match.Groups[1].Value.Trim();
            if (!string.IsNullOrWhiteSpace(body))
            {
                hits.Add(new SectionHit(source.Name, rel, lang, rule.Name ?? "Region", body, rule.Context));
            }
        }
    }

    private static void ExtractRegexMatches(Source source, string rel, string lang, string code, SectionRule rule, ICollection<SectionHit> hits)
    {
        if (string.IsNullOrWhiteSpace(rule.Pattern))
        {
            return;
        }

        var rx = new Regex(rule.Pattern, RegexOptions.Singleline);
        foreach (Match match in rx.Matches(code))
        {
            var body = match.Value.Trim();
            if (!string.IsNullOrWhiteSpace(body))
            {
                hits.Add(new SectionHit(source.Name, rel, lang, rule.Name ?? "Regex Section", body, rule.Context));
            }
        }
    }

    private static Source? FindSource(Config config, string file)
    {
        foreach (var source in config.Sources)
        {
            if (string.IsNullOrWhiteSpace(source.Repo))
            {
                if (Path.GetFullPath(file).StartsWith(Path.GetFullPath(source.Root), StringComparison.OrdinalIgnoreCase))
                {
                    return source;
                }
            }
            else
            {
                if (MatchesIncludePatterns(source, file))
                {
                    return source;
                }
            }
        }

        return config.Sources.FirstOrDefault();
    }

    private static bool MatchesIncludePatterns(Source source, string file)
    {
        if (source.Include is null || source.Include.Count == 0)
        {
            return true;
        }

        var normalized = file.Replace('\\', '/');

        foreach (var pattern in source.Include)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                continue;
            }

            var normalizedPattern = pattern.Replace('\\', '/');

            if (normalized.EndsWith(normalizedPattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var fileName = Path.GetFileName(file);
            if (!string.IsNullOrEmpty(fileName) && normalizedPattern.Contains(fileName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(pattern);
            if (!string.IsNullOrEmpty(fileNameWithoutExtension) && normalized.Contains(fileNameWithoutExtension, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ExtractRepoRelativePath(string file, Source source)
    {
        var normalizedFile = file.Replace('\\', '/');

        foreach (var pattern in source.Include!)
        {
            var patternParts = pattern.Split('/');
            var lastPart = patternParts[^1];
            var lastIndex = normalizedFile.LastIndexOf(lastPart, StringComparison.OrdinalIgnoreCase);
            if (lastIndex < 0)
            {
                continue;
            }

            var segments = normalizedFile.Split('/');
            for (var i = 0; i < segments.Length; i++)
            {
                if (segments[i].Equals(patternParts[0], StringComparison.OrdinalIgnoreCase))
                {
                    return string.Join('/', segments.Skip(i));
                }
            }
        }

        return null;
    }

    private static string InferLang(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".cs" => "csharp",
        ".ts" => "typescript",
        ".js" => "javascript",
        ".sql" => "sql",
        ".vue" => "vue",
        _ => "text"
    };

    private static string MakeRelativePath(string fullPath)
        => Path.GetRelativePath(Directory.GetCurrentDirectory(), fullPath).Replace('\\', '/');
}

