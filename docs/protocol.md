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
| `rows` | EF disposed the data reader | `commandId`, `rows` (EF's ReadCount) |
| `dropped` | The queue dropped events | `count`, the running total |

`command` fields:

- `commandId`, `connectionId`: EF's ids. `rows` refers to `commandId`.
- `sqlHash`: first 16 hex digits of SHA-256 over the exact UTF-8 command text. The group key.
- `sql`: the exact text sent. Lone UTF-16 surrogates become U+FFFD.
- `commandType`, `executeMethod`, `isAsync`, `source` (EF's CommandSource, for example `LinqQuery` or `SaveChanges`).
- `provider`: the connection's type name. `dataSource`, `database`.
- `startedAt` (UTC, ISO 8601), `durationMs` (execution only, not reading), `recordsAffected` (for non-query commands, else null).
- `logParameterValues`: EF's setting. `valuesRevealed`: whether `value` fields are present.
- `parameters`: `name`, `dbType`, `providerType`, `size`, `precision`, `scale`, `direction`, `isNull`, and either `value` (string or null) or `masked: true`.
- `frames`: user frames, innermost first: `method`, `file`, `line`, `column`.
- `callSiteSource`: `CommandExecuting`, `ConnectionOpening` or `None`.
- `error`: null, or `type`, `message`, `number` (SQL Server error number when known).

## Plugin to agent

| type | When | Fields |
|---|---|---|
| `welcome` | Reply to a valid `hello` | `protocol` |
