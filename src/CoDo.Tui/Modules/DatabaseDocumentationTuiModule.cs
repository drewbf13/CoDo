using System.Globalization;
using System.Text.RegularExpressions;
using CoDo.Application.Services;
using CoDo.Domain.Database;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace CoDo.Tui.Modules;

public sealed class DatabaseDocumentationTuiModule : ITuiModule
{
    public string Id => "db-docs";

    public string DisplayName => "Database Documentation";

    public string Description => "Generate SQL Server documentation and LLM-powered read-only queries.";

    public async Task<int> ExecuteAsync(TuiExecutionContext context, CancellationToken cancellationToken)
    {
        var configPath = GetOptionValue(context.Arguments, "--db-config", "--dbc");
        var lastExitCode = 0;
        var hasRun = false;
        
        // Manage projects - try to load current project first
        string? currentProject = LoadCurrentProject();
        
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            
            // Load or select project
            currentProject = SelectOrCreateProject(currentProject, cancellationToken);
            if (string.IsNullOrWhiteSpace(currentProject))
            {
                return 0; // User cancelled
            }
            
            // Ensure config path is set - check if default config exists or prompt for one
            if (string.IsNullOrWhiteSpace(configPath))
            {
                // Try to find default config for current project
                configPath = FindDefaultConfigForProject(currentProject);
                
                // If no default config found, require initialization
                if (string.IsNullOrWhiteSpace(configPath))
                {
                    AnsiConsole.MarkupLine($"[yellow]No database configuration found for project '{currentProject}'.[/]");
                    AnsiConsole.MarkupLine("[grey]A configuration file is required to use database documentation features.[/]");
                    AnsiConsole.WriteLine();
                    
                    var initialize = AnsiConsole.Confirm(
                        "[yellow]Would you like to initialize a configuration file now?[/]",
                        true);
                    
                    if (initialize)
                    {
                        configPath = await InitializeConfigAsync(currentProject, cancellationToken).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(configPath))
                        {
                            AnsiConsole.MarkupLine("[red]Configuration initialization cancelled.[/]");
                            AnsiConsole.MarkupLine("[yellow]Please set a config path using 'Change config path' or initialize a new config.[/]");
                            AnsiConsole.WriteLine();
                            // Go back to project selection
                            continue;
                        }
                    }
                    else
                    {
                        AnsiConsole.MarkupLine("[yellow]Configuration is required. Please set a config path or initialize a new config.[/]");
                        AnsiConsole.WriteLine();
                        // Go back to project selection
                        continue;
                    }
                }
            }

            // Validate config path exists if explicitly set
            if (!string.IsNullOrWhiteSpace(configPath) && !File.Exists(configPath))
            {
                AnsiConsole.MarkupLine($"[red]Configuration file not found: {configPath}[/]");
                AnsiConsole.MarkupLine("[yellow]Please set a valid config path or initialize a new config.[/]");
                AnsiConsole.WriteLine();
                configPath = null; // Reset to allow user to set a new path
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Show project and config status
                AnsiConsole.MarkupLine($"[bold cyan]Project:[/] [green]{currentProject}[/]");
                AnsiConsole.MarkupLine($"[grey]Database config: {GetConfigDisplay(configPath)}[/]");
                AnsiConsole.WriteLine();
                
                // If no config is set, limit available options
                if (string.IsNullOrWhiteSpace(configPath))
                {
                    AnsiConsole.MarkupLine("[yellow]⚠ Configuration required before proceeding[/]");
                    AnsiConsole.WriteLine();
                }

                var choices = new List<string>();
                
                if (!string.IsNullOrWhiteSpace(configPath))
                {
                    choices.AddRange(new[]
                    {
                        "Generate documentation",
                        "Run saved query",
                        "Run ad-hoc query"
                    });
                }
                
                choices.AddRange(new[]
                {
                    "Change config path",
                    "Initialize new config",
                    "Switch project",
                    "Create new project",
                    "Back to main menu"
                });

                var choice = AnsiConsole.Prompt(
                    new SelectionPrompt<string>()
                        .Title("[bold]Select a database action[/]")
                        .PageSize(6)
                        .AddChoices(choices));

                AnsiConsole.WriteLine();

                // Block operations that require config
                if (string.IsNullOrWhiteSpace(configPath) && 
                    (choice == "Generate documentation" || choice == "Run saved query" || choice == "Run ad-hoc query"))
                {
                    AnsiConsole.MarkupLine("[red]A configuration file is required for this operation.[/]");
                    AnsiConsole.MarkupLine("[yellow]Please set a config path or initialize a new config first.[/]");
                    AnsiConsole.WriteLine();
                    continue;
                }

                switch (choice)
                {
                    case "Generate documentation":
                        lastExitCode = await RunDocumentationAsync(context, configPath, cancellationToken).ConfigureAwait(false);
                        hasRun = true;
                        break;
                    case "Run saved query":
                        await RunSavedQueryAsync(context, configPath, cancellationToken).ConfigureAwait(false);
                        break;
                    case "Run ad-hoc query":
                        await RunAdHocQueryAsync(context, configPath, cancellationToken).ConfigureAwait(false);
                        break;
                    case "Change config path":
                        var newPath = PromptForConfigPath(configPath);
                        if (!string.IsNullOrWhiteSpace(newPath) && File.Exists(newPath))
                        {
                            configPath = newPath;
                        }
                        else if (!string.IsNullOrWhiteSpace(newPath))
                        {
                            AnsiConsole.MarkupLine($"[red]File not found: {newPath}[/]");
                            AnsiConsole.MarkupLine("[yellow]Config path not updated.[/]");
                            AnsiConsole.WriteLine();
                        }
                        else
                        {
                            // User cleared the path - try to find default for current project
                            configPath = FindDefaultConfigForProject(currentProject);
                            if (string.IsNullOrWhiteSpace(configPath))
                            {
                                AnsiConsole.MarkupLine("[yellow]No default config found. Using default resolution.[/]");
                                AnsiConsole.WriteLine();
                            }
                        }
                        break;
                    case "Initialize new config":
                        var initializedPath = await InitializeConfigAsync(currentProject, cancellationToken).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(initializedPath))
                        {
                            configPath = initializedPath;
                        }
                        break;
                    case "Switch project":
                        currentProject = null; // Reset to trigger project selection
                        configPath = null; // Reset config path
                        break; // Break inner loop to go back to project selection
                    case "Create new project":
                        var newProject = CreateNewProject(cancellationToken);
                        if (!string.IsNullOrWhiteSpace(newProject))
                        {
                            currentProject = newProject;
                            configPath = null; // Reset config path for new project
                            break; // Break inner loop to go back to project selection
                        }
                        break;
                    case "Back to main menu":
                        return hasRun ? lastExitCode : 0;
                }
                
                // If project was switched, break inner loop to select new project
                if (string.IsNullOrWhiteSpace(currentProject))
                {
                    break;
                }
            }
        }
    }
    
    private static string? SelectOrCreateProject(string? currentProject, CancellationToken cancellationToken)
    {
        var projectsDir = Path.Combine(".codo", "projects");
        var projects = ListProjects(projectsDir);
        
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            
            AnsiConsole.MarkupLine("[bold]Database Documentation - Project Selection[/]");
            if (!string.IsNullOrWhiteSpace(currentProject))
            {
                AnsiConsole.MarkupLine($"[green]Current project: {currentProject}[/]");
            }
            AnsiConsole.WriteLine();
            
            var choices = new List<string>();
            
            if (projects.Count > 0)
            {
                choices.AddRange(projects);
            }
            
            choices.AddRange(new[]
            {
                "Create new project",
                "Back to main menu"
            });
            
            var choice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("[bold]Select a project[/]")
                    .PageSize(Math.Clamp(choices.Count, 3, 10))
                    .AddChoices(choices));
            
            AnsiConsole.WriteLine();
            
            if (choice.Equals("Back to main menu", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            
            if (choice.Equals("Create new project", StringComparison.OrdinalIgnoreCase))
            {
                var newProject = CreateNewProject(cancellationToken);
                if (!string.IsNullOrWhiteSpace(newProject))
                {
                    return newProject;
                }
                continue;
            }
            
            // Selected an existing project
            if (projects.Contains(choice))
            {
                SaveCurrentProject(choice);
                return choice;
            }
        }
    }
    
    private static List<string> ListProjects(string projectsDir)
    {
        var projects = new List<string>();
        
        if (!Directory.Exists(projectsDir))
        {
            return projects;
        }
        
        var directories = Directory.GetDirectories(projectsDir);
        foreach (var dir in directories)
        {
            var projectName = Path.GetFileName(dir);
            if (!string.IsNullOrWhiteSpace(projectName) && !projectName.StartsWith(".", StringComparison.Ordinal))
            {
                projects.Add(projectName);
            }
        }
        
        return projects.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }
    
    private static string? CreateNewProject(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        AnsiConsole.MarkupLine("[bold]Create New Project[/]");
        AnsiConsole.MarkupLine("[grey]Projects help organize multiple database documentation configurations.[/]");
        AnsiConsole.WriteLine();
        
        var projectName = AnsiConsole.Prompt(
            new TextPrompt<string>("Project name:")
                .ValidationErrorMessage("Project name cannot be empty.")
                .Validate(name => !string.IsNullOrWhiteSpace(name) && 
                                 !name.Contains(Path.DirectorySeparatorChar) &&
                                 !name.Contains(Path.AltDirectorySeparatorChar) &&
                                 !name.Contains('.') &&
                                 name.Trim().Length > 0));
        
        projectName = projectName.Trim();
        
        var projectsDir = Path.Combine(".codo", "projects");
        var projectDir = Path.Combine(projectsDir, projectName);
        
        if (Directory.Exists(projectDir))
        {
            var useExisting = AnsiConsole.Confirm(
                $"[yellow]Project '{projectName}' already exists. Use it?[/]",
                true);
            
            if (useExisting)
            {
                SaveCurrentProject(projectName);
                return projectName;
            }
            
            return null;
        }
        
        Directory.CreateDirectory(projectDir);
        SaveCurrentProject(projectName);
        
        AnsiConsole.MarkupLine($"[green]Project '{projectName}' created successfully![/]");
        AnsiConsole.MarkupLine($"[grey]Project directory: {Path.GetFullPath(projectDir)}[/]");
        AnsiConsole.WriteLine();
        
        return projectName;
    }
    
    private static void SaveCurrentProject(string projectName)
    {
        var currentProjectFile = Path.Combine(".codo", "current-project.txt");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(currentProjectFile)!);
            File.WriteAllText(currentProjectFile, projectName);
        }
        catch
        {
            // Ignore errors saving current project
        }
    }
    
    private static string? LoadCurrentProject()
    {
        var currentProjectFile = Path.Combine(".codo", "current-project.txt");
        if (!File.Exists(currentProjectFile))
        {
            return null;
        }
        
        try
        {
            var projectName = File.ReadAllText(currentProjectFile).Trim();
            var projectsDir = Path.Combine(".codo", "projects");
            var projectDir = Path.Combine(projectsDir, projectName);
            
            if (Directory.Exists(projectDir))
            {
                return projectName;
            }
        }
        catch
        {
            // Ignore errors loading current project
        }
        
        return null;
    }
    
    private static string? FindDefaultConfigForProject(string projectName)
    {
        var candidates = new[]
        {
            Path.Combine(".codo", "projects", projectName, "db", "dbdocs.yaml"),
            Path.Combine(".codo", "db", "dbdocs.yaml"),
            "dbdocs.yaml"
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static async Task<int> RunDocumentationAsync(TuiExecutionContext context, string? configPath, CancellationToken cancellationToken)
    {
        await using var scope = context.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<DatabaseDocumentationService>();
        var configProvider = scope.ServiceProvider.GetRequiredService<CoDo.Application.Abstractions.IDatabaseConfigProvider>();

        try
        {
            // Load config and check format
            var config = await configProvider.LoadAsync(configPath, context: null, cancellationToken).ConfigureAwait(false);
            var currentFormat = config.Output.Format?.ToLowerInvariant() ?? "markdown";
            
            // Always prompt for format to allow override
            var outputFormat = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title($"[bold]Select output format[/] [grey](current: {currentFormat})[/]")
                    .AddChoices("markdown", "html"));
            
            AnsiConsole.WriteLine();

            DatabaseDocumentationResult? result = null;

            await AnsiConsole.Status()
                .Spinner(Spinner.Known.Aesthetic)
                .StartAsync($"Generating database documentation ({outputFormat})...", async _ =>
                {
                    result = await service.GenerateAsync(new DatabaseDocumentationRequest(configPath, Format: outputFormat), cancellationToken).ConfigureAwait(false);
                });

            if (result is null)
            {
                AnsiConsole.MarkupLine("[red]No result returned from generation.[/]");
                AnsiConsole.WriteLine();
                return 1;
            }

            RenderDocumentationSummary(result);
            return 0;
        }
        catch (OperationCanceledException)
        {
            AnsiConsole.MarkupLine("[yellow]Database documentation canceled.[/]");
            AnsiConsole.WriteLine();
            return 2;
        }
        catch (Exception ex)
        {
            AnsiConsole.WriteException(ex, ExceptionFormats.ShortenEverything);
            AnsiConsole.WriteLine();
            return 1;
        }
    }

    private static async Task RunSavedQueryAsync(TuiExecutionContext context, string? configPath, CancellationToken cancellationToken)
    {
        await using var scope = context.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<DatabaseDocumentationService>();

        try
        {
            var templates = await service.GetQueryTemplatesAsync(configPath, cancellationToken).ConfigureAwait(false);
            if (templates.Count == 0)
            {
                AnsiConsole.MarkupLine("[yellow]No saved queries found. Add entries to queries.yaml to enable this option.[/]");
                AnsiConsole.WriteLine();
                return;
            }

            var selection = AnsiConsole.Prompt(
                new SelectionPrompt<DatabaseQueryTemplate>()
                    .Title("[bold]Select a saved query[/]")
                    .PageSize(Math.Clamp(templates.Count, 3, 10))
                    .AddChoices(templates)
                    .UseConverter(t => FormatTemplateLabel(t)));

            var parameters = CollectParameters(selection.Parameters);

            var baseRequest = new DatabaseQueryRequest(
                selection.Description ?? selection.Prompt,
                parameters,
                true,
                selection.Id);

            await RunQueryWorkflowAsync(service, baseRequest, parameters, selection, configPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AnsiConsole.WriteException(ex, ExceptionFormats.ShortenEverything);
            AnsiConsole.WriteLine();
        }
    }

    private static async Task RunAdHocQueryAsync(TuiExecutionContext context, string? configPath, CancellationToken cancellationToken)
    {
        var prompt = AnsiConsole.Ask<string>("Enter the natural language request (blank to cancel):");
        if (string.IsNullOrWhiteSpace(prompt))
        {
            AnsiConsole.MarkupLine("[grey]Ad-hoc query canceled.[/]");
            AnsiConsole.WriteLine();
            return;
        }

        var parameters = CollectAdHocParameters();

        await using var scope = context.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<DatabaseDocumentationService>();

        try
        {
            var baseRequest = new DatabaseQueryRequest(prompt, parameters, false, null);
            await RunQueryWorkflowAsync(service, baseRequest, parameters, null, configPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AnsiConsole.WriteException(ex, ExceptionFormats.ShortenEverything);
            AnsiConsole.WriteLine();
        }
    }

    private static async Task RunQueryWorkflowAsync(
        DatabaseDocumentationService service,
        DatabaseQueryRequest baseRequest,
        Dictionary<string, string> parameters,
        DatabaseQueryTemplate? template,
        string? configPath,
        CancellationToken cancellationToken)
    {
        DatabaseQueryResponse? currentResponse = null;

        // Generate initial query
        var response = await service.GenerateQueryAsync(baseRequest, configPath, cancellationToken).ConfigureAwait(false);
        RenderQueryResponse(response);
        currentResponse = response;

        await MaybeExecuteAsync(service, response, parameters, template, configPath, cancellationToken).ConfigureAwait(false);

        // Refinement loop
        while (true)
        {
            var refine = AnsiConsole.Confirm("Would you like to refine this query?", false);
            if (!refine)
            {
                break;
            }

            var refinementPrompt = AnsiConsole.Prompt(
                new TextPrompt<string>("Enter your refinement instructions:")
                    .ValidationErrorMessage("Refinement prompt cannot be empty.")
                    .Validate(p => !string.IsNullOrWhiteSpace(p)));

            try
            {
                var refinementRequest = new DatabaseQueryRefinementRequest(
                    refinementPrompt.Trim(),
                    currentResponse.Sql,
                    currentResponse.ResolvedSql,
                    currentResponse.Explanation,
                    parameters,
                    baseRequest.UseSavedQuery,
                    baseRequest.QueryId,
                    false,
                    null);

                response = await service.RefineQueryAsync(refinementRequest, configPath, cancellationToken).ConfigureAwait(false);
                RenderQueryResponse(response);
                currentResponse = response;

                await MaybeExecuteAsync(service, response, parameters, template, configPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AnsiConsole.WriteException(ex, ExceptionFormats.ShortenEverything);
                AnsiConsole.WriteLine();
            }
        }
    }

    private static async Task MaybeExecuteAsync(
        DatabaseDocumentationService service,
        DatabaseQueryResponse response,
        IReadOnlyDictionary<string, string> parameters,
        DatabaseQueryTemplate? template,
        string? configPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(response.Sql))
        {
            AnsiConsole.MarkupLine("[red]No SQL was generated.[/]");
            AnsiConsole.WriteLine();
            return;
        }

        var execute = AnsiConsole.Confirm("Execute this query now?", false);
        if (!execute)
        {
            return;
        }

        var maxRows = PromptForMaxRows();

        try
        {
            var execution = await service.ExecuteQueryAsync(response, parameters, template, configPath, maxRows, cancellationToken).ConfigureAwait(false);
            RenderExecutionResult(execution);
        }
        catch (Exception ex)
        {
            AnsiConsole.WriteException(ex, ExceptionFormats.ShortenEverything);
            AnsiConsole.WriteLine();
        }
    }

    private static Dictionary<string, string> CollectParameters(IReadOnlyList<DatabaseQueryParameter> parameters)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var parameter in parameters)
        {
            var label = parameter.Required
                ? $"Enter value for [green]{Markup.Escape(parameter.Name)}[/] ({parameter.Type ?? "string"})"
                : $"Enter value for [green]{Markup.Escape(parameter.Name)}[/] ({parameter.Type ?? "string"}) [grey](optional)[/]";

            while (true)
            {
                var prompt = new TextPrompt<string>(label + ":")
                    .AllowEmpty();

                var input = AnsiConsole.Prompt(prompt);

                if (string.IsNullOrWhiteSpace(input))
                {
                    if (!parameter.Required)
                    {
                        break;
                    }

                    AnsiConsole.MarkupLine("[red]This parameter is required.[/]");
                    continue;
                }

                values[parameter.Name] = input.Trim();
                break;
            }
        }

        return values;
    }

    private static Dictionary<string, string> CollectAdHocParameters()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            var name = AnsiConsole.Prompt(new TextPrompt<string>("Parameter name (leave blank to finish):").AllowEmpty());
            if (string.IsNullOrWhiteSpace(name))
            {
                break;
            }

            var value = AnsiConsole.Prompt(new TextPrompt<string>($"Value for [green]{Markup.Escape(name)}[/]:"));
            result[name.Trim()] = value.Trim();
        }

        return result;
    }

    private static int? PromptForMaxRows()
    {
        var choice = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title("[bold]Select maximum rows to return[/]")
                .AddChoices("50", "100", "200", "500", "1000", "Unlimited"));

        return choice.Equals("Unlimited", StringComparison.OrdinalIgnoreCase)
            ? null
            : int.Parse(choice, CultureInfo.InvariantCulture);
    }

    private static void RenderDocumentationSummary(DatabaseDocumentationResult result)
    {
        var table = new Table()
            .Title("[bold]Database Documentation Summary[/]")
            .Border(TableBorder.Rounded)
            .AddColumn("Metric")
            .AddColumn("Value");

        table.AddRow("Output Root", result.Config.Output.Root);
        table.AddRow("Overview File", result.Config.Output.OverviewFile);
        table.AddRow("Tables", result.TableCount.ToString());
        table.AddRow("Relationships", result.RelationshipCount.ToString());
        table.AddRow("Documents", result.GeneratedDocuments.Count.ToString());

        AnsiConsole.Write(table);
        AnsiConsole.WriteLine();
    }

    private static void RenderQueryResponse(DatabaseQueryResponse response)
    {
        var sqlPanel = new Panel(new Markup("[cyan]" + Markup.Escape(response.Sql) + "[/]"))
        {
            Header = new PanelHeader("Generated SQL"),
            Border = BoxBorder.Rounded
        };

        AnsiConsole.Write(sqlPanel);

        if (!string.IsNullOrWhiteSpace(response.ResolvedSql) &&
            !string.Equals(response.Sql, response.ResolvedSql, StringComparison.Ordinal))
        {
            AnsiConsole.WriteLine();
            var resolvedPanel = new Panel(new Markup("[green]" + Markup.Escape(response.ResolvedSql) + "[/]"))
            {
                Header = new PanelHeader("SQL with parameters"),
                Border = BoxBorder.Rounded
            };

            AnsiConsole.Write(resolvedPanel);
        }

        if (!string.IsNullOrWhiteSpace(response.Explanation))
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[grey]Explanation:[/]");
            AnsiConsole.MarkupLine(Markup.Escape(response.Explanation));
        }

        if (response.FromSavedQuery && !string.IsNullOrWhiteSpace(response.QueryId))
        {
            AnsiConsole.MarkupLine($"[grey]Source query: {response.QueryId}[/]");
        }

        AnsiConsole.WriteLine();
    }

    private static void RenderExecutionResult(DatabaseQueryExecutionResult execution)
    {
        var resolvedSql = string.IsNullOrWhiteSpace(execution.ResolvedSql) ? execution.Sql : execution.ResolvedSql;

        var executedPanel = new Panel(new Markup("[cyan]" + Markup.Escape(resolvedSql) + "[/]"))
        {
            Header = new PanelHeader("Executed SQL"),
            Border = BoxBorder.Rounded
        };

        AnsiConsole.Write(executedPanel);
        AnsiConsole.WriteLine();

        if (execution.Rows.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]Query executed successfully but returned no rows.[/]");
            AnsiConsole.WriteLine();
            return;
        }

        var table = new Table().Border(TableBorder.Rounded);
        foreach (var column in execution.Columns)
        {
            table.AddColumn(column);
        }

        foreach (var row in execution.Rows)
        {
            var cells = execution.Columns
                .Select(column => Markup.Escape(FormatCell(row.TryGetValue(column, out var value) ? value : null)))
                .ToArray();

            table.AddRow(cells);
        }

        AnsiConsole.Write(table);
        AnsiConsole.WriteLine();

        AnsiConsole.MarkupLine($"[grey]Rows returned:[/] {execution.RowCount}");

        if (execution.Truncated)
        {
            AnsiConsole.MarkupLine("[grey]Results truncated. Increase the row limit to see more.[/]");
            AnsiConsole.WriteLine();
        }
    }

    private static string FormatCell(object? value)
    {
        return value switch
        {
            null => "(null)",
            DateTime dt => dt.ToString("u", CultureInfo.InvariantCulture),
            DateTimeOffset dto => dto.ToUniversalTime().ToString("u", CultureInfo.InvariantCulture),
            decimal dec => dec.ToString(CultureInfo.InvariantCulture),
            double dbl => dbl.ToString(CultureInfo.InvariantCulture),
            float fl => fl.ToString(CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
        };
    }

    private static string? PromptForConfigPath(string? current)
    {
        var prompt = new TextPrompt<string>("Enter database config path (blank for defaults):").AllowEmpty();

        if (!string.IsNullOrWhiteSpace(current))
        {
            prompt.DefaultValue(current);
        }

        var response = AnsiConsole.Prompt(prompt);
        var updated = string.IsNullOrWhiteSpace(response) ? null : response.Trim();

        AnsiConsole.MarkupLine($"[grey]Database config set to {GetConfigDisplay(updated)}[/]");
        AnsiConsole.WriteLine();
        return updated;
    }

    private static string GetConfigDisplay(string? configPath)
    {
        return string.IsNullOrWhiteSpace(configPath) ? "(default dbdocs.yaml)" : configPath;
    }

    private static string? GetOptionValue(string[] arguments, string longName, string shortName)
    {
        for (var i = 0; i < arguments.Length; i++)
        {
            var arg = arguments[i];

            if (arg.StartsWith(longName + "=", StringComparison.Ordinal))
            {
                return arg[(longName.Length + 1)..];
            }

            if (arg.StartsWith(shortName + "=", StringComparison.Ordinal))
            {
                return arg[(shortName.Length + 1)..];
            }

            if (arg.Equals(longName, StringComparison.Ordinal) || arg.Equals(shortName, StringComparison.Ordinal))
            {
                if (i + 1 < arguments.Length)
                {
                    return arguments[i + 1];
                }

                return null;
            }
        }

        return null;
    }

    private static string FormatTemplateLabel(DatabaseQueryTemplate template)
    {
        var description = string.IsNullOrWhiteSpace(template.Description) ? template.Prompt : template.Description;
        return $"{template.Id} — {description}";
    }

    private static bool ConfigExists()
    {
        var candidates = new[]
        {
            ".codo/db/dbdocs.yaml",
            "dbdocs.yaml",
            "dbdocs.sample.yaml"
        };

        return candidates.Any(File.Exists);
    }

    private static string? FindDefaultConfig()
    {
        var candidates = new[]
        {
            ".codo/db/dbdocs.yaml",
            "dbdocs.yaml"
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static async Task<string?> InitializeConfigAsync(string projectName, CancellationToken cancellationToken)
    {
        AnsiConsole.MarkupLine("[bold]Database Configuration Initialization[/]");
        AnsiConsole.MarkupLine("[grey]This will create a configuration file with example settings.[/]");
        AnsiConsole.MarkupLine($"[grey]Project: {projectName}[/]");
        AnsiConsole.WriteLine();

        // Default to project-specific directory
        var defaultConfigDir = Path.Combine(".codo", "projects", projectName, "db");
        var configDir = AnsiConsole.Prompt(
            new TextPrompt<string>($"Configuration directory (default: {defaultConfigDir}):")
                .DefaultValue(defaultConfigDir)
                .AllowEmpty());

        if (string.IsNullOrWhiteSpace(configDir))
        {
            configDir = defaultConfigDir;
        }

        var configPath = Path.Combine(configDir, "dbdocs.yaml");
        var fullConfigPath = Path.GetFullPath(configPath);

        if (File.Exists(fullConfigPath))
        {
            var overwrite = AnsiConsole.Confirm($"[yellow]Configuration file already exists at {fullConfigPath}. Overwrite?[/]", false);
            if (!overwrite)
            {
                return null;
            }
        }

        // Load example template
        var examplePath = ".codo/db/dbdocs.example.yaml";
        if (!File.Exists(examplePath))
        {
            examplePath = Path.Combine(".codo", "projects", projectName, "db", "dbdocs.example.yaml");
            if (!File.Exists(examplePath))
            {
                examplePath = "dbdocs.sample.yaml";
            }
        }

        string template;
        if (File.Exists(examplePath))
        {
            template = await File.ReadAllTextAsync(examplePath, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // Generate minimal template
            template = GenerateMinimalConfigTemplate();
        }

        // Prompt for connection string
        AnsiConsole.MarkupLine("[bold]Database Connection[/]");
        var connectionString = AnsiConsole.Prompt(
            new TextPrompt<string>("Connection string:")
                .ValidationErrorMessage("Connection string is required.")
                .Validate(cs => !string.IsNullOrWhiteSpace(cs)));

        var trustCert = AnsiConsole.Confirm("Trust server certificate?", false);

        // Update template with connection info
        template = template
            .Replace("Server=localhost;Database=YourDatabase;User Id=sa;Password=YourPassword;Encrypt=False", connectionString, StringComparison.Ordinal)
            .Replace("trust_server_certificate: true", $"trust_server_certificate: {trustCert.ToString().ToLowerInvariant()}", StringComparison.Ordinal)
            .Replace("trust_server_certificate: false", $"trust_server_certificate: {trustCert.ToString().ToLowerInvariant()}", StringComparison.Ordinal);
        
        // Update config_directory in the generated config to match the project structure
        var configDirRelative = Path.GetRelativePath(".", configDir).Replace('\\', '/');
        if (template.Contains("config_directory:", StringComparison.Ordinal))
        {
            template = Regex.Replace(template, @"config_directory:\s*""[^""]*""", $"config_directory: \"{configDirRelative}\"", RegexOptions.IgnoreCase);
        }
        else
        {
            // Add config_directory if not present (after version line)
            var versionLine = template.IndexOf("version:", StringComparison.Ordinal);
            if (versionLine >= 0)
            {
                var newlineIndex = template.IndexOf('\n', versionLine);
                if (newlineIndex >= 0)
                {
                    template = template.Insert(newlineIndex + 1, $"\nconfig_directory: \"{configDirRelative}\"\n");
                }
            }
        }

        // Create directory
        var dir = Path.GetDirectoryName(fullConfigPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // Write config file
        await File.WriteAllTextAsync(fullConfigPath, template, cancellationToken).ConfigureAwait(false);

        // Copy queries example if it doesn't exist
        var queriesExamplePath = ".codo/db/queries.example.yaml";
        if (!File.Exists(queriesExamplePath))
        {
            queriesExamplePath = Path.Combine(".codo", "projects", projectName, "db", "queries.example.yaml");
        }
        
        var queriesPath = Path.Combine(configDir, "queries.yaml");
        if (!File.Exists(queriesPath) && File.Exists(queriesExamplePath))
        {
            var queriesTemplate = await File.ReadAllTextAsync(queriesExamplePath, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(queriesPath, queriesTemplate, cancellationToken).ConfigureAwait(false);
        }

        AnsiConsole.MarkupLine($"[green]Configuration created at: {fullConfigPath}[/]");
        AnsiConsole.MarkupLine("[yellow]Please review and update the configuration before generating documentation.[/]");
        AnsiConsole.WriteLine();

        return configPath;
    }

    private static string GenerateMinimalConfigTemplate()
    {
        return @"version: 0.1

connection:
  connection_string: ""Server=localhost;Database=YourDatabase;User Id=sa;Password=YourPassword;Encrypt=False""
  trust_server_certificate: true

schemas: []

include_tables: []

exclude_tables: []

prompting:
  provider: openai
  model: gpt-4o-mini
  temperature: 0.2
  max_tokens: 4000

output:
  root: ""out/db""
  overview_file: ""Database.md""
  tables_directory: ""tables""

queries:
  queries_path: "".codo/db/queries.yaml""
  allow_ad_hoc: true
";
    }
}

