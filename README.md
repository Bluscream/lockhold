# LockHold

Protects files and folders on Windows so other programs cannot change, delete, load or (optionally)
even see them, not even SYSTEM or an administrator who has taken ownership. A Windows service applies
the protections you pick per path; a management window (modelled on Easy File Locker) controls it.
Everything uses Microsoft-signed Windows mechanisms only: held handles, ACLs, App Control (WDAC),
Sysmon, Defender Controlled Folder Access, auditing and the Projected File System. No third-party driver.

Typical use: pin placeholder files or folders that some updater keeps restoring (for example DLL
stubs that a game would otherwise load), or keep a folder hidden from everything but chosen programs.

**Download:** the MSI installer from [Releases](https://github.com/Bluscream/lockhold/releases/latest)
(Windows x64, self-contained, installing needs admin).

## Screenshots

| | |
| :---: | :---: |
| ![Main window](docs/screenshots/main-window.png) | ![Edit entry](docs/screenshots/edit-entry.png) |
| **Main window**: every protected path with its modes, what others may still do (Readable / Writable / Deletable) and the live status reported by the service; activity log below, service state in the status bar. | **Edit entry**: the protection modes in two groups, each with a short explanation. Here a DLL path kept as a locked placeholder folder, blocked from loading, with notifications on. |
| ![Vault](docs/screenshots/edit-vault.png) | ![Tray menu](docs/screenshots/tray-menu.png) |
| **Vault (ProjFS)**: the folder's contents are shown only to the allowed programs; everyone else sees an empty folder, cannot delete or rename anything, and overwrites are undone. | **Tray menu**: live status, add files/folders, start/stop/restart protection, shutdown blocking, log and data folder. LockHold can start here at logon (System → *Start in tray at logon*). |

## Protection modes (per entry, combinable)

Chosen in the edit dialog, each with an explanation there. All verified live on Windows 11 Pro.

| Mode | Mechanism | Blocks | Does not block / notes |
| :--- | :--- | :--- | :--- |
| **Keep in use** (default) | handle without write/delete sharing | write, rename, move, delete, even for SYSTEM/admins | only while the service runs |
| **Deny permissions** | deny ACE for Everyone; original DACL backed up and restored exactly | writing, new files inside a folder, attribute/EA changes, taking ownership; stays when the service stops | deleting via the parent folder's "delete child" right; an admin can remove the ACE |
| **Placeholder** | empty folder at the path (held when combined with "Keep in use") | any *file* of that name appearing (e.g. a DLL an updater restores) | needs the path to be free (no existing file) |
| **Block loading** | LockHold's Windows App Control (WDAC) policy: AllowAll + user-mode CI + deny FilePath rules, via ConfigCI + CiTool, no reboot | loading the file as program/DLL by any process | everything else stays allowed; script enforcement off (PowerShell keeps FullLanguage) |
| **No new programs** | Sysmon `FileBlockExecutable` rule group "LockHold" | new files with executable content (.exe/.dll/.sys, also renamed) in the folder: Sysmon removes them | needs System → *Set up Sysmon…*; LockHold never touches a Sysmon it did not install |
| **Deny permissions: contents too** | the deny ACE is inherited by everything inside the folder | writing/attribute changes on all files inside | same limits as the deny rule |
| **Hide** | Hidden + System attributes; originals restored | Explorer's default view | cosmetic only (`dir /a` and every program still see it) |
| **Controlled Folder Access** | Defender CFA: folder added, CFA switched on, LockHold service allowed; previous CFA mode restored when unused | untrusted programs changing/deleting existing files | **system-wide** (also guards Documents etc.); does not stop new files |
| **Notify** | alerts from CodeIntegrity 3077, Sysmon 27 and Security 4656 (failure audit rule + "File System" failure auditing, both restored) | — (reports) | tray notification + optional ntfy POST; attempts against a held handle alone are not logged by Windows |
| **Vault** (folders) | Windows Projected File System (`prjflt.sys`, Microsoft-signed): contents move to `C:\ProgramData\LockHold\vaults\…`, the service projects them only to the allowed programs (by file name or full path) | others: seeing names (unless "see names"), reading (unless "may read"), deleting, renaming, hardlinking; overwrites are reverted after close and never saved | opening cannot be refused by ProjFS, so reading is controlled by data delivery and by removing on-disk copies 1 s after every close; new files by others are not refused (combine with *Deny permissions: contents too*); while the service is stopped the folder looks empty to everyone (data stays in the store); needs the Windows feature "Windows Projected File System" |

Block loading on a folder covers everything inside it (`folder\*`); on a placeholder it covers that
exact name.

### Not offered

- **A Defender "block this file/path" rule**: file-hash/path indicators exist only in Microsoft
  Defender for Endpoint (paid cloud service); local Defender has exclusions (the opposite) and ASR rules
  (behaviours, not paths).
- **Third-party file-system drivers** such as Easy File Locker's `xlkfs.sys`: unmaintained since ~2010,
  undocumented interface, unclear under Secure Boot/HVCI and the vulnerable-driver blocklist, and a
  file-hiding driver next to game anti-cheat risks the account. Hiding and per-program access are
  provided instead by the **Vault** mode on Microsoft's own Projected File System driver. Commercial
  signed minifilters (EaseFilter, Callback Technologies CBFilter) could go further but need a paid licence.

Stopping the service releases only the handles; permissions, App Control and Sysmon rules stay until
the mode is unticked or the entry removed (then everything is undone; a placeholder folder is left).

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

### Release

Bump `<Version>` in `Directory.Build.props`, commit and push to `main`, then:

```powershell
.\release.ps1 -NotesFile notes.md   # notes optional; -Draft to review before publishing
```

It refuses a dirty tree or an unpushed `main`, runs `build.ps1`, pushes the tag `v<version>` and
creates the GitHub release with the MSI and its `.sha256`. The notes are your file, the commits made
on `main` since the previous tag, and the merged pull requests. GitHub Actions do not run for this
repository, so releases are made locally.

## Prior art

- [Easy File Locker](https://www.softpedia.com/get/Security/Lockers/Easy-File-Locker.shtml) (XOSLAB, [xoslab.com](http://www.xoslab.com), freeware, 2008–2010): the UI model for LockHold (menu bar, toolbar, Accessible/Writable/Deletable/Visible columns, per-entry settings dialog, exception applications). It uses a filesystem minifilter driver, so it can also hide files, deny reading and block attribute/ACL changes, which a held handle cannot. LockHold deliberately has no driver: a kernel driver needs Microsoft signing, and test-signing mode or unknown file-system filters conflict with game anti-cheat.
- [FileLocker](https://jensscheffler.de/filelocker) (Jens Scheffler): command line, several files; 32-bit, files only.
- [File Locker](https://soft.tahionic.com/download-file-locker/index.html) (Tahionic): one file, exclusive share mode.
