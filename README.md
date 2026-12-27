# QueryLens

SQL Server diagnostics with a C# / Avalonia desktop app. Requires the .NET 10 SDK.
The data layer is built; the screens are not.

## Run

```bash
dotnet run --project src/QueryLens.Desktop
```

Or open `QueryLens.sln` in Rider and run `QueryLens.Desktop`.

## Projects

- `src/QueryLens.Desktop`: the Avalonia app.
- `src/QueryLens.Data`: SQL Server adapter, diagnostic queries (server, storage, activity, indexes,
  performance) and result models. SQL text is masked unless you turn masking off.
- `src/QueryLens.Logging`: file logger that leaves out SQL text and database error messages.
- `tests/QueryLens.Data.Tests`: unit and SQL Server tests.

## Test

```bash
dotnet test tests/QueryLens.Data.Tests
```

Tests that need SQL Server are skipped unless `QUERYLENS_TEST_PASSWORD` is set to the `sa` password of a
throwaway local server (`QUERYLENS_TEST_PORT` if it is not 1433). They create load and locks, so never
point them at a real server.
