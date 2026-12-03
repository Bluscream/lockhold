# LockHold

Keeps files and folders **in use** so nothing can delete, rename or overwrite them, not even
SYSTEM or an administrator who has taken ownership. It works by holding a handle opened without
write/delete sharing (`CreateFile`, folders via `FILE_FLAG_BACKUP_SEMANTICS`).

Typical use: pin placeholder files or folders that some updater keeps restoring (for example
DLL stubs that a game would otherwise load).

## Parts

| Piece | What it does |
| :--- | :--- |
| `LockHold.Service.exe` | Windows service `LockHold` (LocalSystem, auto start, restart on failure). Holds every path in `C:\ProgramData\LockHold\config.json`, reloads it on change, retries paths that do not exist yet every 10 s. `--console` runs it in the foreground. |
| `LockHold.UI.exe` | Management window (needs admin): add files/folders (dialog or drag and drop), remove (`Del`), toggle share mode, live LOCKED/not locked/missing status, start/stop/restart the service, live log. |
| `LockHold-<version>-x64.msi` | Self-contained installer (no .NET install needed): files to `Program Files\LockHold`, service registration, Start menu shortcut, upgrade and clean uninstall. |

Share modes per path: `None` (nobody else may open it) or `Read` (others may read, but not
write, rename or delete).

The config folder is writable only by SYSTEM and Administrators, so a normal user cannot change
what the SYSTEM service holds.

## Build

Windows, .NET SDK 11. Build on NTFS (not on a WinBtrfs volume):

```powershell
.\build.ps1 -Version 1.0.0     # build (warnings as errors), test, publish, verify assets, MSI
```

Output: `artifacts\LockHold-1.0.0-x64.msi`.

## Prior art

- [FileLocker](https://jensscheffler.de/filelocker) (Jens Scheffler): command line, several files, timeout/infinite/key; 32-bit, files only.
- [File Locker](https://soft.tahionic.com/download-file-locker/index.html) (Tahionic): one file, exclusive share mode, while the program runs.

LockHold adds folders, a persistent service, live status, a UI and an installer.
