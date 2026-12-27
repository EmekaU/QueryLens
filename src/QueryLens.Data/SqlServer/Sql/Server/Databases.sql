SELECT /*querylens*/
    name AS Name,
    state_desc AS State,
    compatibility_level AS CompatibilityLevel
FROM sys.databases
ORDER BY name;
