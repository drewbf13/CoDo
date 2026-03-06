using CoDo.Domain.Database;

namespace CoDo.Application.Abstractions;

/// <summary>
/// Provides database query templates.
/// In TUI mode: File-based implementation loads from YAML files.
/// In API/SaaS mode: Database-backed implementation loads per-user/tenant templates.
/// </summary>
public interface IDatabaseQueryTemplateProvider
{
    /// <summary>
    /// Loads query templates from storage.
    /// </summary>
    /// <param name="config">Database documentation configuration.</param>
    /// <param name="context">Execution context containing user/tenant info (null for TUI/default).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Query template file or null if not found.</returns>
    Task<DatabaseQueryTemplateFile?> LoadAsync(
        DatabaseDocumentationConfig config,
        DatabaseExecutionContext? context = null,
        CancellationToken cancellationToken = default);
}

