-- Records the calls made to the current database, in memory only. QueryLens's own are left out.
IF EXISTS (SELECT 1 FROM sys.server_event_sessions WHERE name = @Name)
BEGIN
    DECLARE @drop nvarchar(max) = N'DROP EVENT SESSION ' + QUOTENAME(@Name) + N' ON SERVER;';
    EXEC (@drop);
END;

DECLARE @filter nvarchar(max) = N'WHERE sqlserver.database_name = N''' + REPLACE(DB_NAME(), N'''', N'''''')
    + N''' AND sqlserver.client_app_name <> N''QueryLens''';
DECLARE @create nvarchar(max) = N'CREATE EVENT SESSION ' + QUOTENAME(@Name) + N' ON SERVER
ADD EVENT sqlserver.rpc_completed (ACTION (sqlserver.session_id, package0.event_sequence) ' + @filter + N'),
ADD EVENT sqlserver.sql_batch_completed (ACTION (sqlserver.session_id, package0.event_sequence) ' + @filter + N')
ADD TARGET package0.ring_buffer (SET max_memory = 8192, max_events_limit = 1000)
WITH (MAX_DISPATCH_LATENCY = 1 SECONDS, STARTUP_STATE = OFF);';
EXEC (@create);

DECLARE @start nvarchar(max) = N'ALTER EVENT SESSION ' + QUOTENAME(@Name) + N' ON SERVER STATE = START;';
EXEC (@start);
