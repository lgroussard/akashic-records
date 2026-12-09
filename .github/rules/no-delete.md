# No-Delete Rules

## Rules

1. **No `Remove-Item`, `rm`, `del`, or equivalent on any path outside `bin/` and `obj/`.**
2. **Never delete a folder that may contain runtime data.** The PC app's data lives next to its exe, in `src\AkashicRecords.App\bin\Debug\net8.0-windows\` (and next to `AkashicRecords.App.exe` in a restore kit): `data\` (the database: any `.db` / `.db-wal` / `.db-shm` file), `media\`, `books\`, `references\`, `config\` and `music\`. The one local backup script, `.github/rules/backup-data.ps1`, copies them (the database through SQLite's online backup, music as a single mirror) and keeps only the 3 newest dated copies: never raise that number, the disk is nearly full.
3. **Before any build that cleans output, back up data first** (see `.github/rules/backup-data.ps1`).
4. **`Remove-Item` is permanent.** It does not go to the recycle bin. Treat it as irreversible.
5. **If a task requires removing data, stop and ask.** Do not proceed.
6. **Prefer copy/overwrite over delete.** Move data to a safe path, do the work, restore it.

## Applies to

All interactions in this workspace.