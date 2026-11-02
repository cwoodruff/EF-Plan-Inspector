# Privacy

## What leaves your app

The agent sends captured data only to the plugin, over a local Unix socket that only your user account can open, after presenting a per-solution random token. Nothing is sent over the network and nothing is written to disk by the agent or the plugin.

For each command the agent sends the SQL text, parameter names and types, timings, row counts, the error type and message if it failed, and the source file, line and method of your code that ran it.

## Parameter values

Values are masked by default. A masked parameter is sent with `"masked": true` and no `value` field.

Real values are sent only when one of these is true:

- EF Core's `LogParameterValues` is true for that command, which means the app called `EnableSensitiveDataLogging()`.
- `EFINSPECTOR_REVEAL_PARAMS=1` is set for the launch (the Reveal parameter values setting, off by default).

The agent can see real values in memory either way, because it reads them from the `DbCommand`. It never writes them to a file or a log. It keeps the latest values per statement in memory for plan work (fresh compiles and replays) against your database.

## Things that can still contain values

- SQL text. EF inlines constants, for example with `EF.Constant(...)` or literal values in a query. Those appear in the text whatever the masking setting.
- Error messages from SQL Server can quote values.
- Query plans contain the values they were compiled for (ParameterCompiledValue), and actual plans their runtime values. The agent sends plan XML to the plugin over the same local socket whatever the masking setting. Plans stay in memory; Open XML uses an in-memory editor tab, and Save .sqlplan warns before writing a file.

## Where data lives

In the IDE's memory, per solution, until you click Clear or close the solution. Each run keeps at most 50,000 commands.
