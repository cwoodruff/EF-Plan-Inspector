# Plan

## What I checked

- Machine: .NET SDK 10.0.402 (plus an 11 RC, pinned away by global.json), runtimes 8.0.30 and 10.0.13, Git 2.56, Docker 29.9 with SQL Server 2025 on localhost:1433.
- No JDK on PATH. The Gradle wrapper (from rider-plugin-template, via gradle-jvm-wrapper) downloads JDK 25 to ~/.local/share/gradle-jvm, so a clean clone builds without one.
- The ASP.NET Core 8 runtime is missing, so QueryLab's net8.0 build cannot start here until it is installed.
- Latest stable Rider SDK: 2026.2.4 (build 262.11879). Gradle 9.8.2, IntelliJ Platform Gradle plugin 2.19.0, Kotlin 2.4.21.
- `PatchCommandLineExtension` in the 2026.2.4 SDK matches the signatures in the prompt.

## Differences from the prompt

1. `@JvmDefaultWithoutCompatibility` is replaced by the compiler flag `-jvm-default=no-compatibility` for the whole plugin. The tool window factory hit the same deprecated-bridge problem, and Kotlin does not allow the annotation together with the flag.
2. The agent path comes from the plugin descriptor through `PluginAware.setPluginDescriptor` on the patch extension. `PluginManagerCore.getPlugin` is internal API and fails the verifier.
3. Debug: `workerRunInfo.commandLine` is Rider's debugger worker, a framework-dependent net8.0 app, so the hook would load into it. The plugin still patches that command line (the app inherits the environment), and the agent does nothing at all inside `JetBrains.Debugger.Worker`. `patchDebuggeeCommandLine`, which patches the app directly, is `@ApiStatus.Internal`.
4. The agent reads the SQL text again at CommandExecuted. Interceptors run after CommandExecuting and can change it, for example to add `OPTION (RECOMPILE)`.
5. xunit.v3 runs on Microsoft.Testing.Platform, so global.json opts in and the command is `dotnet test --project <path>`.

## Approach

- Agent (net6.0, shared framework only): DiagnosticListener subscription, cached reflection over EF payloads, ADO.NET base types used directly. Bounded drop-oldest queue, one sender thread, Unix socket client. The handshake must succeed before anything leaves the queue.
- Plugin (Kotlin, frontend only): Unix socket server per solution in `/tmp/efpi-<8 hex>.sock`, owner-only permissions, token check, in-memory store, tool window.
- Protocol: newline-delimited JSON, documented in docs/protocol.md, with shared fixtures in docs/protocol-fixtures/ checked by both test suites.
- QueryLab: one class per concern, every query on one line ending in a `// @line:<name>` marker that the integration tests read to know the expected call site.
- Milestones run in order. Integration tests need EFINSPECTOR_TEST_SQL and fail the gate when skipped.
