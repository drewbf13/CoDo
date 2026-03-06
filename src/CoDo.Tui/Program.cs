using CoDo.Application.Abstractions;
using CoDo.Application.Services;
using CoDo.Infrastructure.DependencyInjection;
using CoDo.Tui.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Spectre.Console;

return await RunAsync(args).ConfigureAwait(false);

static async Task<int> RunAsync(string[] args)
{
    // No need for workarounds when running from terminal - Spectre.Console detects it automatically

    var builder = Host.CreateApplicationBuilder(args);

    builder.Logging.ClearProviders();
    builder.Logging.AddSimpleConsole(options =>
    {
        options.SingleLine = true;
        options.TimestampFormat = "HH:mm:ss ";
    });

    builder.Services.AddCoDoInfrastructure();
    builder.Services.AddScoped<DocumentationGenerationService>();
    builder.Services.AddScoped<DatabaseDocumentationService>();
    builder.Services.AddSingleton<ITuiModule, CodeDocumentationTuiModule>();
    builder.Services.AddSingleton<ITuiModule, DatabaseDocumentationTuiModule>();

    using var host = builder.Build();
    await host.StartAsync().ConfigureAwait(false);

    try
    {
        // Verify interactive mode was set correctly
        var isInteractive = AnsiConsole.Profile.Capabilities.Interactive;
        System.Diagnostics.Debug.WriteLine($"After reflection attempt - IsInteractive: {isInteractive}");
        
        if (!isInteractive && System.Diagnostics.Debugger.IsAttached)
        {
            AnsiConsole.MarkupLine("[yellow]Warning: Terminal may not be fully interactive. Some features may not work.[/]");
            AnsiConsole.WriteLine();
        }

        var modules = host.Services
            .GetServices<ITuiModule>()
            .OrderBy(module => module.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (modules.Count == 0)
        {
            AnsiConsole.MarkupLine("[red]No TUI modules are registered. Check configuration.[/]");
            return 1;
        }

        AnsiConsole.Write(new FigletText("CoDo").Color(Color.Green));
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[grey]Use the menu to kick off documentation runs when you're ready.[/]");
        AnsiConsole.WriteLine();

        var context = new TuiExecutionContext(host, args);
        var lastExitCode = 0;
        var hasRun = false;

        // Check for API key on startup
        var apiKeyProvider = host.Services.GetRequiredService<CoDo.Application.Abstractions.IOpenAiApiKeyProvider>();
        if (!apiKeyProvider.HasApiKey())
        {
            try
            {
                var setKey = AnsiConsole.Confirm(
                    "[yellow]OpenAI API key not found. Would you like to set it now?[/]",
                    true);
                
                if (setKey)
                {
                    await SetApiKeyAsync(apiKeyProvider, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    AnsiConsole.MarkupLine("[yellow]You can set it later via the Settings menu.[/]");
                    AnsiConsole.WriteLine();
                }
            }
            catch (System.NotSupportedException ex) when (ex.Message.Contains("interactive"))
            {
                // Skip interactive prompt if terminal is not interactive
                AnsiConsole.MarkupLine("[yellow]OpenAI API key not found. Set it via the Settings menu.[/]");
                AnsiConsole.WriteLine();
            }
        }

        while (true)
        {
            AnsiConsole.MarkupLine("[bold]Available modules[/]");
            foreach (var module in modules)
            {
                AnsiConsole.MarkupLine($"[green]{module.DisplayName}[/]: [grey]{module.Description}[/]");
            }
            AnsiConsole.WriteLine();

            string choice;
            try
            {
                var prompt = new SelectionPrompt<string>()
                    .Title("[bold]Select a module[/]")
                    .PageSize(Math.Clamp(modules.Count + 2, 3, 10))
                    .AddChoices(modules.Select(m => m.DisplayName))
                    .AddChoices("Settings")
                    .AddChoices("Exit");

                choice = AnsiConsole.Prompt(prompt);
            }
            catch (System.NotSupportedException ex) when (ex.Message.Contains("interactive"))
            {
                AnsiConsole.MarkupLine("[red]Error: Terminal is not interactive.[/]");
                AnsiConsole.MarkupLine("[yellow]This application requires an interactive terminal.[/]");
                AnsiConsole.MarkupLine("[grey]Try running from a terminal with: dotnet run --project src/CoDo.Tui[/]");
                AnsiConsole.MarkupLine($"[grey]Debug info: {ex.Message}[/]");
                return 1;
            }
            AnsiConsole.WriteLine();

            if (choice.Equals("Exit", StringComparison.OrdinalIgnoreCase))
            {
                return hasRun ? lastExitCode : 0;
            }

            if (choice.Equals("Settings", StringComparison.OrdinalIgnoreCase))
            {
                await RunSettingsMenuAsync(host.Services, CancellationToken.None).ConfigureAwait(false);
                continue;
            }

            var selectedModule = modules.First(m => m.DisplayName.Equals(choice, StringComparison.OrdinalIgnoreCase));
            var exitCode = await selectedModule.ExecuteAsync(context, CancellationToken.None).ConfigureAwait(false);
            lastExitCode = exitCode;
            hasRun = true;
        }
    }
    finally
    {
        await host.StopAsync().ConfigureAwait(false);
    }

    static async Task RunSettingsMenuAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var apiKeyProvider = services.GetRequiredService<IOpenAiApiKeyProvider>();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var hasKey = apiKeyProvider.HasApiKey();
            var keyStatus = hasKey ? "[green]Set[/]" : "[red]Not Set[/]";
            AnsiConsole.MarkupLine($"[grey]OpenAI API Key: {keyStatus}[/]");
            AnsiConsole.WriteLine();

            var choice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("[bold]Settings[/]")
                    .PageSize(4)
                    .AddChoices(
                        "Set OpenAI API Key",
                        "Back to main menu"));

            AnsiConsole.WriteLine();

            switch (choice)
            {
                case "Set OpenAI API Key":
                    await SetApiKeyAsync(apiKeyProvider, cancellationToken).ConfigureAwait(false);
                    break;
                case "Back to main menu":
                    return;
            }
        }
    }

    static async Task SetApiKeyAsync(IOpenAiApiKeyProvider apiKeyProvider, CancellationToken cancellationToken)
    {
        AnsiConsole.MarkupLine("[bold]OpenAI API Key Configuration[/]");
        AnsiConsole.MarkupLine("[grey]Enter your OpenAI API key. It will be stored locally in .codo/openai-api-key.txt[/]");
        AnsiConsole.WriteLine();

        var apiKey = AnsiConsole.Prompt(
            new TextPrompt<string>("API Key:")
                .PromptStyle("yellow")
                .Secret()
                .ValidationErrorMessage("API key cannot be empty.")
                .Validate(key => !string.IsNullOrWhiteSpace(key)));

        try
        {
            await apiKeyProvider.SetApiKeyAsync(apiKey.Trim(), cancellationToken).ConfigureAwait(false);
            AnsiConsole.MarkupLine("[green]API key saved successfully![/]");
            AnsiConsole.WriteLine();
        }
        catch (Exception ex)
        {
            AnsiConsole.WriteException(ex, ExceptionFormats.ShortenEverything);
            AnsiConsole.WriteLine();
        }
    }
}
