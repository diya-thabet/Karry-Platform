---
title: "Backend: solution layout and dependency rules"
area: architecture
tags: [tutorial, backend, layout, layers, architecture-tests]
source: "Karry.slnx, tests/Karry.ArchitectureTests, tools/new-module.sh"
status: draft
last_updated: 2026-12-11
---

# Solution layout and dependency rules

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

The solution file is `Karry.slnx` at the repository root.

```mermaid
flowchart TB
    root["Karry-Platform"] --> src["src"]
    root --> tests["tests"]
    root --> deploy["deploy: docker, database, keycloak, observability"]
    root --> tools["tools: checks and templates"]
    root --> docs["docs"]
    src --> be["backend"]
    src --> fe["frontend"]
    be --> h["Karry.Host"]
    be --> w["Karry.Workers"]
    be --> k["Karry.SharedKernel"]
    be --> b["Karry.BuildingBlocks"]
    be --> mods["Modules: 18 folders"]
```

## The six projects of a module

Every module folder has the same six projects. Learn one and you know all.

| Project | What goes there | Must not |
|---|---|---|
| `Karry.Modules.X.Domain` | Entities, value types, business rules, domain events | know the database or HTTP |
| `Karry.Modules.X.Application` | Use cases ("create material"), permissions list, **ports** (interfaces such as `IMaterialStore`) | know EF Core or HTTP |
| `Karry.Modules.X.Infrastructure` | EF Core context, migrations, stores, calls to outside systems | contain business rules |
| `Karry.Modules.X.Api` | The `IModule` class and the endpoints | contain business rules |
| `Karry.Modules.X.Contracts` | Small interfaces and records other modules may use | contain logic |
| `Karry.Modules.X.Tests` | Tests of this module | |

A **port** is an interface that says what the use case needs ("save this material"). The Infrastructure project provides the real thing. Tests can provide a fake one.

## Who may reference whom

```mermaid
flowchart BT
    sk["SharedKernel"]
    bb["BuildingBlocks"] --> sk
    dom["X.Domain"] --> sk
    con["X.Contracts"] --> sk
    app["X.Application"] --> dom
    app --> con
    app --> bb
    inf["X.Infrastructure"] --> app
    apip["X.Api"] --> app
    apip --> inf
    host["Karry.Host and Karry.Workers"] --> apip
    host --> inf
    app -.->|"only Contracts of other modules"| other["Y.Contracts"]
```

The rules that a test enforces (`tests/Karry.ArchitectureTests`):

1. A module may use another module **only through its `Contracts`** project.
2. A lower layer never depends on a higher layer.
3. `Domain` and `Contracts` take no infrastructure packages. `Domain` uses neither ASP.NET Core nor BuildingBlocks.
4. Nothing references a host project (tests may).
5. SharedKernel depends on nothing above it.
6. Every project is listed in the solution file.
7. Aggregates have **no public setters**; a tenant ID is never publicly settable.
8. Every domain event has a stable, unique type name and an audit subject.
9. Two API request or response types never share one name.

If CI says `architecture` failed, you broke one of these. The test message names the two projects.

## Where do I put my code?

```mermaid
flowchart TD
    q["What are you writing?"] --> a{"A business rule?"}
    a -- "yes" --> dom["Domain"]
    a -- "no" --> b{"Steps of a use case?"}
    b -- "yes" --> app["Application"]
    b -- "no" --> c{"Talks to a database or outside system?"}
    c -- "yes" --> inf["Infrastructure"]
    c -- "no" --> d{"HTTP shape?"}
    d -- "yes" --> apip["Api"]
    d -- "no" --> e["Shared plumbing: BuildingBlocks"]
```

## How a module is registered

Modules are listed by hand. Nothing is found by magic.

- API: `src/backend/Karry.Host/ModuleCatalog.cs`
- Workers: `src/backend/Karry.Workers/WorkerModules.cs` and `WorkerServices.cs`

Each module's `Api` project implements `IModule`:

```csharp
public interface IModule
{
    string Name { get; }                       // used in the route /api/v1/{name}
    void AddServices(IServiceCollection services, IConfiguration configuration);
    void MapEndpoints(IEndpointRouteBuilder endpoints);
    IReadOnlyList<PermissionDefinition> Permissions => [];
    IReadOnlyList<SensitiveFieldDefinition> SensitiveFields => [];
}
```

Create a new module with `tools/new-module.sh <Name>`. It generates the six projects from a template and prints the next steps.

## Central settings

| File | Controls |
|---|---|
| `global.json` | .NET SDK version |
| `Directory.Build.props` | Compiler settings for all projects |
| `Directory.Packages.props` | **All NuGet package versions** (change a version here, not in a project) |
| `packages.lock.json` (per project) | Exact resolved packages; commit them |
