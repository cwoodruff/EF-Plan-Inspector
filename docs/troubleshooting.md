# Troubleshooting

## The status line says no agent connected

The agent says hello as soon as it loads, before any EF code runs. No hello means it never loaded or couldn't connect.

- **"Inject into Run and Debug" is off.** Turn it on in the tool window.
- **The app is trimmed.** Trimmed apps disable startup hooks by default. For a local debug build, set `<StartupHookSupport>true</StartupHookSupport>` in the project, or don't trim debug builds.
- **The app targets .NET 5 or older, or .NET Framework.** The agent needs .NET 6 or later.
- **It isn't a .NET launch Rider patches.** Only .NET run configurations started with Run or Debug get the agent. Other launch paths (external tools, compound configurations that start scripts, Docker) do not. Rider's unit test runner may not go through this path either; see [manual-test.md](manual-test.md).
- **The plugin couldn't find its agent.** Check the IDE log (Help > Show Log) for `EF Plan Inspector agent not found`. Reinstall the plugin from a zip built with `./gradlew buildPlugin`.
- **The agent path contains the path separator** (`:` on macOS and Linux, `;` on Windows). The log says so. Move the plugins folder.

## The app connects but no commands appear

- The app uses EF Core 7 or older. Capture needs EF Core 8 or later.
- The queries don't go through EF Core (Dapper, raw ADO.NET).
- The app runs in a container or on a remote host. Only local processes can reach the socket.

## Some commands are missing

If the app produced events faster than they could be sent, the agent dropped the oldest ones and reported the count. The queue holds 10,000 events.

## Parameter values show as masked

That is the default. See [privacy.md](privacy.md).

## QueryLab fails on net8.0 with "You must install or update .NET"

QueryLab is a web project, so net8.0 needs the ASP.NET Core 8 runtime as well as the .NET 8 runtime. Install it, or run with `-f net10.0`.

## NuGet restore fails with NU1301

A TLS-intercepting proxy is in the way. See [building.md](building.md#sandboxed-shells).

## Where the logs are

- Plugin: the IDE log, filtered on `EF Plan Inspector`.
- Agent: none. It writes nothing to the console, files or logs, by design. A disabled agent is silent.
