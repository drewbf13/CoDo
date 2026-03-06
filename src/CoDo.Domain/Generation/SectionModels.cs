namespace CoDo.Domain.Generation;

public sealed record SectionHit(
    string SourceName,
    string FilePath,
    string Language,
    string SectionName,
    string Code,
    string? Context = null);

public sealed record GeneratedDoc(string RelPath, string Markdown);

