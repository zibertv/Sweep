# Sweep

[![CI](https://github.com/zibertv/Sweep/actions/workflows/ci.yml/badge.svg)](https://github.com/zibertv/Sweep/actions/workflows/ci.yml)

A small, non-intrusive cleanup and security toolbox for Windows. It runs, does its job, and exits. There's no service, tray icon, scheduled task, startup entry, auto-updater, or telemetry.

## Projects

| Project | What it is |
|---|---|
| `src/Sweep.Core` | Cleanup targets, security checks, and the tool runner |
| `src/Sweep.Cli` | `sweep.exe`, the command-line front end |
| `src/Sweep.Gui` | `SweepGui.exe`, a WinForms front end. The **Run** tab is a checklist (clean, security check, Defender, SFC, DISM) that runs whatever you tick in order. **Clean** picks which junk to delete and shows sizes. **Security** shows the status checks. |
| `tests/Sweep.Core.Tests` | Deletion safety rules, security check rules, and the process runner |
| `tests/Sweep.Cli.Tests` | CLI option parsing and target selection |

Security checks are split into readers (`SecurityChecks`, which uses WMI and the registry) and pure rules (`SecurityRules`, where values go in and a verdict comes out). Only the rules contain decisions, so they're what the tests cover. CI builds and tests every push on a Windows runner.

## CLI

```
sweep list                       # cleanup targets
sweep clean                      # dry run (default): shows what would be deleted
sweep clean --apply              # actually delete
sweep clean --only user-temp,chrome-cache --apply
sweep clean --all                # include opt-in targets (recycle bin, thumbnails)
sweep check                      # security status
sweep tools                      # scan/repair tools
sweep run defender-quick         # e.g. defender-update, defender-full, sfc, dism-scan, dism-restore, dism-cleanup
```

Targets and tools marked `[admin]` need an elevated terminal. In the GUI, use **Restart as administrator**.

## Safety rules (see `FolderTarget`)

- Never follows junctions or symlinks, and never deletes the root folders themselves.
- Temp folders only delete files older than 24 hours.
- Re-checks each file's age at delete time, so anything touched since the analysis is left alone.
- Files that are in use are counted as skipped. They never cause an error.
- Browser caches are skipped while that browser is running.
- No registry "cleaning".

## Build / publish

```powershell
dotnet build
dotnet test
dotnet publish src/Sweep.Cli -c Release -p:PublishSingleFile=true -o publish
dotnet publish src/Sweep.Gui -c Release -p:PublishSingleFile=true -o publish
```

Requires the .NET 10 runtime. Add `--self-contained` for a version that runs without it; the output is larger, roughly 70 MB for the GUI.
