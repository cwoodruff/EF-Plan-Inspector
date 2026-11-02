-- What the current login may see. Each column is 1 or 0; VIEW SERVER PERFORMANCE STATE exists from SQL Server 2022.
SELECT
    CAST(ISNULL(HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER PERFORMANCE STATE'), 0) AS bit) AS view_server_performance_state,
    CAST(ISNULL(HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE'), 0) AS bit) AS view_server_state,
    CAST(ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DATABASE STATE'), 0) AS bit) AS view_database_state,
    CAST(ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'SHOWPLAN'), 0) AS bit) AS showplan,
    CAST(ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'ALTER ANY DATABASE SCOPED CONFIGURATION'), 0) AS bit) AS alter_scoped_configuration,
    CAST(ISNULL((SELECT TRY_CAST(value AS int) FROM sys.database_scoped_configurations WHERE name = N'LAST_QUERY_PLAN_STATS'), 0) AS bit) AS last_query_plan_stats,
    CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)) AS product_version,
    DB_NAME() AS database_name;
