SELECT CAST(t.target_data AS nvarchar(max))
FROM sys.dm_xe_sessions AS s
JOIN sys.dm_xe_session_targets AS t ON t.event_session_address = s.address
WHERE s.name = @Name AND t.target_name = N'ring_buffer';
