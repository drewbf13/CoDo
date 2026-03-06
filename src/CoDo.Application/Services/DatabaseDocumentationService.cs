using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CoDo.Application.Abstractions;
using CoDo.Domain.Database;
using Microsoft.Extensions.Logging;

namespace CoDo.Application.Services;

public sealed class DatabaseDocumentationService
{
    private static readonly HashSet<string> LengthBasedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "char",
        "nchar",
        "varchar",
        "nvarchar",
        "binary",
        "varbinary"
    };

    private static readonly HashSet<string> PrecisionTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "decimal",
        "numeric"
    };

    private static readonly Regex SqlParameterRegex = new("(?<!@)@([A-Za-z0-9_]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] ProhibitedTokens =
    {
        "INSERT ",
        "UPDATE ",
        "DELETE ",
        "EXEC ",
        "EXECUTE ",
        "ALTER ",
        "DROP ",
        "TRUNCATE ",
        "MERGE ",
        "CREATE "
    };

    private const int DefaultQueryResultLimit = 200;

    private readonly IDatabaseConfigProvider _configProvider;
    private readonly IDatabaseMetadataProvider _metadataProvider;
    private readonly IDatabasePromptService _promptService;
    private readonly IDatabaseDocumentWriterFactory _writerFactory;
    private readonly IDatabaseQueryTemplateProvider _queryTemplateProvider;
    private readonly IDatabaseQueryExecutor _queryExecutor;
    private readonly IDatabaseSchemaVersionTracker _versionTracker;
    private readonly ILogger<DatabaseDocumentationService> _logger;

    public DatabaseDocumentationService(
        IDatabaseConfigProvider configProvider,
        IDatabaseMetadataProvider metadataProvider,
        IDatabasePromptService promptService,
        IDatabaseDocumentWriterFactory writerFactory,
        IDatabaseQueryTemplateProvider queryTemplateProvider,
        IDatabaseQueryExecutor queryExecutor,
        IDatabaseSchemaVersionTracker versionTracker,
        ILogger<DatabaseDocumentationService> logger)
    {
        _configProvider = configProvider;
        _metadataProvider = metadataProvider;
        _promptService = promptService;
        _writerFactory = writerFactory;
        _queryTemplateProvider = queryTemplateProvider;
        _queryExecutor = queryExecutor;
        _versionTracker = versionTracker;
        _logger = logger;
    }

    public async Task<DatabaseDocumentationResult> GenerateAsync(DatabaseDocumentationRequest request, CancellationToken cancellationToken)
    {
        var context = await LoadContextAsync(request.ConfigPath, cancellationToken).ConfigureAwait(false);
        
        // Override format if specified in request
        if (!string.IsNullOrWhiteSpace(request.Format))
        {
            var output = context.Config.Output;
            var modifiedConfig = new DatabaseDocumentationConfig
            {
                Version = context.Config.Version,
                Connection = context.Config.Connection,
                RawYaml = context.Config.RawYaml,
                BaseDirectory = context.Config.BaseDirectory,
                ConfigDirectory = context.Config.ConfigDirectory,
                Schemas = context.Config.Schemas,
                IncludeTables = context.Config.IncludeTables,
                ExcludeTables = context.Config.ExcludeTables,
                ContextFiles = context.Config.ContextFiles,
                Notes = context.Config.Notes,
                Relationships = context.Config.Relationships,
                Prompting = context.Config.Prompting,
                Output = new DatabaseOutput
                {
                    Root = output.Root,
                    OverviewFile = output.OverviewFile,
                    TablesDirectory = output.TablesDirectory,
                    Format = request.Format,
                    DocumentFormat = output.DocumentFormat
                },
                Queries = context.Config.Queries,
                Conventions = context.Config.Conventions,
                Diagrams = context.Config.Diagrams
            };
            context = new DocumentationContext(modifiedConfig, context.Schema, context.Relationships, context.ContextBundle, context.QueryTemplates);
        }
        
        // Load previous schema hashes and changelogs
        // Note: context parameter is null for TUI mode; API/SaaS implementations would pass user/tenant context
        var previousHashes = await _versionTracker.LoadTableHashesAsync(context.Config, context: null, cancellationToken).ConfigureAwait(false);
        var previousChangelogs = await _versionTracker.LoadChangelogsAsync(context.Config, context: null, cancellationToken).ConfigureAwait(false);
        var currentHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var tablesWithChanges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var updatedChangelogs = new Dictionary<string, TableChangelog>(StringComparer.OrdinalIgnoreCase);

        // Build lookup for previous tables (from existing documents if available)
        var previousTables = await LoadPreviousTableSnapshotsAsync(context.Config, cancellationToken).ConfigureAwait(false);

        // Compute current hashes and detect changes
        foreach (var table in context.Schema.Tables)
        {
            var tableKey = ToObjectKey(table.Schema, table.Name);
            var currentTableRelationships = context.Relationships
                .Where(r => TableMatches(r, table.Schema, table.Name))
                .ToList();
            var currentHash = _versionTracker.ComputeTableHash(table, currentTableRelationships);
            currentHashes[tableKey] = currentHash;

            var tableRelationships = context.Relationships
                .Where(r => TableMatches(r, table.Schema, table.Name))
                .ToList();

            // Load previous changelog or create new one
            if (!previousChangelogs.TryGetValue(tableKey, out var changelog))
            {
                changelog = new TableChangelog(tableKey, new List<TableChangelogEntry>(), null);
            }

            // Use snapshot from changelog if available, otherwise try to load from previous tables
            var previousTable = changelog.LastSnapshot;
            previousTables.TryGetValue(tableKey, out var previousTableFromDocs);
            previousTable ??= previousTableFromDocs;

            var previousTableRelationships = previousTable is null
                ? new List<DatabaseRelationship>()
                : context.Relationships
                    .Where(r => TableMatches(r, previousTable.Schema, previousTable.Name))
                    .ToList();

            // Detect changes
            var changeEntry = _versionTracker.DetectChanges(
                table,
                tableRelationships,
                previousTable,
                previousTableRelationships);

            if (changeEntry is not null)
            {
                tablesWithChanges.Add(tableKey);
                _logger.LogInformation("Table {TableKey} schema changed: {Change}", tableKey, changeEntry.Description);

                // Add new entry to changelog and update snapshot
                var updatedEntries = changelog.Entries.ToList();
                updatedEntries.Insert(0, changeEntry); // Most recent first
                changelog = new TableChangelog(tableKey, updatedEntries, table);
            }
            else if (!previousHashes.TryGetValue(tableKey, out var previousHash) || !previousHash.Equals(currentHash, StringComparison.Ordinal))
            {
                // Hash changed but no specific changes detected (shouldn't happen, but handle gracefully)
                tablesWithChanges.Add(tableKey);
                _logger.LogInformation("Table {TableKey} schema changed (hash: {Hash})", tableKey, currentHash);
                // Update snapshot even if we can't detect specific changes
                changelog = new TableChangelog(tableKey, changelog.Entries, table);
            }
            else
            {
                _logger.LogInformation("Table {TableKey} schema unchanged, skipping LLM call", tableKey);
                // Update snapshot to current state even if no changes
                changelog = new TableChangelog(tableKey, changelog.Entries, table);
            }

            updatedChangelogs[tableKey] = changelog;
        }

        // Always regenerate overview (it includes all tables)
        var overviewMarkdown = await _promptService.GenerateDatabaseOverviewAsync(
            new DatabaseOverviewPromptInput(
                context.Config,
                context.Schema,
                context.ContextBundle.Aggregated,
                context.Relationships),
            cancellationToken).ConfigureAwait(false);

        var schemaSummary = BuildSchemaSummary(context.Schema.Tables);
        var erDiagram = BuildErDiagram(context.Schema.Tables, context.Relationships, context.Config);

        // Build subset diagrams if configured
        var subsetDiagrams = new Dictionary<string, string>();
        if (context.Config.Diagrams is { Count: > 0 })
        {
            foreach (var diagramGroup in context.Config.Diagrams)
            {
                var diagramMarkdown = BuildSubsetDiagram(diagramGroup, context.Schema.Tables, context.Relationships, context.Config);
                subsetDiagrams[diagramGroup.Name] = diagramMarkdown;
            }
        }

        var documents = new List<RegionedDocument>();
        var isHtml = string.Equals(context.Config.Output.Format, "html", StringComparison.OrdinalIgnoreCase);

        documents.Add(CreateOverviewDocument(context.Config, overviewMarkdown, schemaSummary, erDiagram, subsetDiagrams, isHtml));

        // Load existing table documents to preserve LLM-generated content for unchanged tables
        var existingDocuments = await LoadExistingTableDocumentsAsync(context.Config, cancellationToken).ConfigureAwait(false);

        // Prepare table data for parallel processing
        var orderedTables = context.Schema.Tables.OrderBy(t => t.Schema, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var tableData = new List<(DatabaseTable Table, string ObjectKey, string? Note, List<DatabaseRelationship> Relationships, string TableRelPathKey, bool NeedsGeneration)>();

        foreach (var table in orderedTables)
        {
            var objectKey = ToObjectKey(table.Schema, table.Name);
            context.ContextBundle.ObjectNotes.TryGetValue(objectKey, out var note);

            var tableRelationships = context.Relationships
                .Where(r => TableMatches(r, table.Schema, table.Name))
                .ToList();

            var tableRelPath = Path.Combine(context.Config.Output.TablesDirectory, $"{table.Schema}.{table.Name}.md");
            var tableRelPathKey = tableRelPath.Replace('\\', '/');

            var needsGeneration = tablesWithChanges.Contains(objectKey) || request.ForceRegenerate ||
                                  !existingDocuments.ContainsKey(tableRelPathKey);

            tableData.Add((table, objectKey, note, tableRelationships, tableRelPathKey, needsGeneration));
        }

        // Process tables that need LLM generation in parallel
        var tableOverviews = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        
        // Limit concurrent LLM calls to avoid overwhelming the API
        // Using 2x processor count provides good parallelism while respecting API limits
        await Parallel.ForEachAsync(
            tableData.Where(t => t.NeedsGeneration),
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = Environment.ProcessorCount * 2
            },
            async (item, ct) =>
            {
                var (table, objectKey, note, relationships, _, _) = item;
                
                if (tablesWithChanges.Contains(objectKey) || request.ForceRegenerate)
                {
                    _logger.LogInformation("Generating LLM documentation for changed table {TableKey}", objectKey);
                }
                else
                {
                    _logger.LogInformation("No existing documentation found for {TableKey}, generating new content", objectKey);
                }

                var overview = await _promptService.GenerateTableDocumentationAsync(
                    new DatabaseTablePromptInput(
                        context.Config,
                        table,
                        relationships,
                        note,
                        context.ContextBundle.ContextFiles.Values.ToList(),
                        context.ContextBundle.Aggregated),
                    ct).ConfigureAwait(false);

                lock (tableOverviews)
                {
                    tableOverviews[objectKey] = overview;
                }
            }).ConfigureAwait(false);

        // Build documents for all tables (reusing existing content where available)
        foreach (var (table, objectKey, note, tableRelationships, tableRelPathKey, needsGeneration) in tableData)
        {
            string tableOverview;

            if (needsGeneration)
            {
                // Get from parallel results
                tableOverview = tableOverviews[objectKey];
            }
            else
            {
                // Table unchanged - reuse existing LLM-generated content
                if (existingDocuments.TryGetValue(tableRelPathKey, out var existingContent))
                {
                    tableOverview = ExtractTableOverviewFromExisting(existingContent);
                    _logger.LogInformation("Reusing existing LLM documentation for unchanged table {TableKey}", objectKey);
                }
                else
                {
                    // This shouldn't happen based on needsGeneration logic, but handle gracefully
                    tableOverview = string.Empty;
                }
            }

            var columnsMarkdown = BuildColumnsMarkdown(table);
            var relationshipsMarkdown = BuildRelationshipsMarkdown(tableRelationships, table.Schema, table.Name);
            var changelogMarkdown = BuildChangelogMarkdown(updatedChangelogs.TryGetValue(objectKey, out var cl) ? cl : new TableChangelog(objectKey, Array.Empty<TableChangelogEntry>()));

            documents.Add(CreateTableDocument(context.Config, table, tableOverview, columnsMarkdown, relationshipsMarkdown, changelogMarkdown, isHtml));
        }

        var documentWriter = _writerFactory.CreateWriter(context.Config);
        await documentWriter.WriteAsync(context.Config, documents, cancellationToken).ConfigureAwait(false);

        // Save current hashes and changelogs for next run
        // Note: context parameter is null for TUI mode; API/SaaS implementations would pass user/tenant context
        await _versionTracker.SaveTableHashesAsync(context.Config, currentHashes, context: null, cancellationToken).ConfigureAwait(false);
        await _versionTracker.SaveChangelogsAsync(context.Config, updatedChangelogs, context: null, cancellationToken).ConfigureAwait(false);

        return new DatabaseDocumentationResult(
            context.Config,
            context.Schema.Tables.Count,
            context.Relationships.Count,
            documents.Select(d => d.RelPath).ToArray(),
            Array.Empty<string>());
    }

    public async Task<DatabaseQueryResponse> GenerateQueryAsync(DatabaseQueryRequest request, string? configPath, CancellationToken cancellationToken)
    {
        var context = await LoadContextAsync(configPath, cancellationToken).ConfigureAwait(false);

        DatabaseQueryTemplate? template = null;
        if (request.UseSavedQuery && !string.IsNullOrWhiteSpace(request.QueryId))
        {
            template = context.QueryTemplates?.Queries
                .FirstOrDefault(q => q.Id.Equals(request.QueryId, StringComparison.OrdinalIgnoreCase));

            if (template is null)
            {
                throw new InvalidOperationException($"Saved query '{request.QueryId}' not found.");
            }
        }

        var promptInput = new DatabaseQueryPromptInput(
            context.Config,
            context.Schema,
            context.Relationships,
            request,
            context.ContextBundle.Aggregated,
            template?.Prompt,
            template?.Id);

        var llmResponse = await _promptService.GenerateReadOnlyQueryAsync(promptInput, cancellationToken).ConfigureAwait(false);

        return await FinalizeQueryResponseAsync(
            context.Config,
            template,
            llmResponse,
            request.Parameters,
            request.Execute,
            request.MaxRows,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<DatabaseQueryResponse> RefineQueryAsync(DatabaseQueryRefinementRequest request, string? configPath, CancellationToken cancellationToken)
    {
        var context = await LoadContextAsync(configPath, cancellationToken).ConfigureAwait(false);

        DatabaseQueryTemplate? template = null;
        if (request.UseSavedQuery && !string.IsNullOrWhiteSpace(request.QueryId))
        {
            template = context.QueryTemplates?.Queries
                .FirstOrDefault(q => q.Id.Equals(request.QueryId, StringComparison.OrdinalIgnoreCase));

            if (template is null)
            {
                throw new InvalidOperationException($"Saved query '{request.QueryId}' not found.");
            }
        }

        var promptInput = new DatabaseQueryRefinementInput(
            context.Config,
            context.Schema,
            context.Relationships,
            request,
            context.ContextBundle.Aggregated,
            template?.Prompt,
            template?.Id);

        var llmResponse = await _promptService.RefineQueryAsync(promptInput, cancellationToken).ConfigureAwait(false);

        return await FinalizeQueryResponseAsync(
            context.Config,
            template,
            llmResponse,
            request.Parameters,
            request.Execute,
            request.MaxRows,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DatabaseQueryTemplate>> GetQueryTemplatesAsync(string? configPath, CancellationToken cancellationToken)
    {
        var context = await LoadContextAsync(configPath, cancellationToken).ConfigureAwait(false);
        return context.QueryTemplates?.Queries ?? new List<DatabaseQueryTemplate>();
    }

    public async Task<DatabaseQueryExecutionResult> ExecuteSqlAsync(
        string sql,
        IReadOnlyDictionary<string, string>? parameters,
        string? configPath,
        int? maxRows,
        CancellationToken cancellationToken)
    {
        EnsureReadOnlySql(sql);
        var parameterNames = GetSqlParameterNames(sql);
        EnsureParametersAvailable(parameterNames, parameters);

        var normalized = NormalizeParameters(parameters);
        var resolvedSql = InjectParameters(sql, normalized);

        // Note: context parameter is null for TUI mode; API/SaaS implementations would pass user/tenant context
        var config = await _configProvider.LoadAsync(configPath, context: null, cancellationToken).ConfigureAwait(false);
        ValidateConfig(config);

        return await _queryExecutor.ExecuteAsync(
            config,
            sql,
            resolvedSql,
            normalized,
            null,
            maxRows ?? DefaultQueryResultLimit,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<DatabaseQueryExecutionResult> ExecuteQueryAsync(
        DatabaseQueryResponse query,
        IReadOnlyDictionary<string, string>? parameters,
        DatabaseQueryTemplate? template,
        string? configPath,
        int? maxRows,
        CancellationToken cancellationToken)
    {
        EnsureReadOnlySql(query.Sql);
        var parameterNames = GetSqlParameterNames(query.Sql);
        EnsureParametersAvailable(parameterNames, parameters);

        var normalized = NormalizeParameters(parameters);
        var resolvedSql = string.IsNullOrWhiteSpace(query.ResolvedSql)
            ? InjectParameters(query.Sql, normalized)
            : query.ResolvedSql;
        var metadata = BuildParameterMetadata(template);

        // Note: context parameter is null for TUI mode; API/SaaS implementations would pass user/tenant context
        var config = await _configProvider.LoadAsync(configPath, context: null, cancellationToken).ConfigureAwait(false);
        ValidateConfig(config);

        return await _queryExecutor.ExecuteAsync(
            config,
            query.Sql,
            resolvedSql,
            normalized,
            metadata,
            maxRows ?? DefaultQueryResultLimit,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<DatabaseQueryResponse> FinalizeQueryResponseAsync(
        DatabaseDocumentationConfig config,
        DatabaseQueryTemplate? template,
        DatabaseQueryResponse llmResponse,
        IReadOnlyDictionary<string, string>? parameters,
        bool execute,
        int? maxRows,
        CancellationToken cancellationToken)
    {
        var normalizedParameters = NormalizeParameters(parameters);
        var resolvedSql = InjectParameters(llmResponse.Sql, normalizedParameters);
        var metadata = BuildParameterMetadata(template);

        DatabaseQueryExecutionResult? execution = null;

        if (execute)
        {
            EnsureReadOnlySql(llmResponse.Sql);
            var parameterNames = GetSqlParameterNames(llmResponse.Sql);
            EnsureParametersAvailable(parameterNames, parameters);

            execution = await _queryExecutor.ExecuteAsync(
                config,
                llmResponse.Sql,
                resolvedSql,
                normalizedParameters,
                metadata,
                maxRows ?? DefaultQueryResultLimit,
                cancellationToken).ConfigureAwait(false);
        }

        return new DatabaseQueryResponse(
            llmResponse.Sql,
            resolvedSql,
            llmResponse.Explanation,
            template is not null,
            template?.Id,
            execution);
    }

    private async Task<DocumentationContext> LoadContextAsync(string? configPath, CancellationToken cancellationToken)
    {
        // Note: context parameter is null for TUI mode; API/SaaS implementations would pass user/tenant context
        var config = await _configProvider.LoadAsync(configPath, context: null, cancellationToken).ConfigureAwait(false);

        ValidateConfig(config);

        _logger.LogInformation("Loading database schema for documentation...");
        var schema = await _metadataProvider.LoadAsync(config, cancellationToken).ConfigureAwait(false);

        var conventionRelationships = BuildConventionRelationships(config, schema);
        var relationships = MergeRelationships(schema.Relationships, config.Relationships, conventionRelationships);

        var contextBundle = await BuildContextBundleAsync(config, cancellationToken).ConfigureAwait(false);
        // Note: context parameter is null for TUI mode; API/SaaS implementations would pass user/tenant context
        var templates = await _queryTemplateProvider.LoadAsync(config, context: null, cancellationToken).ConfigureAwait(false);

        return new DocumentationContext(config, schema, relationships, contextBundle, templates);
    }

    private static IReadOnlyList<DatabaseRelationship> MergeRelationships(
        IReadOnlyList<DatabaseRelationship> discovered,
        IReadOnlyList<DatabaseRelationshipConfig>? declarative,
        IReadOnlyList<DatabaseRelationship> conventionRelationships)
    {
        var relationships = new List<DatabaseRelationship>(discovered);
        var existing = new HashSet<string>(discovered.Select(ToKey), StringComparer.OrdinalIgnoreCase);

        foreach (var convention in conventionRelationships)
        {
            if (existing.Add(ToKey(convention)))
            {
                relationships.Add(convention);
            }
        }

        foreach (var relationship in declarative ?? Array.Empty<DatabaseRelationshipConfig>())
        {
            if (!TryParseRelationshipEndpoint(relationship.From, out var from) ||
                !TryParseRelationshipEndpoint(relationship.To, out var to))
            {
                continue;
            }

            var name = $"logical::{from.Schema}.{from.Table}->{to.Schema}.{to.Table}";
            var key = string.Join("|", name, from.Schema, from.Table, from.Column, to.Schema, to.Table, to.Column);

            if (!existing.Add(key))
            {
                continue;
            }

            relationships.Add(new DatabaseRelationship(
                name,
                from.Schema,
                from.Table,
                from.Column,
                to.Schema,
                to.Table,
                to.Column,
                DatabaseRelationshipTypes.Logical,
                relationship.Description,
                true));
        }

        return relationships;

        static string ToKey(DatabaseRelationship relationship)
        {
            return string.Join("|",
                relationship.Name,
                relationship.FromSchema,
                relationship.FromTable,
                relationship.FromColumn,
                relationship.ToSchema,
                relationship.ToTable,
                relationship.ToColumn);
        }
    }

    private static bool TryParseRelationshipEndpoint(string value, out (string Schema, string Table, string Column) endpoint)
    {
        endpoint = default;

        var parts = value.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 3)
        {
            return false;
        }

        endpoint = (parts[0], parts[1], parts[2]);
        return true;
    }

    private static IReadOnlyList<DatabaseRelationship> BuildConventionRelationships(DatabaseDocumentationConfig config, DatabaseSchemaSnapshot schema)
    {
        if (config.Conventions is not { Count: > 0 })
        {
            return Array.Empty<DatabaseRelationship>();
        }

        var regexCache = new Dictionary<DatabaseColumnConvention, Regex?>(ReferenceEqualityComparer.Instance);
        var results = new List<DatabaseRelationship>();

        foreach (var table in schema.Tables)
        {
            foreach (var column in table.Columns)
            {
                foreach (var convention in config.Conventions)
                {
                    if (!MatchesConvention(column.Name, convention, regexCache))
                    {
                        continue;
                    }

                    var type = string.IsNullOrWhiteSpace(convention.RelationshipType)
                        ? DatabaseRelationshipTypes.Convention
                        : convention.RelationshipType!;

                    var name = $"convention::{table.Schema}.{table.Name}.{column.Name}->{convention.TargetSchema}.{convention.TargetTable}.{convention.TargetColumn}";
                    var description = convention.Description ??
                                       $"Convention: {column.Name} references {convention.TargetSchema}.{convention.TargetTable}.{convention.TargetColumn}.";

                    results.Add(new DatabaseRelationship(
                        name,
                        table.Schema,
                        table.Name,
                        column.Name,
                        convention.TargetSchema,
                        convention.TargetTable,
                        convention.TargetColumn,
                        type,
                        description,
                        true));
                }
            }
        }

        return results;

        static bool MatchesConvention(string columnName, DatabaseColumnConvention convention, Dictionary<DatabaseColumnConvention, Regex?> cache)
        {
            if (!string.IsNullOrWhiteSpace(convention.ColumnSuffix) &&
                columnName.EndsWith(convention.ColumnSuffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(convention.ColumnPattern))
            {
                return false;
            }

            if (!cache.TryGetValue(convention, out var regex))
            {
                regex = new Regex(convention.ColumnPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
                cache[convention] = regex;
            }

            return regex?.IsMatch(columnName) ?? false;
        }
    }

    private static IReadOnlyDictionary<string, string?> NormalizeParameters(IReadOnlyDictionary<string, string>? parameters)
    {
        if (parameters is null || parameters.Count == 0)
        {
            return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        }

        var normalized = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (var kvp in parameters)
        {
            var key = kvp.Key?.Trim();
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            var normalizedKey = key.StartsWith("@", StringComparison.Ordinal) ? key : "@" + key;
            normalized[normalizedKey] = string.IsNullOrWhiteSpace(kvp.Value) ? null : kvp.Value;
        }

        return normalized;
    }

    private static IReadOnlyDictionary<string, DatabaseQueryParameter>? BuildParameterMetadata(DatabaseQueryTemplate? template)
    {
        if (template?.Parameters is not { Count: > 0 })
        {
            return null;
        }

        var lookup = new Dictionary<string, DatabaseQueryParameter>(StringComparer.OrdinalIgnoreCase);

        foreach (var parameter in template.Parameters)
        {
            if (string.IsNullOrWhiteSpace(parameter.Name))
            {
                continue;
            }

            var key = parameter.Name.Trim().TrimStart('@');
            lookup[key] = parameter;
        }

        return lookup;
    }

    private static string InjectParameters(string sql, IReadOnlyDictionary<string, string?> parameters)
    {
        if (parameters.Count == 0)
        {
            return sql;
        }

        var resolved = sql;

        foreach (var kvp in parameters)
        {
            if (string.IsNullOrWhiteSpace(kvp.Key))
            {
                continue;
            }

            var replacement = kvp.Value is null
                ? "NULL"
                : $"'{kvp.Value.Replace("'", "''", StringComparison.Ordinal)}'";

            resolved = Regex.Replace(
                resolved,
                $"(?<![\\w@]){Regex.Escape(kvp.Key)}\\b",
                replacement,
                RegexOptions.IgnoreCase);
        }

        return resolved;
    }

    private async Task<DatabaseContextBundle> BuildContextBundleAsync(DatabaseDocumentationConfig config, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        var notes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var contextFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(config.RawYaml))
        {
            builder.AppendLine("# YAML Configuration");
            builder.AppendLine("```");
            builder.AppendLine(config.RawYaml.Trim());
            builder.AppendLine("```");
            builder.AppendLine();
        }

        if (config.ContextFiles is { Count: > 0 })
        {
            builder.AppendLine("# Context Files");
            foreach (var file in config.ContextFiles)
            {
                var resolved = ResolvePath(config.BaseDirectory, file.Path);
                if (!File.Exists(resolved))
                {
                    continue;
                }

                var content = await File.ReadAllTextAsync(resolved, cancellationToken).ConfigureAwait(false);
                contextFiles[file.Path] = content;

                builder.AppendLine($"## {file.Path}");
                if (!string.IsNullOrWhiteSpace(file.Purpose))
                {
                    builder.AppendLine($"> {file.Purpose}");
                }

                builder.AppendLine(content.Trim());
                builder.AppendLine();
            }
        }

        if (config.Notes is { Count: > 0 })
        {
            builder.AppendLine("# Object Notes");
            foreach (var note in config.Notes)
            {
                var key = note.ObjectName.Trim();
                notes[key] = note.Note;
                builder.AppendLine($"## {key}");
                builder.AppendLine(note.Note.Trim());
                builder.AppendLine();
            }
        }

        if (config.Conventions is { Count: > 0 })
        {
            builder.AppendLine("# Conventions");
            foreach (var convention in config.Conventions)
            {
                var source = convention.ColumnSuffix is not null
                    ? $"Columns ending with '{convention.ColumnSuffix}'"
                    : convention.ColumnPattern is not null
                        ? $"Columns matching regex '{convention.ColumnPattern}'"
                        : "Columns matching configured rule";

                var target = $"{convention.TargetSchema}.{convention.TargetTable}.{convention.TargetColumn}";
                var description = convention.Description ??
                    $"Treat as a logical relationship to {target}.";

                builder.AppendLine($"- {source} => {target}. {description}");
            }

            builder.AppendLine();
        }

        return new DatabaseContextBundle(builder.ToString(), notes, contextFiles);
    }

    private static RegionedDocument CreateOverviewDocument(
        DatabaseDocumentationConfig config,
        string overviewMarkdown,
        string schemaSummary,
        string erDiagram,
        Dictionary<string, string> subsetDiagrams,
        bool isHtml)
    {
        var extension = isHtml ? ".html" : ".md";
        var overviewFile = config.Output.OverviewFile;
        if (!overviewFile.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            // Replace .md with .html or add extension
            if (overviewFile.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                overviewFile = overviewFile.Substring(0, overviewFile.Length - 3) + extension;
            }
            else
            {
                overviewFile += extension;
            }
        }

        // Build template with dynamic diagram sections
        var templateBuilder = new StringBuilder();
        templateBuilder.AppendLine("# Database Overview");
        templateBuilder.AppendLine();
        templateBuilder.AppendLine("{{region:overview}}");
        templateBuilder.AppendLine();
        templateBuilder.AppendLine("## Schema Summary");
        templateBuilder.AppendLine();
        templateBuilder.AppendLine("{{region:schema-summary}}");
        templateBuilder.AppendLine();

        // Include full overview diagram if no subset diagrams are configured, or if there are subset diagrams but user still wants the overview
        // For now, always include it for backward compatibility
        templateBuilder.AppendLine("## Entity Relationship Diagram");
        templateBuilder.AppendLine();
        templateBuilder.AppendLine("{{region:er-diagram}}");
        templateBuilder.AppendLine();

        // Add subset diagram sections
        foreach (var diagramName in subsetDiagrams.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            templateBuilder.AppendLine($"## {diagramName} Diagram");
            templateBuilder.AppendLine();
            templateBuilder.AppendLine($"{{{{region:diagram-{EscapeRegionName(diagramName)}}}}}");
            templateBuilder.AppendLine();
        }

        templateBuilder.AppendLine("## Manual Notes");
        templateBuilder.AppendLine();
        templateBuilder.AppendLine("{{region:manual-notes}}");
        templateBuilder.AppendLine();

        // Build regions list
        var regions = new List<DocumentRegion>
        {
            new GeneratedDocumentRegion("overview", overviewMarkdown.Trim()),
            new GeneratedDocumentRegion("schema-summary", schemaSummary.Trim()),
            new GeneratedDocumentRegion("er-diagram", erDiagram.Trim()),
        };

        // Add subset diagram regions
        foreach (var kvp in subsetDiagrams.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var regionName = $"diagram-{EscapeRegionName(kvp.Key)}";
            regions.Add(new GeneratedDocumentRegion(regionName, kvp.Value.Trim()));
        }

        regions.Add(new ManualDocumentRegion("manual-notes", "Add high-level database notes here."));

        return new RegionedDocument(
            overviewFile,
            templateBuilder.ToString(),
            regions.ToArray());
    }

    private static string EscapeRegionName(string name)
    {
        // Region names should be valid identifiers - replace invalid chars with hyphens
        return Regex.Replace(name, @"[^a-zA-Z0-9_-]", "-", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    }

    private static RegionedDocument CreateTableDocument(
        DatabaseDocumentationConfig config,
        DatabaseTable table,
        string overviewMarkdown,
        string columnsMarkdown,
        string relationshipsMarkdown,
        string changelogMarkdown,
        bool isHtml)
    {
        var template = string.Concat(
            "# ", table.Schema, ".", table.Name, "\n\n",
            "{{region:table-overview}}\n\n",
            "## Columns\n\n",
            "{{region:columns}}\n\n",
            "## Relationships\n\n",
            "{{region:relationships}}\n\n",
            "## Changelog\n\n",
            "{{region:changelog}}\n\n",
            "## Manual Notes\n\n",
            "{{region:manual-notes}}\n");

        var extension = isHtml ? ".html" : ".md";
        var relPath = Path.Combine(config.Output.TablesDirectory, $"{table.Schema}.{table.Name}{extension}");

        return new RegionedDocument(
            relPath,
            template,
            new DocumentRegion[]
            {
                new GeneratedDocumentRegion("table-overview", overviewMarkdown.Trim()),
                new GeneratedDocumentRegion("columns", columnsMarkdown.Trim()),
                new GeneratedDocumentRegion("relationships", relationshipsMarkdown.Trim()),
                new GeneratedDocumentRegion("changelog", changelogMarkdown.Trim()),
                new ManualDocumentRegion("manual-notes", "Document implementation specifics, caveats, or operational runbooks for this table."),
            });
    }

    private static string BuildSchemaSummary(IReadOnlyList<DatabaseTable> tables)
    {
        if (tables.Count == 0)
        {
            return "No tables were discovered.";
        }

        var grouped = tables
            .GroupBy(t => t.Schema, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var builder = new StringBuilder();
        builder.AppendLine("| Schema | Tables | Columns |");
        builder.AppendLine("| --- | ---: | ---: |");

        foreach (var group in grouped)
        {
            var columnCount = group.Sum(t => t.Columns.Count);
            builder.AppendLine($"| {group.Key} | {group.Count()} | {columnCount} |");
        }

        builder.AppendLine();
        builder.AppendLine($"Total tables: **{tables.Count}**");

        return builder.ToString();
    }

    private static string BuildErDiagram(IReadOnlyList<DatabaseTable> tables, IReadOnlyList<DatabaseRelationship> relationships, DatabaseDocumentationConfig config)
    {
        return BuildErDiagram(tables, relationships, null, null, config);
    }

    private static string BuildErDiagram(
        IReadOnlyList<DatabaseTable> tables,
        IReadOnlyList<DatabaseRelationship> relationships,
        HashSet<string>? tableFilter,
        int? maxTables,
        DatabaseDocumentationConfig config)
    {
        if (tables.Count == 0)
        {
            return "No tables available for diagram generation.";
        }

        // Filter tables if a filter is provided
        var candidateTables = tableFilter is not null
            ? tables.Where(t => tableFilter.Contains(ToTableKey(t.Schema, t.Name))).ToList()
            : tables;

        if (candidateTables.Count == 0)
        {
            return "No tables match the specified filter for diagram generation.";
        }

        var builder = new StringBuilder();
        
        // Determine delimiter based on DocumentFormat
        var documentFormat = config.Output.DocumentFormat ?? "standard";
        var delimiter = string.Equals(documentFormat, "azdevops", StringComparison.OrdinalIgnoreCase)
            ? ":::mermaid"
            : "```mermaid";
        
        builder.AppendLine(delimiter);
        builder.AppendLine("erDiagram");

        // Limit diagram size for readability (default: show up to 50 tables)
        var maxTablesToShow = maxTables ?? 50;
        var tablesToInclude = candidateTables.Take(maxTablesToShow).ToList();
        var tableNames = new HashSet<string>(tablesToInclude.Select(t => ToTableKey(t.Schema, t.Name)), StringComparer.OrdinalIgnoreCase);

        // Filter relationships to only include tables we're showing
        var relevantRelationships = relationships
            .Where(r => tableNames.Contains(ToTableKey(r.FromSchema, r.FromTable)) &&
                       tableNames.Contains(ToTableKey(r.ToSchema, r.ToTable)))
            .Take(100) // Limit relationships too
            .ToList();

        // Define tables with primary keys
        foreach (var table in tablesToInclude.OrderBy(t => t.Schema, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            var tableKey = EscapeMermaidName(ToTableKey(table.Schema, table.Name));
            builder.AppendLine($"    {tableKey} {{");

            // Show all columns, or up to a reasonable limit (15) for readability
            var columnsToShow = table.Columns
                .OrderBy(c => c.IsPrimaryKey ? 0 : 1)  // Show PK columns first
                .ThenBy(c => c.IsForeignKey ? 0 : 1)   // Then FK columns
                .ThenBy(c => c.Name)                    // Then alphabetically
                .Take(15)                               // Limit to 15 columns for readability
                .ToList();

            foreach (var col in columnsToShow)
            {
                var typeName = EscapeMermaidName(col.DataType);
                var columnName = EscapeMermaidName(col.Name);
                var pkMarker = col.IsPrimaryKey ? " PK" : "";
                var fkMarker = col.IsForeignKey ? " FK" : "";
                builder.AppendLine($"        {typeName} {columnName}{pkMarker}{fkMarker}");
            }

            builder.AppendLine("    }");
        }

        builder.AppendLine();

        // Define relationships
        foreach (var rel in relevantRelationships.OrderBy(r => r.FromSchema, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(r => r.FromTable, StringComparer.OrdinalIgnoreCase))
        {
            var fromKey = EscapeMermaidName(ToTableKey(rel.FromSchema, rel.FromTable));
            var toKey = EscapeMermaidName(ToTableKey(rel.ToSchema, rel.ToTable));
            var fromCol = EscapeMermaidName(rel.FromColumn);
            var toCol = EscapeMermaidName(rel.ToColumn);

            // Determine cardinality based on relationship type
            var cardinality = rel.Type switch
            {
                DatabaseRelationshipTypes.ForeignKey => "}o--||", // Many-to-one (FK)
                DatabaseRelationshipTypes.Logical => "}o--o{", // Many-to-many (logical)
                DatabaseRelationshipTypes.Convention => "}o--o{", // Many-to-many (convention)
                _ => "}o--||"
            };

            builder.AppendLine($"    {fromKey} {cardinality} {toKey} : \"{fromCol} -> {toCol}\"");
        }

        // Use appropriate closing delimiter
        var closingDelimiter = string.Equals(documentFormat, "azdevops", StringComparison.OrdinalIgnoreCase)
            ? ":::"
            : "```";
        
        builder.AppendLine(closingDelimiter);

        // Add note about truncated columns if any table had more than 15 columns
        var truncatedTables = tablesToInclude.Where(t => t.Columns.Count > 15).ToList();
        if (truncatedTables.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine($"> **Note**: Some tables show only the first 15 columns for readability:");
            foreach (var table in truncatedTables)
            {
                var tableKey = ToTableKey(table.Schema, table.Name);
                builder.AppendLine($"> - `{tableKey}`: showing 15 of {table.Columns.Count} columns");
            }
        }

        if (candidateTables.Count > maxTablesToShow)
        {
            builder.AppendLine();
            builder.AppendLine($"> **Note**: Diagram shows first {maxTablesToShow} tables. Total matching tables: {candidateTables.Count}");
        }

        if (relevantRelationships.Count > 100)
        {
            var totalRelationships = relationships
                .Count(r => tableNames.Contains(ToTableKey(r.FromSchema, r.FromTable)) &&
                           tableNames.Contains(ToTableKey(r.ToSchema, r.ToTable)));
            if (totalRelationships > 100)
            {
                builder.AppendLine();
                builder.AppendLine($"> **Note**: Diagram shows first 100 relationships. Total relationships: {totalRelationships}");
            }
        }

        return builder.ToString();
    }

    private static HashSet<string> MatchTablePatterns(
        IReadOnlyList<string> patterns,
        IReadOnlyList<DatabaseTable> allTables,
        IReadOnlyList<DatabaseRelationship> allRelationships,
        bool includeRelatedTables)
    {
        var matchedTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // First pass: match tables based on patterns
        foreach (var pattern in patterns)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                continue;
            }

            if (pattern.Contains('*', StringComparison.Ordinal))
            {
                // Wildcard pattern
                var regex = CreateTablePatternRegex(pattern);
                foreach (var table in allTables)
                {
                    var tableKey = ToTableKey(table.Schema, table.Name);
                    if (regex.IsMatch(tableKey))
                    {
                        matchedTables.Add(tableKey);
                    }
                }
            }
            else
            {
                // Exact match
                matchedTables.Add(pattern);
            }
        }

        // Second pass: include related tables if requested
        if (includeRelatedTables && matchedTables.Count > 0)
        {
            var relatedTables = new HashSet<string>(matchedTables, StringComparer.OrdinalIgnoreCase);
            bool addedMore;
            do
            {
                addedMore = false;
                var currentSet = new HashSet<string>(relatedTables, StringComparer.OrdinalIgnoreCase);

                foreach (var relationship in allRelationships)
                {
                    var fromKey = ToTableKey(relationship.FromSchema, relationship.FromTable);
                    var toKey = ToTableKey(relationship.ToSchema, relationship.ToTable);

                    if (currentSet.Contains(fromKey) && !relatedTables.Contains(toKey))
                    {
                        relatedTables.Add(toKey);
                        addedMore = true;
                    }

                    if (currentSet.Contains(toKey) && !relatedTables.Contains(fromKey))
                    {
                        relatedTables.Add(fromKey);
                        addedMore = true;
                    }
                }
            } while (addedMore);

            matchedTables = relatedTables;
        }

        return matchedTables;
    }

    private static Regex CreateTablePatternRegex(string pattern)
    {
        var escaped = Regex.Escape(pattern)
            .Replace("\\*", ".*", StringComparison.Ordinal);

        return new Regex($"^{escaped}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    private static string BuildSubsetDiagram(
        DatabaseDiagramGroup group,
        IReadOnlyList<DatabaseTable> allTables,
        IReadOnlyList<DatabaseRelationship> allRelationships,
        DatabaseDocumentationConfig config)
    {
        var matchedTableKeys = MatchTablePatterns(group.Tables, allTables, allRelationships, group.IncludeRelatedTables);
        
        if (matchedTableKeys.Count == 0)
        {
            return $"No tables match the pattern(s) for diagram group '{group.Name}'.";
        }

        // Filter tables and relationships to only matched ones
        var matchedTables = allTables
            .Where(t => matchedTableKeys.Contains(ToTableKey(t.Schema, t.Name)))
            .ToList();

        return BuildErDiagram(matchedTables, allRelationships, matchedTableKeys, null, config);
    }

    private static string ToTableKey(string schema, string table)
    {
        return $"{schema}.{table}";
    }

    private static string EscapeMermaidName(string name)
    {
        // Mermaid requires certain characters to be escaped or replaced
        // Replace dots and spaces with underscores, remove special chars
        return name
            .Replace(".", "_", StringComparison.Ordinal)
            .Replace(" ", "_", StringComparison.Ordinal)
            .Replace("-", "_", StringComparison.Ordinal)
            .Replace("(", "", StringComparison.Ordinal)
            .Replace(")", "", StringComparison.Ordinal)
            .Replace("[", "", StringComparison.Ordinal)
            .Replace("]", "", StringComparison.Ordinal);
    }

    private static string BuildColumnsMarkdown(DatabaseTable table)
    {
        if (table.Columns.Count == 0)
        {
            return "No columns found.";
        }

        var builder = new StringBuilder();
        builder.AppendLine("| Column | Type | Nullable | PK | FK | Default | Description |");
        builder.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");

        foreach (var column in table.Columns)
        {
            var type = FormatDataType(column);
            builder.AppendLine($"| {column.Name} | {type} | {(column.IsNullable ? "Yes" : "No")} | {(column.IsPrimaryKey ? "Yes" : "No")} | {(column.IsForeignKey ? "Yes" : "No")} | {Sanitize(column.DefaultValue)} | {Sanitize(column.Description)} |");
        }

        return builder.ToString();

        static string Sanitize(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "—";
            }

            return value
                .Replace("|", "\\|", StringComparison.Ordinal)
                .Replace("\r\n", " ", StringComparison.Ordinal)
                .Replace("\n", " ", StringComparison.Ordinal);
        }

        static string FormatDataType(DatabaseColumn column)
        {
            var type = column.DataType;
            var normalized = type.ToLowerInvariant();

            if (LengthBasedTypes.Contains(normalized))
            {
                if (column.MaxLength is null)
                {
                    return type;
                }

                if (column.MaxLength <= 0)
                {
                    return type + "(max)";
                }

                var length = column.MaxLength.Value;
                if (normalized.StartsWith("n", StringComparison.Ordinal))
                {
                    length /= 2;
                }

                return type + $"({length})";
            }

            if (PrecisionTypes.Contains(normalized) && column.NumericPrecision is { } precision)
            {
                return column.NumericScale is { } scale
                    ? type + $"({precision},{scale})"
                    : type + $"({precision})";
            }

            return type;
        }
    }

    private static string BuildRelationshipsMarkdown(IReadOnlyList<DatabaseRelationship> relationships, string schema, string table)
    {
        if (relationships.Count == 0)
        {
            return "No relationships recorded.";
        }

        var builder = new StringBuilder();
        builder.AppendLine("| Type | Column | References | Description |");
        builder.AppendLine("| --- | --- | --- | --- |");

        foreach (var relationship in relationships.OrderBy(r => r.Type, StringComparer.OrdinalIgnoreCase))
        {
            var isSource = string.Equals(relationship.FromSchema, schema, StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(relationship.FromTable, table, StringComparison.OrdinalIgnoreCase);

            string column;
            string reference;

            if (isSource)
            {
                column = relationship.FromColumn;
                reference = $"{relationship.ToSchema}.{relationship.ToTable}.{relationship.ToColumn}";
            }
            else
            {
                column = relationship.ToColumn;
                reference = $"{relationship.FromSchema}.{relationship.FromTable}.{relationship.FromColumn}";
            }

            builder.AppendLine($"| {relationship.Type} | {column} | {reference} | {relationship.Description ?? string.Empty} |");
        }

        return builder.ToString();
    }

    private static bool TableMatches(DatabaseRelationship relationship, string schema, string table)
    {
        return string.Equals(relationship.FromSchema, schema, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(relationship.FromTable, table, StringComparison.OrdinalIgnoreCase)
               || string.Equals(relationship.ToSchema, schema, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(relationship.ToTable, table, StringComparison.OrdinalIgnoreCase);
    }

    private static string ToObjectKey(string schema, string table)
    {
        return $"{schema}.{table}";
    }

    private static string ResolvePath(string? baseDirectory, string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
        {
            return relativePath;
        }

        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return Path.GetFullPath(relativePath);
        }

        return Path.GetFullPath(Path.Combine(baseDirectory, relativePath));
    }

    private static void EnsureReadOnlySql(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            throw new InvalidOperationException("Generated SQL is empty.");
        }

        var trimmed = sql.TrimStart();
        if (!trimmed.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("WITH", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Only read-only SELECT statements are permitted.");
        }

        var upper = trimmed.ToUpperInvariant();
        foreach (var keyword in ProhibitedTokens)
        {
            if (upper.Contains(keyword, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"The generated SQL contains a prohibited token ('{keyword.Trim()}').");
            }
        }
    }

    private static IReadOnlyList<string> GetSqlParameterNames(string sql)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in SqlParameterRegex.Matches(sql))
        {
            if (!match.Success)
            {
                continue;
            }

            var name = match.Groups[1].Value;
            if (!string.IsNullOrWhiteSpace(name))
            {
                names.Add(name);
            }
        }

        return names.ToList();
    }

    private static void EnsureParametersAvailable(
        IReadOnlyList<string> expected,
        IReadOnlyDictionary<string, string>? provided)
    {
        if (expected.Count == 0)
        {
            return;
        }

        if (provided is null)
        {
            throw new InvalidOperationException("This query requires parameters but none were supplied.");
        }

        var lookup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in provided.Keys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            lookup.Add(key);
            lookup.Add(key.TrimStart('@'));
        }
        foreach (var name in expected)
        {
            if (!lookup.Contains(name))
            {
                throw new InvalidOperationException($"Missing value for SQL parameter '{name}'.");
            }
        }
    }

    private sealed record DocumentationContext(
        DatabaseDocumentationConfig Config,
        DatabaseSchemaSnapshot Schema,
        IReadOnlyList<DatabaseRelationship> Relationships,
        DatabaseContextBundle ContextBundle,
        DatabaseQueryTemplateFile? QueryTemplates);

    private static void ValidateConfig(DatabaseDocumentationConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.Connection.ConnectionString))
        {
            throw new InvalidOperationException("Database connection string is required in the dbdocs configuration.");
        }

        if (config.Output is null || string.IsNullOrWhiteSpace(config.Output.Root))
        {
            throw new InvalidOperationException("Output.root must be specified in the dbdocs configuration.");
        }

        if (config.Prompting is null)
        {
            throw new InvalidOperationException("Prompting configuration is required for database documentation.");
        }
    }

    private static async Task<Dictionary<string, string>> LoadExistingTableDocumentsAsync(DatabaseDocumentationConfig config, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var tablesDir = Path.Combine(config.Output.Root, config.Output.TablesDirectory);

        if (!Directory.Exists(tablesDir))
        {
            return result;
        }

        var files = Directory.GetFiles(tablesDir, "*.md", SearchOption.TopDirectoryOnly);
        foreach (var file in files)
        {
            try
            {
                var relPath = Path.GetRelativePath(config.Output.Root, file).Replace('\\', '/');
                var content = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
                result[relPath] = content;
            }
            catch
            {
                // Skip files that can't be read
            }
        }

        return result;
    }

    private static string ExtractTableOverviewFromExisting(string existingContent)
    {
        // Extract content from the table-overview generated region
        var startMarker = "<!-- BEGIN GENERATED:table-overview";
        var endMarker = "<!-- END GENERATED:table-overview -->";

        var startIndex = existingContent.IndexOf(startMarker, StringComparison.OrdinalIgnoreCase);
        if (startIndex < 0)
        {
            return string.Empty;
        }

        var hashStart = existingContent.IndexOf("HASH:", startIndex, StringComparison.OrdinalIgnoreCase);
        var hashEnd = existingContent.IndexOf("-->", hashStart, StringComparison.OrdinalIgnoreCase);
        if (hashEnd < 0)
        {
            return string.Empty;
        }

        var contentStart = hashEnd + 3; // After -->
        var endIndex = existingContent.IndexOf(endMarker, contentStart, StringComparison.OrdinalIgnoreCase);
        if (endIndex < 0)
        {
            return string.Empty;
        }

        return existingContent.Substring(contentStart, endIndex - contentStart).Trim();
    }

    private static Task<Dictionary<string, DatabaseTable>> LoadPreviousTableSnapshotsAsync(DatabaseDocumentationConfig config, CancellationToken cancellationToken)
    {
        // For now, we'll reconstruct from existing markdown files
        // In a more robust implementation, we'd store serialized table snapshots
        // For change detection, we'll rely on the changelog entries which already track changes
        return Task.FromResult(new Dictionary<string, DatabaseTable>(StringComparer.OrdinalIgnoreCase));
    }

    private static string BuildChangelogMarkdown(TableChangelog changelog)
    {
        if (changelog.Entries.Count == 0)
        {
            return "No changes recorded.";
        }

        var builder = new StringBuilder();
        builder.AppendLine("| Date | Type | Description |");
        builder.AppendLine("| --- | --- | --- |");

        foreach (var entry in changelog.Entries.Take(50)) // Limit to most recent 50 entries
        {
            var dateStr = entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss UTC");
            builder.AppendLine($"| {dateStr} | {entry.ChangeType} | {entry.Description} |");
        }

        if (changelog.Entries.Count > 50)
        {
            builder.AppendLine();
            builder.AppendLine($"> Showing most recent 50 of {changelog.Entries.Count} entries");
        }

        return builder.ToString();
    }
}

