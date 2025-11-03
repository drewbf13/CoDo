namespace CoDo.Domain.Database;

public sealed class DatabaseQueryTemplateFile
{
    public List<DatabaseQueryTemplate> Queries { get; init; } = new();
}

public sealed class DatabaseQueryTemplate
{
    public required string Id { get; init; }

    public required string Prompt { get; init; }

    public string? Description { get; init; }

    public List<DatabaseQueryParameter> Parameters { get; init; } = new();
}

public sealed class DatabaseQueryParameter
{
    public required string Name { get; init; }

    public string? Description { get; init; }

    public string? Type { get; init; }

    public bool Required { get; init; }
}

