# EF Plan Inspector

A JetBrains Rider plugin for EF Core developers on SQL Server. While your app runs, it shows the SQL that EF Core sends, links each command to the C# line that ran it, and shows the query plan and related SQL Server data: stats, Query Store history, indexes and statistics, and findings that point at what the plan shows.

You don't change your app. The plugin loads a small .NET agent into processes you start with Run or Debug, using the runtime's startup hook feature. All SQL Server work happens inside your app, through its own connection; the plugin has no credentials.

## Requirements

- JetBrains Rider 2026.2 or later.
- Apps on .NET 6 or later, using EF Core 8 or later. Older EF versions load the agent but capture nothing. Trimmed apps disable startup hooks by default.
- Plan features: SQL Server through Microsoft.Data.SqlClient, on this machine unless you allow other hosts. Capture works with any EF relational provider and any host.
- macOS is the tested platform. The code also targets Linux and Windows (Unix domain sockets exist on Windows 10 1803 and later), but neither has been tested yet.

## Install

1. Build the plugin zip (needs the .NET 10 SDK on your PATH; `./gradlew` downloads its own JDK):

   ```sh
   cd plugin
   ./gradlew buildPlugin
   ```

2. In Rider: Settings > Plugins > gear icon > Install Plugin from Disk, and pick `plugin/build/distributions/ef-plan-inspector-<version>.zip`.
3. Restart Rider.

The plugin isn't on the JetBrains Marketplace. To try it without touching your Rider, run `./gradlew runIde` instead; it opens a separate sandbox Rider with the plugin installed.

## Use

1. Open your solution and the tool window: View > Tool Windows > EF Plan Inspector. "Inject into Run and Debug" is on by default.
2. Start your app with Run or Debug. The status line shows the connected process.
3. Each exact SQL text appears once on the left, with its count, total, maximum and last time, rows, source line, and flags: `N+1?` for a statement run many times in a short window, `error` for failed executions.
4. Select a statement and use the tabs on the right:

| Tab | What it shows |
|---|---|
| Query | SQL, parameters, timings, row count and the C# call stack. Double-click a frame to open the line. |
| Plan | The plan SQL Server used, drawn graphically, with its label: cached plan, last actual plan, Query Store plan or fresh compile. Open XML, Save .sqlplan, and Replay for an actual plan. |
| Compare | The plan the app used beside a fresh compile for the latest parameter values, and whether their shapes differ. |
| Findings | What the plan shows, with the values that prove it: parameter sniffing, warnings, missing indexes, memory grants, bad row estimates, optimizer timeouts. |
| Stats | Executions, times, reads and rows from the plan cache, set options, and the login's permissions. |
| History | Query Store plans over time, forced plans, hints and variants. |
| Tables | Indexes, statistics age and modification counters, and row counts for the tables in the plan. |

Plans, Compare, Replay, History and Tables are read through the running app. What was already read stays after the app exits.

Settings > Tools > EF Plan Inspector has the privacy setting, allowed hosts, the N+1 threshold and the statement limit.

Parameter values are hidden by default and nothing is written to disk. See [docs/privacy.md](docs/privacy.md). If nothing connects, see [docs/troubleshooting.md](docs/troubleshooting.md). The agent adds about 0.1 ms per query; see [docs/overhead.md](docs/overhead.md).

## Build and test

```sh
dotnet build EfPlanInspector.slnx
dotnet test --project agent/tests/EfPlanInspector.Agent.Tests

# integration tests need a SQL Server; they use only a database named EfInspectorTest
export EFINSPECTOR_TEST_SQL='Server=localhost,1433;User ID=sa;Password=<yours>;TrustServerCertificate=True'
dotnet test --project tests/EfPlanInspector.IntegrationTests

cd plugin
./gradlew test verifyPlugin buildPlugin
```

Details in [docs/building.md](docs/building.md) and [docs/testing.md](docs/testing.md).

## Repository layout

```text
agent/src/EfPlanInspector.Agent/        .NET startup hook (net6.0, no NuGet packages)
agent/tests/EfPlanInspector.Agent.Tests/
plugin/                                 Rider plugin (Kotlin, Gradle)
samples/QueryLab/                       EF Core sample app used by tests and demos
tests/EfPlanInspector.IntegrationTests/ real SQL Server, real processes
tests/Shared/                           test helpers shared by .NET test projects
docs/                                   documentation and protocol fixtures
```

## Documentation

All documentation is in [docs/](docs/README.md): getting started, architecture, the agent, the plugin, the wire protocol, privacy, building, testing, QueryLab, troubleshooting, overhead, and manual checks.

## License

No license has been chosen yet. Third-party components are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
