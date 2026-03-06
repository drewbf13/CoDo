using System.Diagnostics;
using CoDo.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace CoDo.Tui.Modules;

public sealed class CodeDocumentationTuiModule : ITuiModule
{
    public string Id => "code-docs";

    public string DisplayName => "Code Documentation";

    public string Description => "Generate Markdown documentation for source code sections.";

    public async Task<int> ExecuteAsync(TuiExecutionContext context, CancellationToken cancellationToken)
    {
        var configPath = GetOptionValue(context.Arguments, "--config", "-c");
        var lastExitCode = 0;
        var hasRun = false;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            AnsiConsole.MarkupLine($"[grey]Current config: {GetConfigDisplay(configPath)}[/]");

            var choice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("[bold]Select an action[/]")
                    .PageSize(4)
                    .AddChoices("Generate documentation", "Change config path", "Back to main menu"));

            AnsiConsole.WriteLine();

            switch (choice)
            {
                case "Generate documentation":
                    lastExitCode = await RunGenerationAsync(context, configPath, cancellationToken).ConfigureAwait(false);
                    hasRun = true;
                    break;
                case "Change config path":
                    configPath = PromptForConfigPath(configPath);
                    break;
                case "Back to main menu":
                    return hasRun ? lastExitCode : 0;
            }
        }
    }

    private static string? PromptForConfigPath(string? current)
    {
        var prompt = new TextPrompt<string>("Enter config path (leave empty to use defaults):")
            .AllowEmpty();

        if (!string.IsNullOrWhiteSpace(current))
        {
            prompt.DefaultValue(current);
        }

        var response = AnsiConsole.Prompt(prompt);
        var updated = string.IsNullOrWhiteSpace(response) ? null : response.Trim();

        AnsiConsole.MarkupLine($"[grey]Config path set to {GetConfigDisplay(updated)}[/]");
        AnsiConsole.WriteLine();

        return updated;
    }

    private static async Task<int> RunGenerationAsync(TuiExecutionContext context, string? configPath, CancellationToken cancellationToken)
    {
        await using var scope = context.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<DocumentationGenerationService>();

        var request = new DocumentationGenerationRequest(configPath);

        using var cts = new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, cancellationToken);

        var stopwatch = Stopwatch.StartNew();
        DocumentationGenerationResult? result = null;

        ConsoleCancelEventHandler? handler = null;
        handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            if (!cts.IsCancellationRequested)
            {
                cts.Cancel();
            }
        };

        Console.CancelKeyPress += handler;

        try
        {
            try
            {
                await AnsiConsole.Status()
                    .Spinner(Spinner.Known.Dots)
                    .StartAsync("Generating documentation...", async _ =>
                    {
                        result = await service.GenerateAsync(request, linkedCts.Token).ConfigureAwait(false);
                    });
            }
            catch (OperationCanceledException)
            {
                AnsiConsole.MarkupLine("[yellow]Operation canceled.[/]");
                AnsiConsole.WriteLine();
                return 2;
            }
            catch (Exception ex)
            {
                AnsiConsole.WriteException(ex, ExceptionFormats.ShortenEverything);
                AnsiConsole.WriteLine();
                return 1;
            }
            finally
            {
                stopwatch.Stop();
            }
        }
        finally
        {
            if (handler is not null)
            {
                Console.CancelKeyPress -= handler;
            }
        }

        if (result is null)
        {
            AnsiConsole.MarkupLine("[red]Generation failed with no result returned.[/]");
            AnsiConsole.WriteLine();
            return 1;
        }

        RenderSummary(result, stopwatch.Elapsed);

        if (result.HasErrors)
        {
            RenderErrors(result.Errors);
        }

        AnsiConsole.MarkupLine("[green]Done.[/]");
        AnsiConsole.WriteLine();

        return result.HasErrors ? 3 : 0;
    }

    private static string GetConfigDisplay(string? configPath)
    {
        return string.IsNullOrWhiteSpace(configPath)
            ? "(default search order)"
            : configPath;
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

    private static void RenderSummary(DocumentationGenerationResult result, TimeSpan elapsed)
    {
        var table = new Table()
            .Title("[bold]Run Summary[/]")
            .Border(TableBorder.Rounded)
            .AddColumn("Metric")
            .AddColumn("Value");

        table.AddRow("Config", result.Config.Output.Path);
        table.AddRow("Files", result.FileCount.ToString());
        table.AddRow("Sections", result.SectionCount.ToString());
        table.AddRow("Documents", result.DocumentCount.ToString());
        table.AddRow("Duration", elapsed.ToString("g"));

        AnsiConsole.Write(table);
    }

    private static void RenderErrors(IReadOnlyCollection<string> errors)
    {
        if (errors.Count == 0)
        {
            return;
        }

        var table = new Table()
            .Title("[bold red]Errors[/]")
            .Border(TableBorder.Minimal)
            .AddColumn("Section failures");

        foreach (var error in errors)
        {
            table.AddRow(error);
        }

        AnsiConsole.Write(table);
    }
}

