-- The session view counts finished tasks and the task view counts running ones, so both are added.
WITH /*querylens*/ usage AS (
    SELECT session_id,
        user_objects_alloc_page_count - user_objects_dealloc_page_count AS user_pages,
        internal_objects_alloc_page_count - internal_objects_dealloc_page_count AS internal_pages
    FROM tempdb.sys.dm_db_session_space_usage
    UNION ALL
    SELECT session_id,
        user_objects_alloc_page_count - user_objects_dealloc_page_count,
        internal_objects_alloc_page_count - internal_objects_dealloc_page_count
    FROM tempdb.sys.dm_db_task_space_usage
)
SELECT
    CAST(s.session_id AS int) AS SessionId,
    s.login_name AS LoginName,
    s.program_name AS ProgramName,
    SUM(u.user_pages) * 8192 AS UserObjectBytes,
    SUM(u.internal_pages) * 8192 AS InternalObjectBytes
FROM usage AS u
JOIN sys.dm_exec_sessions AS s ON s.session_id = u.session_id
WHERE s.is_user_process = 1 AND s.session_id <> @@SPID
GROUP BY s.session_id, s.login_name, s.program_name
HAVING SUM(u.user_pages + u.internal_pages) > 0
ORDER BY SUM(u.user_pages + u.internal_pages) DESC;
