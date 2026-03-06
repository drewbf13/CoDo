# CoDo

CoDo generates documentation from C# (and other) source files by extracting configured sections and pushing them through an LLM pipeline. The project now follows a clean architecture so the core workflow can be reused by multiple runtimes.

## Solution layout

- `src/CoDo.Domain` – domain models for code and database documentation (e.g., `Config`, `DatabaseDocumentationConfig`, `SectionHit`, `RegionedDocument`).
- `src/CoDo.Application` – use cases such as `DocumentationGenerationService` and `DatabaseDocumentationService` plus abstraction interfaces.
- `src/CoDo.Infrastructure` – YAML config loaders, git-backed discovery, regex section extraction, SQL Server metadata introspection, OpenAI prompt adapters, markdown writers, and DI helpers (`AddCoDoInfrastructure`).
- `src/CoDo.Tui` – Spectre.Console powered TUI host over the application service.
- `src/CoDo.Api` – ASP.NET Core minimal API exposing a `/generate` endpoint.
- `codo.yaml` / `codo.code.sample.yaml` – example configurations used by both runtimes.
- `codo.db.sample.yaml` / `codo.queries.sample.yaml` – sample database documentation and query configuration files.

## Prerequisites

- .NET 9 SDK
- `OPENAI_API_KEY` environment variable (required for the OpenAI prompt adapter)
- Optional: `git` installed if you want to inspect generated repos when running the git-backed discovery locally
- Optional: set either `CODO_GIT_USERNAME`/`CODO_GIT_PASSWORD` or `CODO_GIT_PAT` when cloning from authenticated remotes (e.g., Azure DevOps)
- Git Credential Manager is used automatically when available; override its path with `CODO_GCM_PATH` if it isn't on `PATH`

## Running the TUI

```
dotnet run --project src/CoDo.Tui -- --config codo.yaml --db-config dbdocs.yaml
```

The TUI now hosts pluggable modules:

- **Code Documentation** – existing workflow driven by `codo.yaml`.
- **Database Documentation** – SQL Server introspection, Markdown generation with hashed regions, and natural-language SQL assistant driven by `dbdocs.yaml` and (optionally) `queries.yaml`.
- Conventions can be defined in `dbdocs.yaml` (see sample) to auto-link columns that follow naming rules. For example, a `column_suffix: CodeId` convention will generate logical relationships to `CodeManagement.CodeValue.Id` for every matching column.
- After previewing the generated SQL, you can view the parameter-injected statement and execute it immediately with a selectable row limit, returning results inline in the TUI.
- You can iteratively refine the generated SQL by supplying follow-up prompts; each refinement runs through the LLM with the previous SQL included for context.

Use the menu to pick a module. You can override the database configuration path interactively or pass `--db-config` / `--dbc` on the command line. Cancel any long-running action with `Ctrl+C`.

## Running the Web API

```
dotnet run --project src/CoDo.Api
```

Call the endpoint:

Key endpoints:

- `POST /code-docs/generate` – run the original source documentation pipeline.
- `POST /db-docs/generate` – introspect SQL Server / Azure SQL, merge YAML-defined relationships/conventions, and emit Markdown with hashed regions.
- `GET /db-docs/queries` – list saved natural-language query templates from `queries.yaml`.
- `POST /db-docs/queries/run` – generate read-only SQL from ad-hoc prompts or saved templates, with optional execution that returns tabular results.
- `POST /db-docs/queries/refine` – refine an existing SQL query based on new natural language instructions.

Example request bodies:

```
POST http://localhost:5000/code-docs/generate
{
  "configPath": "codo.yaml"
}

POST http://localhost:5000/db-docs/generate
{
  "configPath": "dbdocs.yaml"
}

POST http://localhost:5000/db-docs/queries/run
{
  "prompt": "Show orders placed this month including customer name",
  "useSavedQuery": false,
  "configPath": "dbdocs.yaml",
  "execute": true,
  "maxRows": 200,
  "refinements": [
    "Only include orders with TotalAmount > 0",
    "Sort secondarily by OrderNumber"
  ],
  "parameters": {
    "startDate": "2025-10-01",
    "endDate": "2025-10-31"
  }
}

POST http://localhost:5000/db-docs/queries/refine
{
  "prompt": "Add a filter for active orders only",
  "existingSql": "SELECT * FROM Orders",
  "existingResolvedSql": "SELECT * FROM Orders",
  "existingExplanation": "Returns all orders",
  "configPath": "dbdocs.yaml",
  "execute": false,
  "maxRows": 200
}
```

Errors still produce RFC7807 responses, and cancellations return status 499.

## Extending / replacing infrastructure

New adapters can be added by implementing the abstractions in `CoDo.Application` and registering them in the DI container. Existing runtimes automatically pick up the changes because they only depend on the interfaces.
