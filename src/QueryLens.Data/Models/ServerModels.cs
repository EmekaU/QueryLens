namespace QueryLens.Data.Models;

public sealed record ServerInfo(string Version, string Edition);

public sealed record DatabaseSummary(string Name, string State, byte CompatibilityLevel);
