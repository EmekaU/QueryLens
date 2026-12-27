-- SERVERPROPERTY returns sql_variant, so cast to get a string.
SELECT /*querylens*/
    CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)) AS Version,
    CAST(SERVERPROPERTY('Edition') AS nvarchar(128)) AS Edition;
