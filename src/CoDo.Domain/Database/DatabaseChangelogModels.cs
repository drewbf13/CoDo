namespace CoDo.Domain.Database;

public sealed record TableChangelogEntry(
    DateTimeOffset Timestamp,
    string ChangeType,
    string Description);

public sealed record TableChangelog(
    string TableKey,
    IReadOnlyList<TableChangelogEntry> Entries,
    DatabaseTable? LastSnapshot = null);

