namespace QueryLens.Data.Models;

public sealed record MissingIndex(
    string SchemaName,
    string TableName,
    string? EqualityColumns,
    string? InequalityColumns,
    string? IncludedColumns,
    long Seeks,
    long Scans,
    double ImpactPercent,
    double Score);

public sealed record UnusedIndex(
    string SchemaName,
    string TableName,
    string IndexName,
    long Writes,
    long SizeBytes);

public sealed record StatisticsHealth(
    string SchemaName,
    string TableName,
    string StatisticsName,
    DateTime? LastUpdatedUtc,
    long? Rows,
    long? RowsSampled,
    long? RowsModified);
