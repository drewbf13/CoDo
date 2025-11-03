using CoDo.Domain.Database;

namespace CoDo.Application.Abstractions;

/// <summary>
/// Provides database documentation configuration.
/// In TUI mode: File-based implementation loads from YAML files.
/// In API/SaaS mode: Database-backed implementation loads per-user/tenant configs.
/// </summary>
public interface IDatabaseConfigProvider
{
    /// <summary>
    /// Loads database documentation configuration.
    /// </summary>
    /// <param name="path">Config file path (TUI mode) or config identifier (API mode). Can be null for defaults.</param>
    /// <param name="context">Execution context containing user/tenant info (null for TUI/default).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Database documentation configuration.</returns>
    Task<DatabaseDocumentationConfig> LoadAsync(string? path, DatabaseExecutionContext? context = null, CancellationToken cancellationToken = default);
}

