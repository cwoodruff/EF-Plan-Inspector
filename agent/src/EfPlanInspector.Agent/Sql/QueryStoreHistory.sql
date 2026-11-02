-- Query Store history for a query hash, including Parameter Sensitive Plan variants, which share the
-- dispatcher's hash and are linked through sys.query_store_query_variant.
-- @hash binary(8). Five result sets: options, plans, intervals, hints, variants.
DECLARE @queries TABLE (query_id bigint PRIMARY KEY);
INSERT INTO @queries (query_id)
SELECT q.query_id FROM sys.query_store_query AS q WHERE q.query_hash = @hash;
INSERT INTO @queries (query_id)
SELECT DISTINCT v.query_variant_query_id
FROM sys.query_store_query_variant AS v
WHERE v.parent_query_id IN (SELECT query_id FROM @queries)
  AND v.query_variant_query_id NOT IN (SELECT query_id FROM @queries);

SELECT o.actual_state_desc, o.desired_state_desc, o.query_capture_mode_desc, o.readonly_reason
FROM sys.database_query_store_options AS o;

SELECT
    p.plan_id,
    p.query_id,
    p.query_plan_hash,
    p.is_forced_plan,
    p.force_failure_count,
    p.last_force_failure_reason_desc,
    p.plan_forcing_type_desc,
    p.initial_compile_start_time,
    p.last_execution_time,
    p.count_compiles,
    CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.query_store_query_variant AS v WHERE v.query_variant_query_id = p.query_id)
              THEN 1 ELSE 0 END AS bit) AS is_variant,
    rs.count_executions,
    rs.avg_duration,
    rs.avg_cpu_time,
    rs.avg_logical_io_reads,
    rs.avg_rowcount
FROM sys.query_store_plan AS p
OUTER APPLY (
    SELECT SUM(r.count_executions) AS count_executions,
           SUM(r.avg_duration * r.count_executions) / NULLIF(SUM(r.count_executions), 0) AS avg_duration,
           SUM(r.avg_cpu_time * r.count_executions) / NULLIF(SUM(r.count_executions), 0) AS avg_cpu_time,
           SUM(r.avg_logical_io_reads * r.count_executions) / NULLIF(SUM(r.count_executions), 0) AS avg_logical_io_reads,
           SUM(r.avg_rowcount * r.count_executions) / NULLIF(SUM(r.count_executions), 0) AS avg_rowcount
    FROM sys.query_store_runtime_stats AS r
    WHERE r.plan_id = p.plan_id) AS rs
WHERE p.query_id IN (SELECT query_id FROM @queries)
ORDER BY p.last_execution_time DESC;

SELECT
    r.plan_id,
    i.start_time,
    i.end_time,
    SUM(r.count_executions) AS count_executions,
    SUM(r.avg_duration * r.count_executions) / NULLIF(SUM(r.count_executions), 0) AS avg_duration,
    SUM(r.avg_logical_io_reads * r.count_executions) / NULLIF(SUM(r.count_executions), 0) AS avg_logical_io_reads
FROM sys.query_store_runtime_stats AS r
JOIN sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = r.runtime_stats_interval_id
WHERE r.plan_id IN (SELECT p.plan_id FROM sys.query_store_plan AS p WHERE p.query_id IN (SELECT query_id FROM @queries))
GROUP BY r.plan_id, i.start_time, i.end_time
ORDER BY i.start_time, r.plan_id;

SELECT h.query_id, h.query_hint_text, h.query_hint_failure_count, h.last_query_hint_failure_reason_desc, h.source_desc
FROM sys.query_store_query_hints AS h
WHERE h.query_id IN (SELECT query_id FROM @queries);

SELECT v.query_variant_query_id, v.parent_query_id, v.dispatcher_plan_id
FROM sys.query_store_query_variant AS v
WHERE v.parent_query_id IN (SELECT query_id FROM @queries)
   OR v.query_variant_query_id IN (SELECT query_id FROM @queries);
