# QueryLens

Minimal C# / Avalonia desktop template. Requires the .NET 10 SDK.

## Run

```bash
dotnet run --project src/QueryLens.Desktop
```

Or open `QueryLens.sln` in Rider and run `QueryLens.Desktop`.

## Files

- `Program.cs`: application entry point.
- `App.axaml`: application theme and styles.
- `App.axaml.cs`: creates the main window.
- `MainWindow.axaml`: window layout.
- `MainWindow.axaml.cs`: window code-behind.

No database connections, diagnostics, persistence, or stress-testing functionality is implemented. The separate `DatabaseLab` project is unchanged.
