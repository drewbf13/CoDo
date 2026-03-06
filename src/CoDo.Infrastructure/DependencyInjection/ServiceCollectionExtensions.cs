using CoDo.Application.Abstractions;
using CoDo.Infrastructure.Configuration;
using CoDo.Infrastructure.Database;
using CoDo.Infrastructure.Discovery;
using CoDo.Infrastructure.Extraction;
using CoDo.Infrastructure.Git;
using CoDo.Infrastructure.Llm;
using CoDo.Infrastructure.Output;
using CoDo.Infrastructure.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace CoDo.Infrastructure.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddCoDoInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton<GitService>();

        services.AddTransient<IConfigProvider, YamlConfigProvider>();
        services.AddTransient<IFileDiscoveryService, FileDiscoveryService>();
        services.AddTransient<ISectionExtractor, RegexSectionExtractor>();
        services.AddTransient<IRenderer, MarkdownRenderer>();
        services.AddTransient<IDocumentWriter, FileSystemDocumentWriter>();

        services.AddTransient<IDatabaseConfigProvider, DatabaseYamlConfigProvider>();
        services.AddTransient<IDatabaseMetadataProvider, SqlServerMetadataProvider>();
        services.AddTransient<RegionedMarkdownDocumentWriter>();
        services.AddTransient<RegionedHtmlDocumentWriter>();
        services.AddTransient<IDatabaseDocumentWriterFactory, DatabaseDocumentWriterFactory>();
        services.AddTransient<IDatabaseQueryTemplateProvider, YamlDatabaseQueryTemplateProvider>();
        services.AddTransient<IDatabaseQueryExecutor, SqlServerQueryExecutor>();
        services.AddTransient<IDatabaseSchemaVersionTracker, FileSystemSchemaVersionTracker>();

        services.AddSingleton<IOpenAiApiKeyProvider, FileSystemOpenAiApiKeyProvider>();

        services.AddHttpClient<OpenAiPromptService>();
        services.AddTransient<IPromptService>(sp => sp.GetRequiredService<OpenAiPromptService>());

        services.AddHttpClient<OpenAiDatabasePromptService>();
        services.AddTransient<IDatabasePromptService>(sp => sp.GetRequiredService<OpenAiDatabasePromptService>());

        return services;
    }
}

