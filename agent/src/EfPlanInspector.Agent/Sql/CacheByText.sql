-- Cached plans whose batch text ends with the command text. The cached text starts with the parameter
-- declaration, such as (@cat nvarchar(20))SELECT ..., so the match is on the end of the text.
-- @text nvarchar(max): the exact command text.
SELECT
    qs.query_hash,
    qs.query_plan_hash,
    qs.plan_handle,
    qs.statement_start_offset,
    qs.statement_end_offset,
    qs.execution_count,
    qs.total_worker_time,
    qs.total_elapsed_time,
    qs.total_logical_reads,
    qs.total_logical_writes,
    qs.total_physical_reads,
    qs.total_rows,
    qs.last_worker_time,
    qs.last_elapsed_time,
    qs.last_logical_reads,
    qs.last_rows,
    qs.min_elapsed_time,
    qs.max_elapsed_time,
    qs.creation_time,
    qs.last_execution_time,
    qs.plan_generation_num,
    TRY_CAST(so.value AS int) AS set_options,
    tqp.query_plan,
    SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
        (CASE qs.statement_end_offset WHEN -1 THEN DATALENGTH(st.text) ELSE qs.statement_end_offset END
         - qs.statement_start_offset) / 2 + 1) AS statement_text,
    st.text AS batch_text
FROM sys.dm_exec_query_stats AS qs
CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
OUTER APPLY sys.dm_exec_text_query_plan(qs.plan_handle, qs.statement_start_offset, qs.statement_end_offset) AS tqp
OUTER APPLY (SELECT pa.value FROM sys.dm_exec_plan_attributes(qs.plan_handle) AS pa WHERE pa.attribute = N'set_options') AS so
OUTER APPLY (SELECT pa.value FROM sys.dm_exec_plan_attributes(qs.plan_handle) AS pa WHERE pa.attribute = N'dbid') AS db
WHERE RIGHT(st.text, LEN(@text)) = @text
  AND TRY_CAST(db.value AS int) = DB_ID()
ORDER BY qs.last_execution_time DESC, qs.statement_start_offset;
