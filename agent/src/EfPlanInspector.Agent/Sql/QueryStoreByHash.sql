-- Query Store plans for a query hash, newest first. Query Store keeps OPTION (RECOMPILE) plans, which the
-- plan cache does not, and links Parameter Sensitive Plan variants through sys.query_store_query_variant.
-- @hash binary(8)
SELECT
    q.query_id,
    p.plan_id,
    q.query_hash,
    p.query_plan_hash,
    p.query_plan,
    p.is_forced_plan,
    p.force_failure_count,
    p.last_force_failure_reason_desc,
    p.plan_type_desc,
    p.initial_compile_start_time,
    p.last_execution_time,
    p.count_compiles,
    qt.query_sql_text,
    CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.query_store_query_variant AS v WHERE v.query_variant_query_id = q.query_id)
              THEN 1 ELSE 0 END AS bit) AS is_variant,
    rs.count_executions,
    rs.avg_duration,
    rs.avg_cpu_time,
    rs.avg_logical_io_reads,
    rs.avg_rowcount
FROM sys.query_store_query AS q
JOIN sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
JOIN sys.query_store_plan AS p ON p.query_id = q.query_id
OUTER APPLY (
    SELECT SUM(r.count_executions) AS count_executions,
           SUM(r.avg_duration * r.count_executions) / NULLIF(SUM(r.count_executions), 0) AS avg_duration,
           SUM(r.avg_cpu_time * r.count_executions) / NULLIF(SUM(r.count_executions), 0) AS avg_cpu_time,
           SUM(r.avg_logical_io_reads * r.count_executions) / NULLIF(SUM(r.count_executions), 0) AS avg_logical_io_reads,
           SUM(r.avg_rowcount * r.count_executions) / NULLIF(SUM(r.count_executions), 0) AS avg_rowcount
    FROM sys.query_store_runtime_stats AS r
    WHERE r.plan_id = p.plan_id) AS rs
WHERE q.query_hash = @hash
ORDER BY p.last_execution_time DESC;
