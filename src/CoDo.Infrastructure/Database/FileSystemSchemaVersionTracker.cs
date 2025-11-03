using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoDo.Application.Abstractions;
using CoDo.Domain.Database;
using Microsoft.Extensions.Logging;

namespace CoDo.Infrastructure.Database;

public sealed class FileSystemSchemaVersionTracker : IDatabaseSchemaVersionTracker
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly ILogger<FileSystemSchemaVersionTracker> _logger;

    public FileSystemSchemaVersionTracker(ILogger<FileSystemSchemaVersionTracker> logger)
    {
        _logger = logger;
    }

    public async Task<IReadOnlyDictionary<string, string>> LoadTableHashesAsync(DatabaseDocumentationConfig config, DatabaseExecutionContext? context = null, CancellationToken cancellationToken = default)
    {
        var hashFile = GetHashFilePath(config);
        if (!File.Exists(hashFile))
        {
            _logger.LogDebug("No schema version file found at {HashFile}", hashFile);
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var json = await File.ReadAllTextAsync(hashFile, cancellationToken).ConfigureAwait(false);
            var data = JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonOptions);
            if (data is null)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            // Ensure case-insensitive key comparison
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in data)
            {
                result[kvp.Key] = kvp.Value;
            }

            _logger.LogInformation("Loaded {Count} table schema hashes from {HashFile}", result.Count, hashFile);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load schema version file at {HashFile}. Starting fresh.", hashFile);
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public async Task SaveTableHashesAsync(DatabaseDocumentationConfig config, IReadOnlyDictionary<string, string> tableHashes, DatabaseExecutionContext? context = null, CancellationToken cancellationToken = default)
    {
        var hashFile = GetHashFilePath(config);
        var directory = Path.GetDirectoryName(hashFile);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(tableHashes, JsonOptions);
        await File.WriteAllTextAsync(hashFile, json, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Saved {Count} table schema hashes to {HashFile}", tableHashes.Count, hashFile);
    }

    public string ComputeTableHash(DatabaseTable table, IReadOnlyList<DatabaseRelationship> relationships)
    {
        var builder = new StringBuilder();

        // Include table identity
        builder.AppendLine($"Schema:{table.Schema}");
        builder.AppendLine($"Name:{table.Name}");
        builder.AppendLine($"Type:{table.Type}");

        // Include all columns with their properties
        foreach (var column in table.Columns.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
        {
            builder.Append($"Column:{column.Name}|");
            builder.Append($"Type:{column.DataType}|");
            builder.Append($"Nullable:{column.IsNullable}|");
            builder.Append($"PK:{column.IsPrimaryKey}|");
            builder.Append($"FK:{column.IsForeignKey}|");
            builder.Append($"MaxLength:{column.MaxLength}|");
            builder.Append($"Precision:{column.NumericPrecision}|");
            builder.Append($"Scale:{column.NumericScale}|");
            builder.AppendLine();
        }

        // Include relationships that involve this table
        var tableRelationships = relationships
            .Where(r => (r.FromSchema.Equals(table.Schema, StringComparison.OrdinalIgnoreCase) &&
                         r.FromTable.Equals(table.Name, StringComparison.OrdinalIgnoreCase)) ||
                        (r.ToSchema.Equals(table.Schema, StringComparison.OrdinalIgnoreCase) &&
                         r.ToTable.Equals(table.Name, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var rel in tableRelationships)
        {
            builder.AppendLine($"Relationship:{rel.Name}|{rel.Type}|{rel.FromSchema}.{rel.FromTable}.{rel.FromColumn}->{rel.ToSchema}.{rel.ToTable}.{rel.ToColumn}");
        }

        var content = builder.ToString();
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(hashBytes);
    }

    public async Task<IReadOnlyDictionary<string, TableChangelog>> LoadChangelogsAsync(DatabaseDocumentationConfig config, DatabaseExecutionContext? context = null, CancellationToken cancellationToken = default)
    {
        var changelogFile = GetChangelogFilePath(config);
        if (!File.Exists(changelogFile))
        {
            _logger.LogDebug("No changelog file found at {ChangelogFile}", changelogFile);
            return new Dictionary<string, TableChangelog>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var json = await File.ReadAllTextAsync(changelogFile, cancellationToken).ConfigureAwait(false);
            var data = JsonSerializer.Deserialize<Dictionary<string, TableChangelog>>(json, JsonOptions);
            if (data is null)
            {
                return new Dictionary<string, TableChangelog>(StringComparer.OrdinalIgnoreCase);
            }

            var result = new Dictionary<string, TableChangelog>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in data)
            {
                result[kvp.Key] = kvp.Value;
            }

            _logger.LogInformation("Loaded changelogs for {Count} tables from {ChangelogFile}", result.Count, changelogFile);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load changelog file at {ChangelogFile}. Starting fresh.", changelogFile);
            return new Dictionary<string, TableChangelog>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public async Task SaveChangelogsAsync(DatabaseDocumentationConfig config, IReadOnlyDictionary<string, TableChangelog> changelogs, DatabaseExecutionContext? context = null, CancellationToken cancellationToken = default)
    {
        var changelogFile = GetChangelogFilePath(config);
        var directory = Path.GetDirectoryName(changelogFile);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(changelogs, JsonOptions);
        await File.WriteAllTextAsync(changelogFile, json, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Saved changelogs for {Count} tables to {ChangelogFile}", changelogs.Count, changelogFile);
    }

    public TableChangelogEntry? DetectChanges(
        DatabaseTable currentTable,
        IReadOnlyList<DatabaseRelationship> currentRelationships,
        DatabaseTable? previousTable,
        IReadOnlyList<DatabaseRelationship> previousRelationships)
    {
        if (previousTable is null)
        {
            return new TableChangelogEntry(
                DateTimeOffset.UtcNow,
                "created",
                "Table was created");
        }

        var changes = new List<string>();

        // Detect column changes
        var currentColumns = currentTable.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var previousColumns = previousTable.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);

        // Added columns
        var addedColumns = currentColumns.Keys.Except(previousColumns.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        if (addedColumns.Count > 0)
        {
            changes.Add($"Added columns: {string.Join(", ", addedColumns)}");
        }

        // Removed columns
        var removedColumns = previousColumns.Keys.Except(currentColumns.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        if (removedColumns.Count > 0)
        {
            changes.Add($"Removed columns: {string.Join(", ", removedColumns)}");
        }

        // Modified columns
        foreach (var columnName in currentColumns.Keys.Intersect(previousColumns.Keys, StringComparer.OrdinalIgnoreCase))
        {
            var current = currentColumns[columnName];
            var previous = previousColumns[columnName];

            var columnChanges = new List<string>();

            if (!string.Equals(current.DataType, previous.DataType, StringComparison.OrdinalIgnoreCase))
            {
                columnChanges.Add($"type changed from {previous.DataType} to {current.DataType}");
            }

            if (current.IsNullable != previous.IsNullable)
            {
                columnChanges.Add($"nullable changed from {previous.IsNullable} to {current.IsNullable}");
            }

            if (current.IsPrimaryKey != previous.IsPrimaryKey)
            {
                columnChanges.Add($"primary key changed from {previous.IsPrimaryKey} to {current.IsPrimaryKey}");
            }

            if (current.IsForeignKey != previous.IsForeignKey)
            {
                columnChanges.Add($"foreign key changed from {previous.IsForeignKey} to {current.IsForeignKey}");
            }

            if (current.MaxLength != previous.MaxLength)
            {
                columnChanges.Add($"max length changed from {previous.MaxLength} to {current.MaxLength}");
            }

            if (current.NumericPrecision != previous.NumericPrecision)
            {
                columnChanges.Add($"precision changed from {previous.NumericPrecision} to {current.NumericPrecision}");
            }

            if (current.NumericScale != previous.NumericScale)
            {
                columnChanges.Add($"scale changed from {previous.NumericScale} to {current.NumericScale}");
            }

            if (columnChanges.Count > 0)
            {
                changes.Add($"Column {columnName}: {string.Join(", ", columnChanges)}");
            }
        }

        // Detect relationship changes
        var currentRelKeys = currentRelationships
            .Where(r => (r.FromSchema.Equals(currentTable.Schema, StringComparison.OrdinalIgnoreCase) &&
                         r.FromTable.Equals(currentTable.Name, StringComparison.OrdinalIgnoreCase)) ||
                        (r.ToSchema.Equals(currentTable.Schema, StringComparison.OrdinalIgnoreCase) &&
                         r.ToTable.Equals(currentTable.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(r => $"{r.FromSchema}.{r.FromTable}.{r.FromColumn}->{r.ToSchema}.{r.ToTable}.{r.ToColumn}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var previousRelKeys = previousRelationships
            .Where(r => (r.FromSchema.Equals(previousTable.Schema, StringComparison.OrdinalIgnoreCase) &&
                         r.FromTable.Equals(previousTable.Name, StringComparison.OrdinalIgnoreCase)) ||
                        (r.ToSchema.Equals(previousTable.Schema, StringComparison.OrdinalIgnoreCase) &&
                         r.ToTable.Equals(previousTable.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(r => $"{r.FromSchema}.{r.FromTable}.{r.FromColumn}->{r.ToSchema}.{r.ToTable}.{r.ToColumn}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var addedRelationships = currentRelKeys.Except(previousRelKeys, StringComparer.OrdinalIgnoreCase).ToList();
        if (addedRelationships.Count > 0)
        {
            changes.Add($"Added relationships: {addedRelationships.Count}");
        }

        var removedRelationships = previousRelKeys.Except(currentRelKeys, StringComparer.OrdinalIgnoreCase).ToList();
        if (removedRelationships.Count > 0)
        {
            changes.Add($"Removed relationships: {removedRelationships.Count}");
        }

        if (changes.Count == 0)
        {
            return null;
        }

        return new TableChangelogEntry(
            DateTimeOffset.UtcNow,
            "modified",
            string.Join("; ", changes));
    }

    private static string GetHashFilePath(DatabaseDocumentationConfig config)
    {
        var configDir = GetConfigDirectory(config);
        return Path.Combine(configDir, ".schema-versions.json");
    }

    private static string GetChangelogFilePath(DatabaseDocumentationConfig config)
    {
        var configDir = GetConfigDirectory(config);
        return Path.Combine(configDir, ".schema-changelog.json");
    }

    private static string GetConfigDirectory(DatabaseDocumentationConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.ConfigDirectory))
        {
            // If ConfigDirectory is absolute, use it directly
            if (Path.IsPathRooted(config.ConfigDirectory))
            {
                return config.ConfigDirectory;
            }

            // ConfigDirectory is relative - resolve it relative to workspace root
            // BaseDirectory is the config file's directory (e.g., .codo/db)
            // We need to find the workspace root (parent of .codo) to resolve ConfigDirectory
            var workspaceRoot = GetWorkspaceRoot(config.BaseDirectory);
            return Path.GetFullPath(Path.Combine(workspaceRoot, config.ConfigDirectory));
        }

        // Default to .codo/db in workspace root
        var rootDir = GetWorkspaceRoot(config.BaseDirectory);
        return Path.Combine(rootDir, ".codo", "db");
    }

    private static string GetWorkspaceRoot(string? baseDirectory)
    {
        // If BaseDirectory is null, use current directory as workspace root
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return Environment.CurrentDirectory;
        }

        var baseDirFullPath = Path.GetFullPath(baseDirectory);
        
        // If BaseDirectory is .codo/db, workspace root is the parent of .codo
        // Example: BaseDirectory = C:\workspace\.codo\db -> workspace root = C:\workspace
        var dirName = Path.GetFileName(baseDirFullPath);
        
        if (string.Equals(dirName, "db", StringComparison.OrdinalIgnoreCase))
        {
            var parentDir = Path.GetDirectoryName(baseDirFullPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                var parentDirName = Path.GetFileName(parentDir);
                if (string.Equals(parentDirName, ".codo", StringComparison.OrdinalIgnoreCase))
                {
                    // We're in .codo/db, so workspace root is the parent of .codo
                    return Path.GetDirectoryName(parentDir) ?? Environment.CurrentDirectory;
                }
            }
        }
        
        // If BaseDirectory is already workspace root (e.g., config file is in root), return it
        return baseDirFullPath;
    }
}

