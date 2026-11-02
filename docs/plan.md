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
6. Row counts: EF's `ReadCount` counts the final `Read` that finds no row (rows + 1 on EF 8 and EF 10, proven by `Row_count_matches_rows_returned`), and the reader is already closed at `DataReaderDisposing`. The agent sends `rows = readCount - 1` and the raw `readCount`.
7. .NET 8 reports IL offset 0 for async frames in generic types, so `StackFrame` has no file or line. The agent reads the portable PDB for the file and uses the method's first statement as the line, marked `approximate`. .NET 10 reports the real line.
8. Compiled expression trees (dynamic methods) on the stack throw on `MetadataToken`. The first version disabled the agent inside explicit transactions because of this. They are now skipped.
9. QueryLab's web mode (`serve`) is net10.0 only, so the net8.0 build runs on the .NET 8 runtime without ASP.NET Core 8, which this machine doesn't have. The concurrency and socket-loss tests run on net10.0.
10. The agent reports internal failures to the plugin with a `disabled` message before turning itself off, so a silent stop shows up in the tool window.
11. On this server (SQL Server 2025 17.0.4075.5) the wrapper's RPC call with CommandType.StoredProcedure returns the full plan, so the literal EXEC is only the fallback. All the spike's plan facts held.
12. The `compare` request (fresh compile for the latest runtime value) is built in milestone 2 because the sniffing and hash tests need it. The Compare tab comes in milestone 3.
13. Without the SHOWPLAN permission, SET SHOWPLAN_XML ON and the `SELECT 1` probe both succeed; the denial comes when the procedure is compiled, still under showplan. To prove that a failed SET stops the EXEC, the agent has an internal test seam that undoes the SET right after it runs.
14. No Parameter Sensitive Plan variants appeared for the QueryLab queries, so the variants test uses two cache rows created by different SET options. The resolver also looks up PSP variants by hash, because their cached text gets an extra PLAN PER VALUE option.
15. The low-privilege tests create a login on the test server (`efpi_lowpriv_<8 hex>`) with a user in EfInspectorTest only, and drop it afterwards. That is a server-level object, outside EfInspectorTest.
16. The plugin depends on the bundled `com.intellij.modules.jcef` plugin, which holds JCEF in Rider 2026.2. Rider's JCEF is Chromium 144; html-query-plan rendered a SQL Server 2025 plan in headless Chrome 156 here.
17. Findings uses actual plans when it can (replay, then last actual plan), because the compiled-versus-runtime and estimate rules need runtime data. When values are masked the plugin doesn't know them, so the compiled-versus-runtime rule only uses runtime values inside an actual plan, and the tab says so.
18. Memory grant rule: granted at least 1024 KB and at most a quarter of it used. Estimate rule: estimated rows (per execution times actual executions) against actual rows, off by 10x or more, ignoring operators where both are under 10 rows. Compute Scalar roots often have no runtime counters, so the compiled-versus-runtime finding reports the first operator down the tree that has them.
19. SQL Server refuses Query Store hints on a query that has a forced plan, so the history test checks forcing and hints one after the other.
20. The optimizer timeout fixture is html-query-plan's issue1 plan with StatementOptmEarlyAbortReason changed to TimeOut, because no test plan or QueryLab query times out.

## Approach

- Agent (net6.0, shared framework only): DiagnosticListener subscription, cached reflection over EF payloads, ADO.NET base types used directly. Bounded drop-oldest queue, one sender thread, Unix socket client. The handshake must succeed before anything leaves the queue.
- Plugin (Kotlin, frontend only): Unix socket server per solution in `/tmp/efpi-<8 hex>.sock`, owner-only permissions, token check, in-memory store, tool window.
- Protocol: newline-delimited JSON, documented in docs/protocol.md, with shared fixtures in docs/protocol-fixtures/ checked by both test suites.
- QueryLab: one class per concern, every query on one line ending in a `// @line:<name>` marker that the integration tests read to know the expected call site.
- Milestones run in order. Integration tests need EFINSPECTOR_TEST_SQL and fail the gate when skipped.
