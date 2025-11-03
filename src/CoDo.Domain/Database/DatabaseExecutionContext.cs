namespace CoDo.Domain.Database;

/// <summary>
/// Execution context for database operations. In TUI mode, this is typically null/default.
/// In API/SaaS mode, this would contain user/tenant identifiers for multi-tenant storage.
/// </summary>
public sealed record DatabaseExecutionContext(
    string? UserId = null,
    string? TenantId = null,
    Dictionary<string, string>? Metadata = null)
{
    public static DatabaseExecutionContext Default { get; } = new();
}

