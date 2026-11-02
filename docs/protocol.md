# Wire protocol

The plugin listens on a Unix domain socket. The agent connects as a client. Both sides send UTF-8 JSON, one object per line, each line ending in `\n`. Every object has a `type` field. Unknown types are ignored, so either side can add messages without breaking the other.

Protocol version: 1.

Sample messages live in `docs/protocol-fixtures/`. The agent's tests write them and check them; the plugin's tests read them. Change both sides and the fixtures together.

## Handshake

1. The agent connects and sends `hello` with the token from `EFINSPECTOR_TOKEN`.
2. The plugin compares the token. On a match it replies `welcome`. Otherwise it closes the connection.
3. The agent sends nothing else until `welcome` arrives. Without it, or if the plugin closes the socket at any time, the agent disables itself and the app keeps running.

## Agent to plugin

| type | When | Fields |
|---|---|---|
| `hello` | First line | `protocol`, `token`, `agentVersion`, `pid`, `processName`, `runtime`, `startedAt` |
| `command` | A command finished or failed | see below |
| `rows` | EF disposed the data reader | `commandId`, `rows`, `readCount` |
| `dropped` | The queue dropped events | `count`, the running total |
| `disabled` | The agent hit an internal failure and turned itself off | `reason`: exception type, message and agent method. Never parameter values. |
| `snapshot` | Background plan lookup finished for a statement, once per statement, after its first `command` | `sqlHash`, `result` |
| `response` | Answer to a `request` | `requestId`, `kind`, `sqlHash`, `result` |

`command` fields:

- `commandId`, `connectionId`: EF's ids. `rows` refers to `commandId`.
- `sqlHash`: first 16 hex digits of SHA-256 over the exact UTF-8 command text. The group key.
- `sql`: the exact text sent. Lone UTF-16 surrogates become U+FFFD.
- `commandType`, `executeMethod`, `isAsync`, `source` (EF's CommandSource, for example `LinqQuery` or `SaveChanges`).
- `provider`: the connection's type name. `dataSource`, `database`.
- `startedAt` (UTC, ISO 8601), `durationMs` (execution only, not reading), `recordsAffected` (for non-query commands, else null).
- `logParameterValues`: EF's setting. `valuesRevealed`: whether `value` fields are present.
- `parameters`: `name`, `dbType`, `providerType`, `size`, `precision`, `scale`, `direction`, `isNull`, and either `value` (string or null) or `masked: true`.
- `frames`: user frames, innermost first: `method`, `file`, `line`, `column`, `approximate`. `approximate` is true when the runtime gave no line for the frame and the line is the method's first statement, read from the PDB. This happens on .NET 8 for async methods in generic types.
- `callSiteSource`: `CommandExecuting`, `ConnectionOpening` or `None`.
- `error`: null, or `type`, `message`, `number` (SQL Server error number when known).

`rows` details: EF's `ReadCount` counts calls to `Read`, including the last one that finds no row, so a reader read to the end has `readCount` = rows + 1. The reader is already closed when EF raises `DataReaderDisposing`, so the agent can't tell whether the app stopped reading early. `rows` is `readCount - 1` (never below 0), which is exact when the app reads to the end, as EF's `ToList`, `First`, `Single` and `Count` do.

`result` (plan work) fields:

- `status`: `ok`, `noPlan`, `unsupported` (not SQL Server through Microsoft.Data.SqlClient, or a parameter type that can't be declared), `notLocal` (host not allowed), `permission`, `refused`, `appExited` (set by the plugin), `error`.
- `message`: why, when `status` is not `ok`. `notes`: explanations that apply even when `ok`, such as why stats are absent.
- `permissions`: null, or `viewServerPerformanceState`, `viewServerState`, `viewDatabaseState`, `showplan`, `alterScopedConfiguration`, `lastQueryPlanStats`, `productVersion`, `database`.
- `history`: null, or Query Store data for `history` requests: `queryHash`, `state`, `desiredState`, `captureMode`, `plans` (plan and query ids, forcing, variant flag, compiles, averages), `intervals` (per plan and interval: executions, average duration and reads), `hints` (Query Store hints) and `variants` (Parameter Sensitive Plan variant links).
- `tables`: null, or for `tables` requests one entry per user table in the plan: `database`, `schema`, `name`, `rowCount`, `error`, `indexes` (key and included columns, uniqueness, usage counts) and `statistics` (last updated, rows, rows sampled, modifications since the update, steps).
- `plans`: each has `label` (`CachedPlan`, `LastActualPlan`, `QueryStorePlan`, `FreshCompile`, `ActualReplay`), `queryHash`, `queryPlanHash`, `statementText`, `xml` (showplan XML; may contain parameter values), `stats` (from sys.dm_exec_query_stats, times in microseconds, `setOptions` from sys.dm_exec_plan_attributes) and `queryStore` (Query Store ids, forcing, and averages), each null when not applicable.

## Plugin to agent

| type | When | Fields |
|---|---|---|
| `welcome` | Reply to a valid `hello` | `protocol` |
| `request` | The user asks for plan work | `requestId` (unique per connection), `kind`, `sqlHash` |

Request kinds:

- `snapshot`: read the plans again.
- `enablePlanStats`: turn on LAST_QUERY_PLAN_STATS in the statement's database, then snapshot. Only after the user confirms.
- `compare`: snapshot plus a fresh compile for the latest runtime values.
- `history`: Query Store history for the statement's query hash.
- `tables`: indexes, statistics and row counts for the tables in the statement's plan.
- `replay`: run the statement again under SET STATISTICS XML ON for an actual plan. Only after the user confirms, and the agent refuses anything but a single read-only SELECT from a LINQ query (`status` `refused`).

The agent answers every request with a `response` of the same `kind`.
