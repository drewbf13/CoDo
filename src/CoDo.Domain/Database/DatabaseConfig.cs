namespace CoDo.Domain.Database;

public sealed class DatabaseDocumentationConfig
{
    public required string Version { get; init; }

    public required DatabaseConnection Connection { get; init; }

    public string? RawYaml { get; set; }

    public string? BaseDirectory { get; set; }

    public string? ConfigDirectory { get; init; }

    public List<string>? Schemas { get; init; }

    public List<string>? IncludeTables { get; init; }

    public List<string>? ExcludeTables { get; init; }

    public List<DatabaseContextFile>? ContextFiles { get; init; }

    public List<DatabaseObjectNote>? Notes { get; init; }

    public List<DatabaseRelationshipConfig>? Relationships { get; init; }

    public DatabasePrompting Prompting { get; init; } = new();

    public DatabaseOutput Output { get; init; } = new();

    public DatabaseQueryOptions? Queries { get; init; }

    public List<DatabaseColumnConvention>? Conventions { get; init; }

    public List<DatabaseDiagramGroup>? Diagrams { get; init; }
}

public sealed class DatabaseConnection
{
    public required string ConnectionString { get; init; }

    public bool TrustServerCertificate { get; init; }
}

public sealed class DatabaseContextFile
{
    public required string Path { get; init; }

    public string? Purpose { get; init; }
}

public sealed class DatabaseObjectNote
{
    public required string ObjectName { get; init; }

    public required string Note { get; init; }
}

public sealed class DatabaseRelationshipConfig
{
    public required string From { get; init; }

    public required string To { get; init; }

    public string? Description { get; init; }

    public string? Cardinality { get; init; }
}

public sealed class DatabaseColumnConvention
{
    public string? ColumnSuffix { get; init; }

    public string? ColumnPattern { get; init; }

    public required string TargetSchema { get; init; }

    public required string TargetTable { get; init; }

    public string TargetColumn { get; init; } = "Id";

    public string? RelationshipType { get; init; }

    public string? Description { get; init; }
}

public sealed class DatabasePrompting
{
    public string Provider { get; init; } = "openai";

    public string Model { get; init; } = "gpt-4o-mini";

    public double Temperature { get; init; } = 0.2;

    public int MaxTokens { get; init; } = 4000;

    public string? SystemPrompt { get; init; }

    public DatabasePromptTemplates Templates { get; init; } = new();
}

public sealed class DatabasePromptTemplates
{
    public string? DatabaseOverview { get; init; }

    public string? TableOverview { get; init; }

    public string? ColumnDetails { get; init; }

    public string? QueryGeneration { get; init; }

    public string? QueryRefinement { get; init; }
}

public sealed class DatabaseOutput
{
    public string Root { get; init; } = "out/db";

    public string OverviewFile { get; init; } = "Database.md";

    public string TablesDirectory { get; init; } = "tables";

    public string Format { get; init; } = "markdown"; // "markdown" or "html"

    public string DocumentFormat { get; init; } = "standard"; // "standard" (```mermaid) or "azdevops" (:::mermaid)
}

public sealed class DatabaseQueryOptions
{
    public string? QueriesPath { get; init; }

    public bool AllowAdHoc { get; init; } = true;
}

public sealed class DatabaseDiagramGroup
{
    public required string Name { get; init; }

    public List<string> Tables { get; init; } = new();

    public bool IncludeRelatedTables { get; init; } = false;
}

