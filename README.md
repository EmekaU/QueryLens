# QueryLens

SQL Server diagnostics with a C# / Avalonia desktop app. Requires the .NET 10 SDK.
Connect to a server to see an overview, activity, query workload, and storage and indexes. The Settings page controls SQL
masking, the live refresh interval and how many rows are pulled. Masking is back on at every start.

While connected, QueryLens records running requests, query totals and waits to `history.db` in the local
application data folder (view it by choosing a time range on Activity), keeps 24 hours, and marks times it was not connected. SQL text recorded with masking off is
saved unmasked.

The connect dialog keeps your ten most recent connections. A password is saved only if you tick **Remember password**. It is
encrypted in `connections.json`, with the key in `connections.key` beside it. Both are in the application data folder and, on
macOS and Linux, readable only by your user. This keeps passwords out of plain sight, but anyone who can read your files can
decrypt them.

## Run

```bash
dotnet run --project src/QueryLens.Desktop
```

Or open `QueryLens.sln` in Rider and run `QueryLens.Desktop`.

## Projects

- `src/QueryLens.Desktop`: the Avalonia app.
- `src/QueryLens.Data`: SQL Server adapter, diagnostic queries (server, storage, activity, indexes,
  performance) and result models. SQL text is masked unless you turn masking off.
- `src/QueryLens.History`: the 24-hour local record of what was seen (SQLite).
- `src/QueryLens.Logging`: file logger that leaves out SQL text and database error messages.
- `tests/QueryLens.Data.Tests`: unit and SQL Server tests.
- `tests/QueryLens.Desktop.Tests`: view model, service and headless window tests.

## Test

```bash
dotnet test QueryLens.sln
```

Tests that need SQL Server are skipped unless `QUERYLENS_TEST_PASSWORD` is set to the `sa` password of a
throwaway local server (`QUERYLENS_TEST_PORT` if it is not 1433). They create load and locks, so never
point them at a real server.
