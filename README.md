# QueryLens

A desktop app for seeing what your SQL Server is doing: what's running, what's blocked, what's slow and why.

## Run

You need the .NET 10 SDK.

```bash
dotnet run --project src/QueryLens.Desktop
```

Sign in with a SQL login. Most screens need the `VIEW SERVER STATE` permission.

## Good to know

- Values in SQL text are hidden by default. You can show them in Settings.
- While connected, it keeps 24 hours of history on your computer. If values are shown, they are saved too.
- **Remember password** stores it encrypted, but anyone who can read your files can decrypt it.

## Test

```bash
dotnet test QueryLens.sln
```

Tests that need SQL Server are skipped unless `QUERYLENS_TEST_PASSWORD` is set. They create load and locks,
so only point them at a throwaway local server.
