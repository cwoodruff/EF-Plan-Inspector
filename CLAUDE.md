# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

EF Plan Inspector: a frontend-only JetBrains Rider plugin (Kotlin) plus a .NET startup hook (the agent). The plugin injects the agent into apps started with Run or Debug through `DOTNET_STARTUP_HOOKS`; the agent captures EF Core commands and sends them over a Unix domain socket as newline-delimited JSON. The plugin has no SQL, JDBC or credentials; all SQL Server work belongs in the agent.

docs/plan.md records decisions and where the build differs from the original brief. docs/protocol.md is the wire format.

## Commands

Run from the repo root unless noted. The sandbox's network proxy breaks NuGet TLS, so dotnet and Gradle commands need to run outside it.

```sh
dotnet build EfPlanInspector.slnx
dotnet test --project agent/tests/EfPlanInspector.Agent.Tests            # agent unit and contract tests
dotnet test --project agent/tests/EfPlanInspector.Agent.Tests --filter-method "*Masks*"   # one test (xunit.v3 on MTP)
EFPI_WRITE_FIXTURES=1 dotnet test --project agent/tests/EfPlanInspector.Agent.Tests     # rewrite protocol fixtures after a deliberate change

cd plugin
./gradlew test                                   # plugin unit tests (JUnit 5)
./gradlew test --tests '*ProtocolTest*'          # one class
./gradlew verifyPlugin                           # must report Compatible with no deprecated/internal/experimental usage
./gradlew runIde                                 # sandbox Rider with the plugin; builds and copies the agent
./gradlew buildPlugin                            # zip in plugin/build/distributions
```

`./gradlew` downloads JDK 25 itself (gradle-jvm-wrapper); no system JDK is needed.

Integration tests need `EFINSPECTOR_TEST_SQL`. On this machine it lives in `~/.efinspector-test.env` (mode 600, outside the repo); never copy the password into the repo:

```sh
source ~/.efinspector-test.env
dotnet test --project tests/EfPlanInspector.IntegrationTests
dotnet test --project tests/EfPlanInspector.IntegrationTests --filter-class "*CaptureTests"
```

Without the variable every integration test skips with a message, and a milestone gate can't pass on skips.

QueryLab needs `EFINSPECTOR_TEST_SQL` (any SQL Server connection string; the database is always forced to `EfInspectorTest`):

```sh
dotnet run --project samples/QueryLab -f net10.0 -- seed
dotnet run --project samples/QueryLab -f net10.0 -- run sync-query
```

## Where things are

- Agent capture: `agent/src/EfPlanInspector.Agent/` (`EfCapture`, `CallSites`, `PdbLocator`, `InspectorAgent`, `Protocol`).
- Agent plan work: `Plans/` (`PlanService` dispatches requests to one `PlanWorker` per server and database; `PlanResolver` is the lookup order; `FreshCompiler` the temp-procedure wrapper; `Diagnosis` has history, tables and replay; `ReadOnlyClassifier` guards replay). T-SQL is in `Sql/*.sql`.
- Plugin: `server/` (socket server, project service), `model/CaptureStore` (runs, groups, plan states), `ui/` (tool window and tabs; `ui/plan/` has the plan tabs and the JCEF view), `findings/` (rules over plan XML).
- Integration tests use `LabRun` (one QueryLab process per scenario) and `LabServer` (serve mode, with `Request` to talk to the agent). Tests that touch the plan cache or row data are in the `Database state` collection, which runs alone.

## Rules that are easy to break

- The agent targets net6.0 and references only the shared framework. No NuGet packages; read EF payloads and SqlClient types through cached reflection (`Payload.Get`). ADO.NET base types (`DbCommand`, `DbParameter`) are fine to use directly.
- Nothing in the agent may throw into the app or block its threads. Entry points catch everything and call `Fail`, which disables the agent.
- Parameter values are masked unless EF's LogParameterValues is true or `EFINSPECTOR_REVEAL_PARAMS=1`. Never write values or plan XML to files or logs.
- Never touch any database other than EfInspectorTest. Clear plans with `ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE`, never `DBCC FREEPROCCACHE`. T-SQL lives in embedded .sql resources with parameters.
- The plugin compiles with `-jvm-default=no-compatibility`; don't add `@JvmDefaultWithoutCompatibility`. Don't use internal platform API (the verifier fails on it).
- QueryLab queries stay on one line ending in `// @line:<name>`; integration tests read those markers for expected call sites.
- Changing a message means changing C# `Protocol`, Kotlin `Protocol`, docs/protocol.md and the fixtures together.
- Docs and UI text: plain and short, no emojis, no em-dashes.
