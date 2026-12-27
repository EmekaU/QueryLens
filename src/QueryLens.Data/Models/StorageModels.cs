namespace QueryLens.Data.Models;

public sealed record DatabaseSize(string Name, long DataBytes, long LogBytes);

public sealed record VolumeSpace(string? MountPoint, long TotalBytes, long AvailableBytes);

public sealed record DatabaseFile(string Name, string Type, string PhysicalPath, long SizeBytes, long? UsedBytes);

public sealed record TableSize(
    string SchemaName,
    string TableName,
    long Rows,
    long ReservedBytes,
    long DataBytes,
    long IndexBytes,
    long UnusedBytes);
