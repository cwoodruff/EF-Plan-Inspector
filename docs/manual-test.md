# Manual checks in Rider

These need a person clicking through Rider. Run them in the sandbox IDE.

## Setup

1. In a terminal, export the test connection string so the sandbox IDE and the apps it starts inherit it:
   `export EFINSPECTOR_TEST_SQL='Server=localhost,1433;User ID=...;Password=...;TrustServerCertificate=True'`
2. Seed once: `dotnet run --project samples/QueryLab -f net10.0 -- seed`. Expected: prints `seeded`.
3. From `plugin/`, run `./gradlew runIde`. Expected: a sandbox Rider opens.
4. In the sandbox Rider, open `EfPlanInspector.slnx` from the repo root.
5. Open the tool window View > Tool Windows > EF Plan Inspector. Expected: "Inject into Run and Debug" is checked and the status says it is waiting for a run.

## Milestone 0: the link

1. Create a .NET Project run configuration for QueryLab, framework net10.0, program arguments `run sync-query async-query`.
2. Click Run. Expected: the console prints `sync-query: 10 rows, first Item 1` and `async-query: ...`. The status line shows `Connected: QueryLab (pid ..., .NET 10...)` (the process may be named `dotnet`), then `... exited.` The list shows two SELECT statements for that run.
3. Click Debug on the same configuration. Expected: the same output and two new rows in the list under a new run number. No row appears for a process named JetBrains.Debugger.Worker.
4. Set a breakpoint on the `sync-query` line in Scenarios.cs and Debug again. Expected: the breakpoint hits; after you resume, the commands appear.
5. Uncheck "Inject into Run and Debug" and Run again. Expected: the app runs as before and no new rows appear. Check it again afterwards.
6. Run `QueryLab` with framework net8.0 (needs the ASP.NET Core 8 runtime). Expected: rows appear with `.NET 8` in the status line.
7. Unit test runner: right-click `FrameTests` in agent/tests/EfPlanInspector.Agent.Tests and choose Run. The agent says hello as soon as it loads, even without EF, so the status line shows whether injection happened. Expected (prediction, not verified): the tests pass and the status line does not change, because Rider's test runner does not start tests through the Run and Debug patch extension. If it shows `Connected: ...` for the test host, note the process name.
