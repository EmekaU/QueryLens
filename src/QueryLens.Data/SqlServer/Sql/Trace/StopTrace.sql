IF EXISTS (SELECT 1 FROM sys.server_event_sessions WHERE name = @Name)
BEGIN
    DECLARE @drop nvarchar(max) = N'DROP EVENT SESSION ' + QUOTENAME(@Name) + N' ON SERVER;';
    EXEC (@drop);
END;
