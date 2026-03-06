using CoDo.Domain.Database;

namespace CoDo.Application.Abstractions;

/// <summary>
/// Tracks database schema versions and changelogs.
/// In TUI mode: File-based implementation stores in JSON files.
/// In API/SaaS mode: Database-backed implementation stores per-user/tenant.
/// </summary>
public interface IDatabaseSchemaVersionTracker
{
    /// <summary>
    /// Loads table schema hashes for change detection.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> LoadTableHashesAsync(
        DatabaseDocumentationConfig config,
        DatabaseExecutionContext? context = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves table schema hashes for next run comparison.
    /// </summary>
    Task SaveTableHashesAsync(
        DatabaseDocumentationConfig config,
        IReadOnlyDictionary<string, string> tableHashes,
        DatabaseExecutionContext? context = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Computes a hash representing the current state of a table's schema.
    /// </summary>
    string ComputeTableHash(DatabaseTable table, IReadOnlyList<DatabaseRelationship> relationships);

    /// <summary>
    /// Loads changelogs for all tables.
    /// </summary>
    Task<IReadOnlyDictionary<string, TableChangelog>> LoadChangelogsAsync(
        DatabaseDocumentationConfig config,
        DatabaseExecutionContext? context = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves changelogs for all tables.
    /// </summary>
    Task SaveChangelogsAsync(
        DatabaseDocumentationConfig config,
        IReadOnlyDictionary<string, TableChangelog> changelogs,
        DatabaseExecutionContext? context = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Detects changes between current and previous table schemas.
    /// </summary>
    TableChangelogEntry? DetectChanges(
        DatabaseTable currentTable,
        IReadOnlyList<DatabaseRelationship> currentRelationships,
        DatabaseTable? previousTable,
        IReadOnlyList<DatabaseRelationship> previousRelationships);
}

