# Agent

Source: `agent/src/EfPlanInspector.Agent/`. Output: `EfPlanInspector.Agent.dll`, shipped in the plugin's `agent/` folder.

## Loading

- Loaded by the .NET runtime through `DOTNET_STARTUP_HOOKS`. The entry point is `internal class StartupHook` in the global namespace with `public static void Initialize()`.
- Targets net6.0. A hook must target the same or an older runtime than the app, and a hook that fails to load ends the app's process, so the lowest practical target protects older apps.
- References only the shared framework. A hook can't bring its own dependencies, so EF Core payloads and SqlClient types are read through cached reflection. ADO.NET base types such as `DbCommand` and `DbParameter` are part of the shared framework and are used directly.
- Capture needs EF Core 8 or later at runtime. With an older EF the agent loads, connects and captures nothing.
- Trimmed apps disable startup hooks by default (`System.StartupHookProvider.IsSupported`), so the agent never loads there.

## Startup

`Initialize` does the following, inside a catch-all:

1. If the process is Rider's debugger worker (`JetBrains.Debugger.Worker`), stop and change nothing. Rider adds the hook to the worker's environment so the app it starts inherits it; the worker itself is a .NET process and must be left alone.
2. Read the configuration from the environment. If the socket or token is missing, stay disabled.
3. Remove only the agent's own entry from `DOTNET_STARTUP_HOOKS` for child processes. Other hooks, such as the one `dotnet watch` adds, stay.
4. Subscribe to EF Core's DiagnosticListener and start the background thread that connects to the plugin.

## Configuration

Set by the plugin. You only set these yourself when running the agent outside Rider.

| Variable | Meaning |
|---|---|
| `DOTNET_STARTUP_HOOKS` | Path to `EfPlanInspector.Agent.dll`, added to any existing list with the platform path separator (`:` or `;`). |
| `EFINSPECTOR_SOCKET` | Unix socket path the plugin listens on. Required. |
| `EFINSPECTOR_TOKEN` | Secret the agent sends in `hello`. Required. |
| `EFINSPECTOR_PROJECT_ROOT` | Solution folder. Frames under it count as user code. |
| `EFINSPECTOR_REVEAL_PARAMS` | `1` or `true` sends real parameter values. Default off. |
| `EFINSPECTOR_ALLOWED_HOSTS` | Comma or semicolon separated SQL Server hosts that plan features may contact besides the local machine. Read now, used from milestone 2. |

## Capture

The agent subscribes to the `Microsoft.EntityFrameworkCore` listener and enables only these events:

| Event | Used for |
|---|---|
| `Database.Connection.ConnectionOpening` | Fallback call site for the connection |
| `Database.Command.CommandExecuting` | Parameters, call site |
| `Database.Command.CommandExecuted` | Final SQL text, duration, records affected; sends the command |
| `Database.Command.CommandError` | Same as executed, plus the error |
| `Database.Command.DataReaderDisposing` | Row count from EF's `ReadCount`; sent as a separate `rows` message |

Events are correlated by EF's `CommandId`. The SQL text is read again when the command finishes, because interceptors run after `CommandExecuting` and may change it (for example to add `OPTION (RECOMPILE)`). Commands are grouped by `sqlHash`, the first 16 hex digits of SHA-256 over the exact text.

Duration is EF's execution time. It doesn't include reading the results.

## Call sites

- User frames are frames whose source file sits under `EFINSPECTOR_PROJECT_ROOT`, outside any `obj/` or `bin/` folder. All of them are sent, innermost first, so a generic repository doesn't hide the real caller.
- Compiler-generated names are cleaned: `<GetAll>d__0.MoveNext` becomes `GetAll`, lambdas take the name of their enclosing method, and local functions become `Outer.Local`.
- The call site comes from `CommandExecuting`. If that stack has no user frame (async paths on a cold connection pool), the agent uses the most recent `ConnectionOpening` frames for the same connection. `callSiteSource` in each message records which one was used.
- Cost: each capture walks the stack without file information and looks frames up in a cache keyed by method and IL offset. File and line are resolved only when a frame is new.

## Queue and sending

- Commands are queued on the app's thread and serialized on a background thread.
- The queue holds 10,000 items. When full it drops the oldest and counts the drop; the running total is sent as a `dropped` message.
- Nothing is sent until the plugin accepts the token. The handshake waits up to five seconds.
- At process exit the agent waits up to two seconds for the queue to drain.

## Plan worker

All SQL Server work happens in the agent, inside the app, so the plugin never needs credentials.

- One background worker per server and database runs one job at a time. Every command has a 15 second timeout.
- Connections are clones of the app's own connection (`((ICloneable)connection).Clone()`), which keep the credentials after SqlClient strips the password from `ConnectionString`. Only `Microsoft.Data.SqlClient.SqlConnection` is supported; other providers still capture but report plans as unsupported.
- Plan work runs only when the data source is `localhost`, `127.0.0.1`, `::1`, `(local)`, `.`, `(localdb)` or a host in `EFINSPECTOR_ALLOWED_HOSTS`. Protocol prefixes, ports and instance names are ignored when comparing.
- Each new statement gets one background snapshot, so short runs such as tests still get plans. At exit the agent waits up to two seconds for snapshot jobs before flushing the queue.
- T-SQL lives in embedded `Sql/*.sql` resources with parameters. The only text the agent assembles is the fresh-compile procedure, whose body is the app's own command text.

Lookup order, each result labeled with what it is:

1. Command with parameters: the plan cache by text. The cached text starts with the parameter declaration, so the match is on its end. Parameter Sensitive Plan variants are then added by query hash.
2. Command without parameters: compile it under SHOWPLAN_XML for the query hash, then the plan cache by hash, because SQL Server may have parameterized the text itself.
3. For each cache row: stats, the statement's plan (`CachedPlan`), and the last actual plan (`LastActualPlan`) when LAST_QUERY_PLAN_STATS is on.
4. No cache row: Query Store by query hash (`QueryStorePlan`), with the hash from a fresh compile when needed.
5. Still nothing: the fresh compile itself (`FreshCompile`), which is not what ran.

Fresh compile: the command becomes `CREATE PROCEDURE #efpi_<guid> @p type, ... AS <sql>`, called under SET SHOWPLAN_XML ON as an RPC with typed parameters, or, if that returns no plan, as `EXEC` with literal values. Showplan must be confirmed on (a probe returns a plan document instead of a value) before the call; otherwise nothing runs. Showplan is turned off and the procedure dropped in `finally`. If that cleanup fails, the agent clears the connection pool, so no app query can get a session left in showplan mode.

User requests, answered only while the app runs:

- `compare`: the plan the app used plus a fresh compile for the latest runtime values.
- `history`: Query Store plans over time for the query hash, with forcing, hints and PSP variants.
- `tables`: for each user table in the plan's current database, indexes with usage counts, statistics with age and modification counters, and the row count.
- `replay`: the command runs again with its latest values under SET STATISTICS XML ON. The read-only classifier must agree first: the command's EF source is a LINQ query, the text is a single statement starting with SELECT or WITH, and it has no INTO, INSERT, UPDATE, DELETE, MERGE, EXEC or DDL keyword outside strings, quoted identifiers and comments. Anything unclear, such as an unterminated string, is refused. Data result sets are skipped with NextResult and never read.

Permissions are read first. Missing VIEW SERVER PERFORMANCE STATE or VIEW SERVER STATE, VIEW DATABASE STATE or SHOWPLAN each produce a sentence saying what is missing and what it costs. LAST_QUERY_PLAN_STATS is only turned on when the user confirms it in the plugin.

## Failure

Any exception inside the agent disables it: it unsubscribes from EF, empties the queue and closes the socket. A missing socket, a file that isn't a socket, a wrong token, or the plugin closing the connection all end the same way, silently.

## Not captured

Dapper, raw ADO.NET commands and anything else that doesn't go through EF Core's relational command pipeline.
