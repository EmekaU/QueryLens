# Windows installer

## Install

Run `QueryLens-1.0.1-win-x64-Setup.exe` on a supported Windows 10/11 x64 machine.
The .NET runtime is bundled; no SDK or separate .NET installation is needed.

- Installs for the current user without requiring administrator privileges.
- Application files: `%LOCALAPPDATA%\Programs\QueryLens`.
- Start Menu: **QueryLens > QueryLens**.
- Uninstall through **Settings > Apps > Installed apps > QueryLens**.
- Quit QueryLens before upgrading or uninstalling.
- Uninstall preserves settings, saved credentials, logs and recorded history in
  `%LOCALAPPDATA%\QueryLens`. Delete that separate folder yourself if you want to remove that data too.
- This build is **unsigned**. Windows SmartScreen may flag an unknown publisher;
  only proceed if you trust its source. Managed computers may require IT approval.
  Public distribution should use Authenticode signing.

The installer wizard itself is a 32-bit NSIS executable; the bundled application and .NET runtime
are x64. This is normal. It refuses installation on 32-bit Windows.

## Build on macOS/Linux

Install the .NET 10 SDK and NSIS 3 (`makensis`; on macOS: `brew install makensis`), then:

```bash
./packaging/windows/build.sh 1.0.1
```

## Build on Windows

Install the .NET 10 SDK and NSIS 3, then run from PowerShell:

```powershell
./packaging/windows/build.ps1 -Version 1.0.1
```

Both scripts create the installer and its SHA-256 checksum in `artifacts/windows/`.
No signing certificate is used. Trimming and single-file publishing are disabled to preserve
reflection-based mapping and native Avalonia/SQLite dependencies.

## Windows acceptance checks

The installer has been tested on Windows and starts. The full checklist below has not been recorded as run.

Cross-compilation on macOS is not a substitute for these checks on Windows:

1. Install under a standard user account on a machine without .NET installed.
2. Launch from the Start Menu and check the UI, icon and SQL Server connectivity.
3. Check local history creation/readback to exercise the native SQLite library.
4. Close the app, reinstall/upgrade, and verify that settings remain intact.
5. Try upgrading with QueryLens open: setup should ask you to close it.
6. Uninstall through Windows Settings; verify shortcuts and application files are removed,
   but `%LOCALAPPDATA%\QueryLens` is preserved.
7. Test an installation path containing spaces and a non-ASCII Windows username.

The installer has no rollback or auto-update mechanism. Keep the previous installer available.
