# Akashic: instructions for AI agents

Any agent working in this repository reads this first. Reply to the user in the language they write in.

## Everyday tasks: use `taches/`, never rebuild the commands by hand

Run from the repository root. Exit code 0 = done, 1 = failed, 2 = refused for lack of the user's agreement.

| Task | Command | Before running it |
|---|---|---|
| See where everything stands (read-only) | `taches\etat.cmd` | nothing |
| See which modules are really used (counts and dates only) | `taches\usage.cmd` | nothing |
| Run every test of this tree | `taches\tests.cmd` (`-SansTelephone` skips the phone) | nothing |
| Back up the PC data | `taches\sauvegarde.cmd` | nothing |
| Rebuild and restart the PC app | `taches\pc.cmd -Oui` | **ask the user each time**: it closes their running app |
| Build the APK, to Drive and the server | `taches\apk.cmd` (`-Essai`: dry run) | work merged into `dev` and pushed; about 5 minutes, run it in the background |
| Build the server and send it | `taches\serveur.cmd -SansInstaller` | work merged and pushed; **the install needs the user's password**: give them the command it prints |
| All of it | `taches\tout.cmd -Oui -SansInstaller` | the same agreements |

- `pc`, `apk`, `serveur` and `tout` always build `dev` from the main checkout, even when started from a worktree.
  `tests` tests the tree it is in.
- Never run two of these builds at the same time in the same checkout.
- A task missing here that will come back? Add it to `taches/` (see `taches/LISEZ-MOI.md`), not as a one-off command.

## Rules

- **Deleting**: never outside `bin/` and `obj/`; ask first (`.github/rules/no-delete.md`). The PC app's real data lives in
  `src/AkashicRecords.App/bin/Debug/net8.0-windows/`.
- **Branches**: the main checkout stays on `dev`, other sessions share it. Work in a git worktree on a branch, merge into
  `dev` with `--no-ff`, push `dev`. Never a bare `git stash`.
- **PC and phone go together**: a feature goes on both. The phone's screens exist in two looks (classic and « Nouveau »):
  change both. The PC and phone sync catalogues (`AkashicCatalog.cs` / `AkashicCatalog.kt`) must match.
- **Dependencies**: report every new one with its licence. No strong copyleft (GPL).

## Ideas and proposals

Asked for ideas or improvements: follow `.claude/skills/propositions/SKILL.md` (`/propositions <module>`), and record the
answers in `docs/propositions/DECISIONS.md`.

More: `README.md` (overview), `HANDOFF.md` (architecture), `GUIDE-REPRISE.md` (accounts, server, recovery).
