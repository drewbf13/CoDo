namespace CoDo.Domain.Configuration;

public sealed class Config
{
    public required string Version { get; init; }
    public required List<Source> Sources { get; init; } = new();
    public required Style Style { get; init; } = null!;
    public required Llm Llm { get; init; } = null!;
    public required Run Run { get; init; } = null!;
    public required Output Output { get; init; } = null!;
}

public sealed class Source
{
    public required string Name { get; init; }
    public required string Root { get; init; }
    public string? Repo { get; init; }
    public string? Ref { get; init; }
    public string? SubDir { get; init; }
    public List<string>? Include { get; init; }
    public List<string>? Exclude { get; init; }
    public Dictionary<string, string>? Aliases { get; init; }
    public List<SectionRule>? Sections { get; init; }
}

public sealed class SectionRule
{
    public required string Type { get; init; }
    public string? Name { get; init; }
    public string? Match { get; init; }
    public string? Pattern { get; init; }
    public string? Symbol { get; init; }
    public string? Context { get; init; }
}

public sealed class Style
{
    public required string Preset { get; init; }
    public required string Tone { get; init; }
    public required string Audience { get; init; }
    public List<string>? Include { get; init; }
}

public sealed class Llm
{
    public required string Provider { get; init; }
    public required string Model { get; init; }
    public int MaxTokens { get; init; } = 4000;
    public double Temperature { get; init; } = 0.2;
    public string? SystemPrompt { get; init; }
    public string? PromptTemplate { get; init; }
}

public sealed class Run
{
    public bool Incremental { get; init; } = true;
    public int Parallelism { get; init; } = 4;
    public bool FailOnUnmatchedSections { get; init; }
}

public sealed class Output
{
    public required string Path { get; init; }
}

