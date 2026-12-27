# Development

VibeSwarm is a .NET 10 app: a Blazor WebAssembly client, an ASP.NET Core server with SignalR, and
Entity Framework Core on SQLite or MySQL.

## Build, run and test

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Git, on Windows, Linux or macOS.

```bash
dotnet build VibeSwarm.sln
dotnet test
dotnet run --project src/VibeSwarm.Web
```

To publish a copy to run elsewhere:

```bash
dotnet publish src/VibeSwarm.Web/VibeSwarm.Web.csproj -c Release -o ./build/vibeswarm /p:UseAppHost=false
```

## Migrations

EF Core bakes provider-specific SQL into a migration when it is generated — SQLite emits
`TEXT` columns where MySQL needs `char(36)` — so one migration set cannot serve both
providers. VibeSwarm therefore keeps a set per provider:

```
src/VibeSwarm.Web/Data/Migrations/
├── Sqlite/     # owned by SqliteVibeSwarmDbContext
└── MySql/      # owned by MySqlVibeSwarmDbContext
```

`VibeSwarmDbContext` itself owns no migrations. Everything that applies them goes through
`DataServiceExtensions.CreateMigrationContext`, which picks the set matching the configured
provider.

**Every schema change must be generated for both providers:**

```bash
dotnet ef migrations add <Name> --project src/VibeSwarm.Web \
  --context SqliteVibeSwarmDbContext --output-dir Data/Migrations/Sqlite
dotnet ef migrations add <Name> --project src/VibeSwarm.Web \
  --context MySqlVibeSwarmDbContext  --output-dir Data/Migrations/MySql
```

`MigrationSetsStayInStepTests` fails the build if one set drifts from the other, so a
forgotten provider is caught by `dotnet test` rather than by a failed deployment.

Never delete, rename or rewrite a migration that has been in a [release](releasing.md#keep-updates-safe):
existing installs have already run it.

On MySQL, string columns with a `MaxLength` of 1000 or more are mapped to `LONGTEXT`.
InnoDB caps a row at 65,535 bytes and utf8mb4 costs 4 bytes per character, so without this
the `AppSettings`, `Jobs` and `CriticalErrorLogs` tables exceed the limit and cannot be
created. `MaxLength` is still enforced by EF validation.

## Project structure

```
VibeSwarm/
├── src/
│   ├── VibeSwarm.Client/     # Blazor WebAssembly front-end
│   ├── VibeSwarm.Shared/     # Shared models, services, utilities
│   └── VibeSwarm.Web/        # Server — API, SignalR, Identity, CLI orchestration
│       ├── Deploy/launcher.sh # Runs installed copies; applies and rolls back updates
│       └── .env.example      # Configuration template
├── docs/                     # These pages
├── install.sh                # The installer
├── CHANGELOG.md              # Release notes
├── build/                    # Published output
└── README.md
```
