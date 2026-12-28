# QueryLens

A desktop app for seeing what your SQL Server is doing: what's running, what's blocked, what's slow and why.

## Run

You need the .NET 10 SDK.

```bash
dotnet run --project src/QueryLens.Desktop
```

Sign in with a SQL login. Most screens need the `VIEW SERVER STATE` permission.

## macOS installer

Build a self-contained drag-to-Applications disk image on a Mac with the .NET 10 SDK:

```bash
./packaging/macos/build.sh osx-arm64 1.0.0
# Intel Macs: ./packaging/macos/build.sh osx-x64 1.0.0
```

Output: `artifacts/macos/QueryLens-1.0.0-osx-arm64.dmg` and a SHA-256 checksum.
The destination Mac needs **macOS 14+ but no separate .NET installation**. Open the disk image,
drag QueryLens into Applications, then eject the image. Quit the app before upgrading.

These are local ad-hoc-signed builds, **not Developer ID signed or notarized**. macOS may require
explicit approval in Privacy & Security. Public distribution needs Apple signing and notarization.
Each package targets one architecture. Linux installers are not included yet.
Build artifacts are ignored by Git. See `packaging/macos/INSTALL.txt` for installation and removal.

## Windows installer

The Windows x64 installer bundles .NET and installs for the current user, with Start Menu shortcuts
and an entry in Windows Settings for uninstalling. No administrator privileges are normally needed.

Build on macOS/Linux with the .NET 10 SDK and NSIS 3 (`makensis`):

```bash
./packaging/windows/build.sh 1.0.0
```

On Windows, install the same tools and run `./packaging/windows/build.ps1 -Version 1.0.0`.
Output: `artifacts/windows/QueryLens-1.0.0-win-x64-Setup.exe` and a SHA-256 checksum.

The installer is **unsigned** and may trigger SmartScreen. It has been cross-compiled on macOS;
installation and launch still need verification on Windows. Uninstall preserves local user data.
See `packaging/windows/README.md` for details and the Windows acceptance checklist.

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
