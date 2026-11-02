# QueryLab

`samples/QueryLab/` is a small EF Core app used by the integration tests and for demos. It targets net8.0 (EF Core 8.0.33) and net10.0 (EF Core 10.0.14), so tests can prove the agent on both.

## Database

The connection string comes from `EFINSPECTOR_TEST_SQL`. Whatever database it names, QueryLab always uses `EfInspectorTest`, so it can't touch another database.

`seed` creates the database if it is missing or out of date:

- `Items`: 300,000 rows. `Category` is `rare` for the first 10 rows and `common` for the rest, with a non-covering index `IX_Items_Category`, so a seek for `rare` needs key lookups and `common` is better served by a scan.
- `Customers` (50 rows), `Orders` (200 rows), `Notes` (empty).
- Statistics updated with FULLSCAN, compatibility level 170, Query Store on with capture mode ALL.

`seed --force` drops and rebuilds `EfInspectorTest`.

## Commands

```sh
dotnet run --project samples/QueryLab -f net10.0 -- list
dotnet run --project samples/QueryLab -f net10.0 -- seed [--force]
dotnet run --project samples/QueryLab -f net10.0 -- run <scenario> [<scenario> ...] [--sensitive]
dotnet run --project samples/QueryLab -f net10.0 -- serve [--urls http://127.0.0.1:5080] [--sensitive]
dotnet run --project samples/QueryLab -f net10.0 -- bench [count]
```

- `--sensitive` turns on `EnableSensitiveDataLogging`, which makes EF report LogParameterValues as true.
- `bench` times a loop of one simple query, sync then async, and prints milliseconds per query. The overhead test uses it.
- `serve` defaults to a random free port on 127.0.0.1 and prints `listening: <url>`.
- Exit code 3 means `EFINSPECTOR_TEST_SQL` is not set; 2 means the arguments were not understood.

Each scenario prints one deterministic line, so output with and without the agent can be compared.

## Scenarios

| Name | What it does |
|---|---|
| `sync-query` | Synchronous query with a parameter |
| `async-query` | Async query after a real `await Task.Delay` |
| `cold-pool-async` | Async query on a fresh connection pool (unique application name, pools cleared) |
| `repository` | Async query through a generic `Repository<T>`; the query line and the outer caller are both user frames |
| `transaction` | Query inside an explicit transaction |
| `execute-update` | `ExecuteUpdate` that increments `Items.Touched` for Id 42 |
| `savechanges-batch` | Four inserts saved in one `SaveChangesAsync` |
| `inlined-constant` | `EF.Constant("rare")`, so the value is in the SQL text |
| `contains` | `ids.Contains(i.Id)` |
| `split-query` | `Include` with `AsSplitQuery`, two commands |
| `n-plus-one` | One orders query per customer, 20 times from the same line |
| `tag-with` | `TagWith("QueryLab tagged query")` |
| `tag-with-call-site` | `TagWithCallSite()` |
| `recompile` | Tagged query that an interceptor turns into `OPTION (RECOMPILE)` |
| `failing-command` | Query on a missing table; the app catches and prints the SqlException |
| `sniffing` | The same parameterized sum for `rare`, then `common` |
| `rows` | Returns exactly 37 rows, for row count checks |
| `no-parameters` | Only constants, no parameters |
| `auto-parameterized` | A trivial constant query SQL Server can parameterize itself |

`serve` also maps `/scenario/{name}` and five endpoints, `/c/a` to `/c/e`, each with its own tag and its own source line, for concurrency tests.

## Line markers

Every line that runs a query is a single line ending in `// @line:<name>`. Integration tests read these markers to know the expected file and line of each call site, so keep each query on one line and keep the markers unique.
