# Getting started

## 1. Build and install

```sh
cd plugin
./gradlew buildPlugin
```

In Rider, open Settings > Plugins, click the gear icon, choose Install Plugin from Disk, and pick `plugin/build/distributions/ef-plan-inspector-<version>.zip`. Restart Rider when asked. The plugin declares an extension Rider can't load without a restart.

To try it without touching your main Rider, run `./gradlew runIde` instead. That opens a separate sandbox Rider with the plugin installed.

## 2. Open the tool window

Open your solution, then View > Tool Windows > EF Plan Inspector. It has:

- "Inject into Run and Debug": on by default. Saved per solution in the solution's `.idea` folder (`efPlanInspector.xml`).
- Clear: empties the list.
- A run selector, a filter, and a Settings button.
- A status line.
- The statements of the selected run on the left, and detail tabs on the right.

## 3. Run your app

Start any .NET project with Run or Debug. When the agent loads, the status line shows `Connected: <process> (pid ..., .NET ...)`. Each EF Core command appears in the list when it finishes. When the app exits, the status line says so.

Each process that loads the agent is one run. Runs stay in memory until you clear them or close the solution.

## 4. If nothing appears

The status line warns you when no agent connects within five seconds of a launch. See [troubleshooting.md](troubleshooting.md).

## Reading the results

Each row on the left is one exact SQL text. Select it to see its executions in the Query tab on the right. Double-click a frame in the C# call stack to jump to the line. Rows flagged `N+1?` ran many times in a short window, which usually means a query inside a loop.

The Plan tab shows the plan SQL Server used, labeled with where it came from. Findings lists what that plan shows, each with the values that prove it; Compare puts it beside a fresh compile for the latest parameter values, which is how parameter sniffing shows up. Stats, History and Tables add plan cache numbers, Query Store history, and indexes and statistics. See [plugin.md](plugin.md) for each tab.

Settings > Tools > EF Plan Inspector has the privacy setting, allowed hosts, the N+1 threshold and the statement limit. See [plugin.md](plugin.md).
