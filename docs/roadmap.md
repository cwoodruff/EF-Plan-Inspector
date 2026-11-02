# Roadmap

Each milestone ends at a gate. The next one starts only after the gate passes.

## Milestone 0: Link (done)

The patch extension injects the hook, the agent connects, and a raw list of SQL text appears in a basic tool window.

Gate: builds, unit tests and verifyPlugin pass; Run and Debug checked by hand in `./gradlew runIde`.

## Milestone 1: Capture (done)

- Tool window list grouped by SQL text: count, total, maximum and last duration, rows, source line. Run selector and filter. Possible N+1 flag when the same statement runs many times in a short window.
- Query tab: SQL, parameters, timings, row count, C# frames with click-through.
- Settings page: reveal parameters, allowed hosts, N+1 threshold, maximum groups per run.
- Integration tests with QueryLab as a child process: SQL and parameters for every scenario, call sites including cold-pool async and transactions, repository frames, row counts, errors, 50 parallel HTTP requests, no side effects, socket loss mid-run, net8.0 and net10.0, a hook path with a space.

## Milestone 2: Plans (done)

- Plan worker in the agent, one per server and database, one job at a time, with timeouts. Local servers only unless listed in allowed hosts.
- Plan lookup in a fixed order, with each result labeled: CachedPlan, LastActualPlan, QueryStorePlan, FreshCompile.
- Plan tab (graphical plan with html-query-plan in JCEF, XML fallback, Open XML, Save .sqlplan with a warning) and Stats tab.
- Readable messages for missing permissions, and an explicit button to enable LAST_QUERY_PLAN_STATS.

## Milestone 3: Diagnosis (done)

- Compare tab: the plan the app used beside a fresh compile for the latest runtime value.
- Findings tab: rules over the plan XML, each stating what the plan shows and which values prove it.
- History tab (Query Store by query_hash) and Tables tab (indexes, statistics age, row counts, modification counters).
- Replay for an actual plan: explicit request only, read-only commands only.
- Safety tests: DML never runs during plan work, showplan failures abort before any EXEC.

## Milestone 4: Finish (done)

README with install and use, overhead report, manual test steps, third-party notices, and a distributable zip from `./gradlew buildPlugin`. Gate: a clean clone builds and passes all tests from the documented commands.

## Out of scope

A ReSharper backend, static analysis of queries that never ran, debugger evaluation, Dapper or raw ADO.NET capture, plans for databases other than SQL Server, apps in containers or on remote hosts, and Marketplace publishing.
