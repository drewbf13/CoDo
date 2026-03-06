using CoDo.Api.Modules;
using CoDo.Application.Services;
using CoDo.Infrastructure.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddCoDoInfrastructure();
builder.Services.AddScoped<DocumentationGenerationService>();
builder.Services.AddScoped<DatabaseDocumentationService>();
builder.Services.AddLogging();
builder.Services.AddSingleton<IApiModule, CodeDocumentationApiModule>();
builder.Services.AddSingleton<IApiModule, DatabaseDocumentationApiModule>();

var app = builder.Build();

foreach (var module in app.Services.GetServices<IApiModule>())
{
    module.MapEndpoints(app);
}

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();
