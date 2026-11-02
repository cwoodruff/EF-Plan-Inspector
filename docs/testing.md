# Testing

## Suites

| Suite | Framework | Needs | Command |
|---|---|---|---|
| Agent unit and contract tests | xUnit v3 | nothing | `dotnet test --project agent/tests/EfPlanInspector.Agent.Tests` |
| Plugin unit tests | JUnit 5 | nothing | `cd plugin && ./gradlew test` |
| Plugin verification | Plugin Verifier | nothing | `cd plugin && ./gradlew verifyPlugin` |
| Integration tests | xUnit v3 | SQL Server, `EFINSPECTOR_TEST_SQL` | `dotnet test --project tests/EfPlanInspector.IntegrationTests` |

xUnit v3 runs on Microsoft.Testing.Platform. `global.json` opts in, so `dotnet test` takes `--project`.

Overhead (`OverheadTests`): a loop of 5,000 simple queries with and without the agent on both runtimes; fails only above 5 ms per query. Results are in [overhead.md](overhead.md).

## Running one test

```sh
dotnet test --project agent/tests/EfPlanInspector.Agent.Tests --filter-method "*Masks_values_by_default"
dotnet test --project agent/tests/EfPlanInspector.Agent.Tests --filter-class "*HookListTests"
cd plugin && ./gradlew test --tests '*ProtocolTest*'
```

## What the agent tests cover

- Frame filtering, the project root rule, `obj/` and `bin/` exclusion, and async and lambda name cleanup.
- Startup hook list cleanup, including other hooks, Windows separators and empty entries.
- Configuration parsing and the debugger worker filter.
- The bounded queue: drop-oldest, drop count, never blocking.
- JSON output: masking on and off, 1 MB of SQL, quotes, control characters, `</script>`, line separators, emoji, lone surrogates.
- Lifecycle: the agent stays quiet (no console output, disabled) with no socket, a path that isn't a socket, or a bad token; it connects with the right token; it disables itself when the plugin goes away.

## What the plugin tests cover

- Merging `DOTNET_STARTUP_HOOKS`: empty, existing value, already present, separators in paths.
- Socket path format and the byte length limit.
- Protocol parsing from the shared fixtures, and malformed input.
- The socket server: owner-only permissions, token accepted and rejected, hello required, socket file removed on close.

## Protocol fixtures

`docs/protocol-fixtures/*.ndjson` hold one sample message each. The agent tests build each message and compare it with the fixture as JSON. The plugin tests parse the same files and check every field. `welcome.ndjson` goes the other way: the plugin test writes it and the agent test reads it.

After a deliberate protocol change, rewrite the agent-written fixtures and review the diff:

```sh
EFPI_WRITE_FIXTURES=1 dotnet test --project agent/tests/EfPlanInspector.Agent.Tests
git diff docs/protocol-fixtures
```

## Integration tests against SQL Server

They start QueryLab as a child process with `DOTNET_STARTUP_HOOKS` set, from a copy of the agent in a folder whose name has a space, and a test socket server standing in for the plugin. QueryLab's echo interceptor (`QUERYLAB_ECHO_SQL=1`) writes what EF sent to stderr, so the tests compare it with what the agent captured. Expected call-site lines come from the `// @line:` markers in QueryLab.

What they prove, on net8.0 and net10.0:

- The hook loads with no app changes.
- Exact SQL and parameters for every scenario, and LogParameterValues reported correctly.
- The call-site file and line for every scenario, including cold-pool async and explicit transactions.
- All repository frames arrive, innermost first, with the outer caller present.
- Row counts match the rows returned, and ExecuteUpdate reports records affected.
- A failing command is reported, and the app's own exception output is unchanged.
- 50 parallel HTTP requests each map to their own endpoint line (net10.0).
- Killing the socket mid-run leaves the app serving requests (net10.0).
- App output and row data match with and without the agent.
- `Clone()` opens after SqlClient strips the password (SQL authentication).

Plan tests, which run one at a time because they share the plan cache:

- Characterization of facts 9 and 10: SHOWPLAN_XML returns no plan for a parameterized command, and only an EXECUTE PROC stub for a text `sp_executesql`. If SQL Server changes this, these fail.
- Parameterized, no-parameter and auto-parameterized commands each find their own cached plan.
- Sniffing: after clearing the plan cache, the cached plan is compiled for `rare` (seek with lookups), the fresh compile for the runtime value `common` scans, and both share a QueryHash.
- OPTION (RECOMPILE) has no cache row and falls back to Query Store with the right label and note.
- Every cache row for a statement is returned (two rows from different SET options).
- LAST_QUERY_PLAN_STATS: the enable request works and the last actual plan has actual rows.
- DML safety: snapshots, wrapper compiles and showplan on ExecuteUpdate and SaveChanges leave row data unchanged.
- Abort safety: when showplan is not on, the EXEC never runs; without SHOWPLAN permission the wrapper is refused and changes nothing.
- Pool safety: after a failed plan job, and after a session left in showplan mode, app queries get rows, not plans.
- Guards: a non-local host refuses plan work unless allowed; a low-privilege login gets a readable message.
- Every embedded .sql resource runs against the server.

Diagnosis tests:

- QueryHash matches across the cached plan, the fresh compile and the replay; the replay carries runtime value `common` against compiled value `rare`.
- Replay refuses ExecuteUpdate, SaveChanges and raw SQL even when asked directly, and row data stays unchanged.
- History lists Query Store plans and intervals, a forced plan after sp_query_store_force_plan, and a hint after sp_query_store_set_hints. Both are undone afterwards.
- Tables lists Items with 300,000 rows, its indexes and key columns, and statistics with row counts and modification counters.

Plugin Findings tests run each rule against plans from html-query-plan's test_plans and against plans generated from EfInspectorTest (`plugin/src/test/resources/plans/efinspectortest/`), and check that the XML parser refuses a DTD.

The low-privilege tests create a login named `efpi_lowpriv_<8 hex>` with a user in EfInspectorTest only, and drop it afterwards.

They read the connection string from `EFINSPECTOR_TEST_SQL`. Any login with rights to create a database will do; the tests always use their own database, `EfInspectorTest`, which they create, seed and may drop. They never touch another database.

```sh
export EFINSPECTOR_TEST_SQL='Server=localhost,1433;User ID=sa;Password=<yours>;TrustServerCertificate=True'
```

Never commit a connection string with a password. If the variable is missing, the integration tests skip with a message, and a milestone gate can't pass on skipped tests.

## Manual checks

Some checks need a person in Rider. They are in [manual-test.md](manual-test.md).
