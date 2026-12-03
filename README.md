# LockHold

Keeps files and folders **in use** so other programs cannot write, rename or delete them, not even
SYSTEM or an administrator who has taken ownership, for as long as the LockHold service runs. It
works by holding a handle opened without write/delete sharing (`CreateFile`; folders with
`FILE_FLAG_BACKUP_SEMANTICS`, junctions/symlinks themselves with `FILE_FLAG_OPEN_REPARSE_POINT`).

Typical use: pin placeholder files or folders that some updater keeps restoring (for example DLL
stubs that a game would otherwise load).

## What a held path blocks (verified on NTFS)

| Blocked while held | Still possible |
| :--- | :--- |
| delete, rename, move, replace (move-over) | change attributes, timestamps and ACL |
| write/overwrite the content (also through another hardlink) | write an alternate data stream |
| rename or delete the parent folder | create a new hardlink; delete *another* hardlink name |
| share `None`: also reading (and listing a folder) | create/delete files *inside* a held folder |

Not covered: an administrator stopping the service, files replaced at boot before the service
starts, and the few seconds during a LockHold update (the service restarts).

## Parts

| Piece | What it does |
| :--- | :--- |
| `LockHold.Service.exe` | Windows service `LockHold` (LocalSystem, auto start, restart on failure). Holds every path in `C:\ProgramData\LockHold\config.json`, reloads it on change, retries paths that do not exist yet every 10 s, and publishes per-path state to `state.json`. An invalid config never releases locks. `--console [--config f] [--log f]` runs it in the foreground. |
| `LockHold.UI.exe` | Management window (admin), modelled on Easy File Locker: menu bar, toolbar, list with `Readable / Writable / Deletable / Status`, edit dialog, activity log, status bar. Drag and drop from Explorer, `Ctrl+V` of copied files, `Insert` add, `Enter` edit, `Del` remove with `Ctrl+Z` undo, `F5`. Shows the service's reported state; never probes paths on the UI thread. |
| `LockHold-<version>-x64.msi` | Self-contained installer (no .NET install needed): Program Files\LockHold, the service, the data folder with its ACL, Start menu shortcut, upgrades. Uninstall keeps `C:\ProgramData\LockHold` (your list and the log). |

Share modes per path: `None` (nobody else may open it) or `Read` (others may read it).

## Optional: block shutdown/restart while protection is active

System menu → *Block shutdown/restart while protection is active* (`"Settings": { "BlockShutdown": true }`
in `config.json`). Active only while the service runs and holds at least one path:

| Layer | What it does |
| :--- | :--- |
| UI (tray) | Objects to a normal shutdown/restart/sign-out; Windows shows "LockHold is preventing shutdown" with the reason. Needs the UI running in your session: System → *Start in tray at logon* (scheduled task, no UAC prompt). Closing the window keeps it in the tray. |
| Service | Cancels shutdowns with a countdown (`shutdown /r /t N`, tools/updaters that use one) the moment they are requested (System log event 1074 → `AbortSystemShutdown`). |
| Windows Update | Sets `NoAutoRebootWithLoggedOnUsers` while active and restores the previous value exactly afterwards. |

Cannot be stopped by any program: forced shutdowns (`shutdown /f`, `/p`), *Shut down anyway*, the
power button, power loss, a bluescreen, Windows Update after its final deadline.

`C:\ProgramData\LockHold` is owned by Administrators, writable only by SYSTEM and Administrators;
the service re-checks that (and refuses junctions there) on every start.

## Build

Windows, .NET SDK 11:

```powershell
.\build.ps1            # version from Directory.Build.props; -Version x.y.z to override
```

Build (warnings as errors), tests, self-contained publish, asset check, smoke test of the
published service exe, MSI. When the repo is on a WinBtrfs volume the build runs in a fresh clone
at `G:\_TEMP\build\lockhold` (committed changes only; it warns about uncommitted ones).

## Prior art

- [Easy File Locker](https://www.softpedia.com/get/Security/Lockers/Easy-File-Locker.shtml) (XOSLAB, [xoslab.com](http://www.xoslab.com), freeware, 2008–2010): the UI model for LockHold (menu bar, toolbar, Accessible/Writable/Deletable/Visible columns, per-entry settings dialog, exception applications). It uses a filesystem minifilter driver, so it can also hide files, deny reading and block attribute/ACL changes, which a held handle cannot. LockHold deliberately has no driver: a kernel driver needs Microsoft signing, and test-signing mode or unknown file-system filters conflict with game anti-cheat.
- [FileLocker](https://jensscheffler.de/filelocker) (Jens Scheffler): command line, several files; 32-bit, files only.
- [File Locker](https://soft.tahionic.com/download-file-locker/index.html) (Tahionic): one file, exclusive share mode.
