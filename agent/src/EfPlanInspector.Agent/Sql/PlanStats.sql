-- The last actual plan for a cached batch. Needs LAST_QUERY_PLAN_STATS on in the database.
-- It has actual row counts but no ParameterRuntimeValue; runtime values come from the captured parameters.
-- @handle varbinary(64)
SELECT ps.query_plan
FROM sys.dm_exec_query_plan_stats(@handle) AS ps;
