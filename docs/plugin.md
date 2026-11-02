# Plugin

Source: `plugin/src/main/kotlin/dev/woody/efinspector/`. Plugin id `dev.woody.efinspector`, for Rider build 262 (2026.2) and later.

## Launch patching

`run/InspectorPatchCommandLineExtension` implements Rider's `rider.patchCommandLine` extension point.

- Run: Rider passes the app's own command line. The plugin adds the environment variables to it.
- Debug: Rider passes the command line of its debugger worker, which starts the app and passes its environment on. The plugin adds the variables there, and the agent ignores the worker process itself.
- Nothing is added when "Inject into Run and Debug" is off for the solution, when the agent file is missing from the plugin folder, or when its path contains the path list separator (it would split into two hooks). A path with spaces is fine.
- An existing `DOTNET_STARTUP_HOOKS` value is kept, and the agent is appended after it. If the agent is already in the list it isn't added twice.
- The agent path comes from the plugin descriptor (`PluginAware`), so it works from the sandbox, a zip install, or a moved plugins folder.

Only the suspending overloads of the extension are overridden. The deprecated ones would fail plugin verification. The build compiles with `-jvm-default=no-compatibility` for the same reason.

## Socket server

`server/InspectorService` is a project service. One per open solution. It owns the socket server, the token and the captured data.

- The server starts on the first patched launch, at `/tmp/efpi-<8 hex>.sock` (Windows: `%TEMP%\efpi-<8 hex>.sock`). The IDE's own folders are too deep: macOS limits socket paths to about 104 bytes.
- The socket file is set to owner read and write only. The token is 32 random bytes, compared in constant time.
- A connection must start with a `hello` carrying the token. Otherwise it is closed without a reply and logged as a warning in the IDE log.
- Each accepted connection is one run, served on its own daemon thread. The socket file is deleted when the solution closes.

## Status line

- After a launch: `Launched <exe>. Waiting for the agent.` A connection that sends nothing within 10 seconds is closed.
- On `hello`: `Connected: <process> (pid ..., <runtime>).`
- On disconnect: `<process> (pid ...) exited.`
- If no agent connects within five seconds of the last launch, it says so and names the likely reasons: EF Core older than 8, .NET 5 or older, or a trimmed app with startup hooks disabled.

## Store

`model/CaptureStore` keeps runs and their commands in memory only, with a cap of 50,000 commands per run (the oldest go first). Nothing is written to disk. Closing the solution or clicking Clear discards everything.

## Tool window

"EF Plan Inspector", docked at the bottom.

- Toolbar: the injection toggle, the run selector ("Latest run" follows new runs), a filter on SQL text and source, Clear, and Settings.
- Status line, then a run summary: statements and commands, events the agent dropped, statements removed by the limit, and the reason if the agent turned itself off.
- Left: one row per exact SQL text in the selected run: SQL, count, total, maximum and last duration, rows of the last execution, source file and line, and flags. `N+1?` means the statement ran at least the threshold number of times within the window; `error` means at least one execution failed.
- Right, Query tab: an execution picker (newest first), the SQL, duration, rows read, records affected, execute method, EF command source, server and database, where the call site came from, the error if any, the parameters (values show as `(hidden)` unless revealed), and the C# call stack. Double-click a frame or press Enter to open the file at that line. Frames marked "approximate line" point at the method's first statement.

Plan tab: the plan from the background snapshot, drawn with html-query-plan in JCEF. A picker lists every plan found, with its label and statement; a line under it says what the label means. Notes explain gaps, such as OPTION (RECOMPILE) or LAST_QUERY_PLAN_STATS being off. Refresh reads the plans again (only while the app runs). Open XML shows the plan in an in-memory editor tab. Save .sqlplan warns that plans can contain parameter values before it asks where to save. Without JCEF the plan shows as XML text. The page loads nothing from outside, can't navigate or open windows, and follows the IDE's light or dark theme.

Compare tab: Compile for the latest values asks the agent for a fresh compile with the latest captured values and shows it beside the plan the app used, with the values each was compiled for and whether their QueryPlanHash, the plan shape, is the same. Only while the app runs.

Findings tab: rules over the plan XML, parsed in Kotlin with DTDs refused. It picks the plan with the most evidence (replay, then last actual, cached, Query Store, fresh compile); a picker chooses another. Rules: compiled value against runtime value (with row estimate against actual when both exist); every plan warning, including spills, plan-affecting converts, missing join predicates and columns without statistics; missing index suggestions, marked as not a recommendation; a memory grant of at least 1 MB with at most a quarter used; operators whose rows are off from the estimate by 10x or more; optimizer timeouts; and OPTION (RECOMPILE) or a missing cache row, explaining why stats are absent. Each finding lists the values that prove it.

History tab: Query Store plans for the statement's query hash, with forced status, executions and averages, runtime stats by interval, Query Store hints and Parameter Sensitive Plan variants. Read automatically the first time you open it while the app runs.

Tables tab: for each table in the plan, its row count, indexes (type, key and included columns, uniqueness, seeks, scans, lookups, updates) and statistics (last updated, rows, rows sampled, modifications since the update). Read automatically like History.

Replay: the Plan tab's Replay for actual plan button asks for confirmation, then has the agent run the query again for an actual plan, which joins the plan list as `ActualReplay`. It is disabled for anything but LINQ queries and after the app exits, and the agent refuses anything that might write.

Stats tab: for each plan cache row, executions, elapsed and CPU times, reads, writes and rows, compile and last execution times, plan generation, and the set options decoded from `set_options`. For a Query Store plan it shows Query Store averages. Below are the login's permissions and, when LAST_QUERY_PLAN_STATS is off, a button that turns it on after a confirmation that explains the cost.

Every tab has an empty state (no selection), a loading state (waiting for the agent), an error state (permission or SQL errors in plain words) and an unsupported state (not SQL Server, or a host that isn't allowed).

## Settings

| Setting | Scope | Default | Where |
|---|---|---|---|
| Inject into Run and Debug | Solution | On | Tool window toggle |
| Reveal parameter values | IDE | Off | Settings > Tools > EF Plan Inspector |
| Allowed hosts | IDE | Empty | Settings > Tools > EF Plan Inspector |
| N+1 threshold and window | IDE | 10 in 1000 ms | Settings > Tools > EF Plan Inspector |
| Maximum statements per run | IDE | 500 | Settings > Tools > EF Plan Inspector |

Privacy and host settings apply to the next launch. Limits apply to the next run. The store also keeps at most 200 executions per statement and 20 runs; a connected run is never dropped.
