# EF Plan Inspector

A JetBrains Rider plugin for EF Core developers on SQL Server. While your app runs, it shows the SQL that EF Core sends, links each command to the C# line that ran it, and (in later milestones) shows the query plan and related SQL Server data.

You don't change your app. The plugin loads a small .NET agent into processes you start with Run or Debug, using the runtime's startup hook feature.

## Status

Work proceeds in milestones. Milestones 0 and 1 are done; the rest are planned.

| Milestone | Scope | State |
|---|---|---|
| 0. Link | Plugin injects the agent, agent connects, SQL text appears in a basic tool window | Done |
| 1. Capture | Grouped statement list, Query tab, click-through to source, masking, settings, capture integration tests | Done |
| 2. Plans | Plan worker, Plan and Stats tabs, permission messages | Planned |
| 3. Diagnosis | Compare, Findings, History and Tables tabs, replay | Planned |
| 4. Finish | Release docs, overhead report, distributable zip | Planned |

See [docs/roadmap.md](docs/roadmap.md) for detail.

## Requirements

- JetBrains Rider 2026.2 or later.
- Apps on .NET 6 or later, using EF Core 8 or later. Older EF versions load the agent but capture nothing.
- SQL Server for the plan features in later milestones. Capture works with any EF relational provider.
- macOS is the tested platform. The code also targets Linux and Windows (Unix domain sockets exist on Windows 10 1803 and later), but neither has been tested yet.

## Install

Build the plugin zip (see [Build](#build)), then in Rider: Settings > Plugins > gear icon > Install Plugin from Disk, and pick `plugin/build/distributions/ef-plan-inspector-<version>.zip`. Restart Rider.

The plugin isn't on the JetBrains Marketplace.

## Use

1. Open your solution in Rider.
2. Open View > Tool Windows > EF Plan Inspector. "Inject into Run and Debug" is on by default.
3. Start your app with Run or Debug.
4. The status line shows the connected process. Each EF command appears in the list as it runs.

If nothing connects within five seconds, the status line says so. See [docs/troubleshooting.md](docs/troubleshooting.md).

Parameter values are hidden by default. See [docs/privacy.md](docs/privacy.md).

## Build

```sh
cd plugin
./gradlew buildPlugin      # zip in plugin/build/distributions
./gradlew runIde           # sandbox Rider with the plugin installed
```

You need the .NET 10 SDK on your PATH. You don't need a JDK: `./gradlew` downloads JDK 25 on first use. Full details are in [docs/building.md](docs/building.md).

## Test

```sh
dotnet test --project agent/tests/EfPlanInspector.Agent.Tests
cd plugin && ./gradlew test verifyPlugin
```

See [docs/testing.md](docs/testing.md), including how to run the SQL Server integration tests.

## Repository layout

```text
agent/src/EfPlanInspector.Agent/        .NET startup hook (net6.0, no NuGet packages)
agent/tests/EfPlanInspector.Agent.Tests/
plugin/                                 Rider plugin (Kotlin, Gradle)
samples/QueryLab/                       EF Core sample app used by tests and demos
tests/Shared/                           test helpers shared by .NET test projects
docs/                                   documentation and protocol fixtures
```

## Documentation

All documentation is in [docs/](docs/README.md).

## License

No license has been chosen yet. Third-party components are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
