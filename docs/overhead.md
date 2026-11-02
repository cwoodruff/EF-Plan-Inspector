# Agent overhead

## Result

The agent adds about 0.07 to 0.12 ms per query in a tight loop of one simple query. The limit is 5 ms per query.

| Runtime | Path | Without agent | With agent | Added per query |
|---|---|---|---|---|
| net8.0 (EF Core 8.0.33) | sync | 0.3915 ms | 0.4766 ms | 0.0851 ms |
| net8.0 (EF Core 8.0.33) | async | 0.3562 ms | 0.4688 ms | 0.1126 ms |
| net10.0 (EF Core 10.0.14) | sync | 0.3783 ms | 0.4486 ms | 0.0703 ms |
| net10.0 (EF Core 10.0.14) | async | 0.3564 ms | 0.4745 ms | 0.1181 ms |

Measured 2026-11-02.

## How it was measured

- `QueryLab bench 5000`: one `DbContext`, 200 warm-up queries, then 5,000 synchronous and 5,000 asynchronous runs of `Items.Where(x => x.Id == id).Select(x => x.Name).First()` with changing ids. Same SQL text every time, so one plan and one statement group.
- With the agent, a test socket server stands in for the plugin, accepts the token and reads every message. The test also checks that every query was captured.
- Runs alternate without and with the agent, three of each per runtime, and the table shows the best of each. Run it again with `dotnet test --project tests/EfPlanInspector.IntegrationTests --filter-class "*OverheadTests"`; it appends its lines to `efpi-overhead.txt` in the temp folder and fails above 5 ms.

Machine: Apple M5 Pro, 18 cores, 24 GB, macOS 27.2. SQL Server 2025 (17.0.4075.5) in Docker on the same machine. .NET runtimes 8.0.30 and 10.0.13.

## What the time pays for

- A stack walk without file information on `CommandExecuting`, looked up in a cache keyed by method and IL offset. File and line are resolved only for new frames, so after warm-up no PDB is read.
- Reading parameters through ADO.NET and EF payload properties through cached reflection.
- One SHA-256 over the SQL text, and one item added to a bounded queue. JSON is written on the agent's sender thread, not on the app's thread.

The first query in a process costs more: the first stack walk with file information loads PDBs (around 10 ms in the spike). Plan work runs on its own background thread and connection, once per new statement, and is not in these numbers.

These numbers are for a fast local server, where the query itself takes about 0.4 ms. On a real network the per-query cost of the agent stays the same, so its share gets smaller.
