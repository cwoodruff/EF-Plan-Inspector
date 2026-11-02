# Architecture

EF Plan Inspector has two parts, kept deliberately simple.

```text
 Rider (JVM)                                   Your app (.NET)
 +-------------------------------+             +--------------------------------+
 | InspectorPatchCommandLine-    |  env vars   | StartupHook.Initialize         |
 |   Extension (Run, Debug) -----+-----------> |   InspectorAgent               |
 |                               |             |     EfCapture (DiagnosticList.)|
 | InspectorService              |             |     CallSiteResolver           |
 |   AgentSocketServer  <--------+-------------+--   EventQueue -> sender thread |
 |   CaptureStore                |  Unix socket|                                |
 |   Tool window                 |  NDJSON     |                                |
 +-------------------------------+             +--------------------------------+
```

## Agent

A .NET assembly loaded into the user's app by `DOTNET_STARTUP_HOOKS`. It captures EF Core commands and, in later milestones, does all SQL Server work for plans. It targets net6.0 and uses only the shared framework, so it loads into any app on .NET 6 or later. Details: [agent.md](agent.md).

## Plugin

A frontend-only Rider plugin in Kotlin. It adds the agent to launches, receives events and shows them. It has no ReSharper backend, no RD protocol model, no JDBC, no SQL and no credentials. Details: [plugin.md](plugin.md).

## How they talk

The plugin listens on a Unix domain socket at `/tmp/efpi-<8 hex>.sock` (on Windows, in `%TEMP%`). The agent connects and both sides exchange newline-delimited JSON. The agent must present a random token from its environment before anything it sends is accepted. Details: [protocol.md](protocol.md).

There is no separate service. The socket lives as long as the solution is open.

## Lifecycle of one launch

1. You click Run or Debug. Rider calls the patch extension.
2. The extension starts the socket server if needed and adds environment variables to the launch: the hook path appended to `DOTNET_STARTUP_HOOKS`, the socket path, the token, the solution folder, and the privacy settings.
3. The runtime calls `StartupHook.Initialize` before the app's `Main`. The agent removes itself from `DOTNET_STARTUP_HOOKS` so child processes don't inherit it, subscribes to EF Core's DiagnosticListener, and starts a background thread.
4. The background thread connects, sends `hello`, and waits for `welcome`. Events captured meanwhile wait in the queue.
5. Each finished command is queued on the app's thread and sent by the background thread.
6. On exit, the agent gives the queue up to two seconds to drain, so short runs such as tests still report.

## Failure containment

The app always wins.

- Every agent entry point catches all exceptions. Any failure disables the agent: it unsubscribes, drops its queue and closes the socket. The app keeps running.
- The app's threads never wait on the agent. The queue is bounded and drops the oldest events when full, counting what it drops.
- If the plugin closes the socket, the agent disables itself.
- If the patch extension fails, Rider launches the app unpatched and the failure goes to the IDE log.
