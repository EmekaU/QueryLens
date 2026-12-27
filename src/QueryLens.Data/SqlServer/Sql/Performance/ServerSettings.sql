-- Every server setting, including max degree of parallelism and cost threshold.
SELECT /*querylens*/
    name AS Name,
    CAST(value AS bigint) AS ConfiguredValue,
    CAST(value_in_use AS bigint) AS RunningValue,
    description AS Description
FROM sys.configurations
ORDER BY name;
