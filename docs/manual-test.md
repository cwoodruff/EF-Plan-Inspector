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

## Milestone 1: capture

1. Run QueryLab (net10.0) with arguments `run sync-query n-plus-one repository failing-command`. Expected: four or more rows in the left table for the new run. The `n-plus-one` orders query shows count 20 and the flag `N+1?`. The failing query shows `error`.
2. Select the `sync-query` row. Expected: the Query tab shows the SQL with highlighting, Rows read 10, one parameter with value `(hidden)`, and a call stack whose first frame is `QueryLab.Scenarios.SyncQuery  Scenarios.cs:<line>`.
3. Double-click that frame. Expected: Scenarios.cs opens at the `// @line:sync-query` line.
4. Select the repository row. Expected: the first frame is `QueryLab.Repository.ListAsync` in Repository.cs and the outer caller `QueryLab.Scenarios.RepositoryQuery` is listed below it.
5. Open Settings > Tools > EF Plan Inspector, check Reveal parameter values, apply, and run again. Expected: the parameter shows `rare`.
6. Type `Orders` in the filter. Expected: only statements on the Orders table remain.
7. Run twice more. Expected: the run selector lists all runs; picking an older one shows its statements and stays on it until you pick Latest run.

## Milestone 2: plans

Use Settings > Appearance to switch themes. Do steps 2 to 6 once in a light theme (IntelliJ Light) and once in a dark theme (Darcula or Dark).

1. Run QueryLab (net10.0) with `serve`, and in a browser open `http://127.0.0.1:<port>/scenario/sniffing` (the port is in the Run console after `listening:`). Keep the app running.
2. Select the `SUM` statement and open the Plan tab. Expected: within a few seconds a graphical plan appears with the label `CachedPlan`, a line explaining it, and a QueryHash. Operators include an Index Seek and a Key Lookup. Lines connect the operators and are visible against the background.
3. Hover over an operator. Expected: a tooltip with estimated rows and costs, readable in the current theme.
4. Click links or try to drag the page. Expected: nothing navigates and no window opens.
5. Click Open XML. Expected: an editor tab named `CachedPlan.sqlplan.xml` with the showplan XML, read-only.
6. Click Save .sqlplan. Expected: a warning that plans can contain parameter values, then a save dialog. Cancel either.
7. Switch theme with the Plan tab open. Expected: the plan redraws in the new theme.
8. Open the Stats tab. Expected: executions, elapsed and CPU times, reads, compile time, and set options such as `251: ANSI_PADDING, Parallel Plan, ...`, followed by the permissions line.
9. If LAST_QUERY_PLAN_STATS is off, click Turn on LAST_QUERY_PLAN_STATS. Expected: a confirmation naming EfInspectorTest and the cost; after OK, the line shows it on and the Plan tab lists a `LastActualPlan` as well. Turn it off afterwards with `ALTER DATABASE SCOPED CONFIGURATION SET LAST_QUERY_PLAN_STATS = OFF` in EfInspectorTest.
10. Run the `recompile` scenario. Expected: the Plan tab shows `QueryStorePlan` and a note that OPTION (RECOMPILE) plans are not cached; the Stats tab shows Query Store averages.
11. Stop the app. Expected: Plan and Stats still show what was captured; Refresh is disabled with a tooltip saying the app has exited.

## Milestone 3: diagnosis

Keep QueryLab running in `serve` mode and run `/scenario/sniffing` again in the browser.

1. Select the `SUM` statement, open the Compare tab and click Compile for the latest values. Expected: two plans side by side. Left: `CachedPlan` compiled for `N'rare'` with an Index Seek. Right: `FreshCompile` compiled for `N'common'` with a Clustered Index Scan. The line above says the plan shapes differ.
2. Open the Plan tab and click Replay for actual plan, then Replay in the confirmation. Expected: an `ActualReplay` entry appears in the plan list; its operators show actual row counts.
3. Open the Findings tab. Expected: it analyzes `ActualReplay` and lists "Plan compiled for a different value" (`@category`, compiled `N'rare'`, runtime `N'common'`) and at least one "Far more rows than estimated", each with its values.
4. Select the ExecuteUpdate statement (run `/scenario/execute-update` first). Expected: Replay for actual plan is disabled, with a tooltip saying only LINQ queries can be replayed.
5. Open the History tab on the `SUM` statement. Expected: Query Store state READ_WRITE, at least one plan with executions and average duration, and intervals below.
6. Open the Tables tab. Expected: `dbo.Items` with 300000 rows, indexes `PK_Items` and `IX_Items_Category` with seeks and scans, and statistics with last updated times.
7. Stop the app and look at each tab again. Expected: what was already read stays; Compare and Replay are disabled with a tooltip; History and Tables say they are read while the app runs if they were never opened.
