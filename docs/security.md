# Security: what runs with administrator rights, and why (0.3.0-rc2)

Mesura changes settings for the whole PC, so part of it runs elevated. The question this page answers is the one that matters for a program that elevates:
**can something that is not an administrator get administrator rights by going through Mesura?** It was audited for rc2 by reading every place that starts a process, reads a file
or writes a registry value while elevated, and by reproducing each weakness with a test before fixing it. Nothing here is a claim that the program is "secure"; it is a list of
what was checked, what was changed, and what is still true.

## The principle

A process with administrator rights is only as trustworthy as everything it *executes* and everything it *believes*. A program in the user's profile can be changed by any program the user
runs (a browser download, a game, a script). So elevation is only safe when the elevated code and the data that steers it come from places only an administrator can change, or are
checked against something that is.

## The chain of elevated operations (audited)

| Step | What runs elevated | Where it comes from | Finding in rc1 | rc2 |
|---|---|---|---|---|
| Start the window elevated (the UAC prompt at start, "Restart as administrator", the tray) | `Mesura.exe` and every DLL beside it | the program folder: `%LOCALAPPDATA%\Programs\Mesura` for a per-user install, or any unzipped folder, is **writable by any program the user runs** | **Real.** A program that replaced `Mesura.exe` there would run with administrator rights the next time the user approved the prompt (the UAC prompt names Mesura and the path, not who wrote the file) | The folder's access list is read (`ProgramFolderTrust`): if a non-administrator can change it, administrator mode is **not offered** (the window starts normally; the interface says why and how to get full access (install for all users); there is no switch to override it). Program Files: unchanged |
| An all-users update | the updater that runs `msiexec` | rc1 copied `mesura.exe` into `%LOCALAPPDATA%\Mesura\updates\run-*` and started **that copy** elevated; the package and manifest were also read from that user folder | **Real.** The copy could be replaced between the copy and the start; the package between the check and the install | `update stage`: the elevated process is the **installed** command line in Program Files; it verifies the signature, copies the package into a folder only administrators can write **while hashing what it writes**, copies itself there, and starts that protected copy. Version, install folder, language and restart path come from HKLM, not from arguments. Details below |
| Undo of a run | the registry/service/task writes that put values back | the history record: a JSON file in `%LOCALAPPDATA%\Mesura\Setup\history\`, **writable by the user** | **Real.** A forged record naming `HKLM\...\Run\updater` made an elevated Undo write that value (the `RevertTrustTests` reproduce it) | An elevated Undo restores only targets the operation **declares** in the built-in catalog (`RevertTrust`; since 0.4 also the declarations of operations that release dropped, kept in `windows.retired.json`); a record naming anything else is refused whole, changing nothing |
| Apply from an edited catalog | whatever the catalog names (registry values, services, tasks; winget package ids) | `windows.catalog.json` / `apps.catalog.json` copied for editing into the user's data folder | **Real.** An edited copy could name any registry value or any winget package and the elevated run would write or install it | An elevated Mesura uses the **built-in** catalogs only and says an edited copy was left unused; a normal (non-elevated) session still uses the edited copy |
| NVIDIA Profile Inspector (export/import of driver profiles), NVCleanstall | the tool, started by an elevated Mesura (inherits the token) | a per-user winget package (`%LOCALAPPDATA%\Microsoft\WinGet\Packages`) or the tool's own install folder | **Real**, same class as the first row | NVCleanstall: refused when its folder can be changed by a non-administrator (it installs to Program Files). NVIDIA Profile Inspector: **no longer refused, and not run as it is either**: see "NVIDIA Profile Inspector in a user folder" below |
| `winget` (installing apps, runtimes) | `winget.exe`, resolved by name through the program's folder, the current folder and the user's PATH (which has a user-writable `WindowsApps` folder) | PATH | **Real** for the cases where Mesura runs winget itself with its own token (when it runs as the signed-in user's de-elevated copy, from the shell's token, the user's own rights apply) | An elevated launch names the file: only a winget in a protected folder, or the genuine App Execution Alias in the user's `WindowsApps` folder (a reparse point), is started; the first winget on the PATH is the one judged, relative PATH entries are skipped (`WingetLocator`) |
| Windows tools (`powercfg`, `bcdedit`, `schtasks`, `Get-MMAgent`, restore point, DISM/Appx) | Windows' own executables | started by full path under `%SystemRoot%\System32` | none (not searched through `PATH`) | unchanged |
| Reading `app-settings.json` (and its copy `app-settings.last-good.json`), `pending-setup.json`, saved profiles | data, not code | the user's data folder | reviewed: `pending-setup.json` is written but never read back; `app-settings.json` holds preferences and ids that are looked up in the built-in catalog, a chosen profile file's contents are applied to the user's own application settings through the built-in config catalog, and the NVIDIA profile file is only imported as driver settings | no change needed; nothing in these files names a program to run or a registry path |

## NVIDIA Profile Inspector in a user folder (2026-11-02)

winget puts NVIDIA Profile Inspector (NVPI) in `%LOCALAPPDATA%\Microsoft\WinGet\Packages` unless asked for `--scope machine`, and an elevated Mesura used to refuse to start it there, so on a PC with a
per-user NVPI the profile backup, the driver step's gate and the profile import all failed ("Setup finished; 3 steps need attention", seen on the Ryzen 7 7700 / RTX 3080 PC). The refusal was right;
telling the user to reinstall NVPI machine-wide was not the only fix. NVPI's README says it "must be started elevated to write changes to the NVIDIA driver profile database", so only the **import**
needs administrator rights; the **export** (a backup, and the read-back after an import) only reads. What happens now, with Mesura elevated:

| NVPI is in | Export (read) | Import (write) |
|---|---|---|
| a folder only administrators can change (Program Files) | started as it is | started as it is, on a protected copy of the profile file |
| a folder programs running as the user can change (per-user winget) | first with the user's own **unelevated** token (the desktop shell's, as winget is run); if that gives nothing, or an empty list (which an unelevated read is not trusted to say), a **verified copy** run elevated | a **verified copy**, elevated, on a protected copy of the profile file |
| (Mesura not elevated) | started as it is, with the user's own rights (a read; not for the setup's backup, see below) | **refused** since 2026-12-12: an import runs only elevated, on a checked copy |

A **verified copy** (`ProfileInspectorStager`): the file is not run where it is. It is opened once with writers blocked (`FileShare.Read`: nothing can replace or change it while it is read), its bytes are
written into a new folder only administrators can write to (`ProtectedToolFolder`, `%ProgramData%\MesuraTools\nvpi-*`, an explicit access list that does not inherit) **while being hashed**, and the copy
is run only when that SHA-256 is the executable of a published release: either one Mesura lists (3.0.2.1, 3.0.2.2, 3.0.2.3, no network needed), or, for a newer build nobody listed, the executable inside
the zip that github.com/Orbmu2k/nvidiaProfileInspector published for the build's own version (`GitHubReleaseVerifier`: the release for tag `v<version>` is fetched over https, its zip is checked against
the digest GitHub lists for it, and the executable in it is compared with the one on this PC; nothing from the download is run). Nobody has to add a hash. NVPI is **not Authenticode-signed**
(`Get-AuthenticodeSignature`: NotSigned on all three), so a signature and a publisher cannot be the check and the hash of a release has to be. The files beside it that it reads (`.config`,
`Reference.xml`) are copied only when they are the release's own, otherwise left out. Nothing between the check and the start can change: the copy sits where only administrators can write, and the
profile file to import is copied there the same way. A build that is neither listed nor the published file of its version (modified, a fork, an unpublished build, or no connection to GitHub) is not run with administrator rights from a user
folder; the message says in plain words that it cannot be confirmed as the official release and that reading profiles still works.

The driver package that NVIDIA's installer is downloaded to had the same problem in the other direction: a plain `%ProgramData%\Mesura\drivers` is **not** a protected folder (Windows grants
`BUILTIN\Users` the right to create files in the subfolders of ProgramData, measured), so the elevated download would have been refused. It now goes into `%ProgramData%\MesuraTools\drivers`, made with
the same explicit access list.

## The NVIDIA profile backup and its restore (2026-12-12)

**The weakness.** The setup backs up the user's NVIDIA profiles before the driver step and merge-imports them after it, elevated. Until 2026-12-12 the restore imported the backup from the run's history folder (`%LOCALAPPDATA%\Mesura\Setup\history\<run>\files\`), which any program the user runs can change. A file replaced while the setup waited for the driver (often over a restart) was imported into the driver with administrator rights, and the read-back check, made against that same file, passed. A probe test reproduced it; the probe wasn't kept.

**The fix, fail-closed** (`ProtectedNvidiaBackups`, `NvidiaTools.ExportTrusted`, `ImportCheck`):
- **Export.** The backup is exported only by NVIDIA Profile Inspector running elevated from a folder only administrators can change: its protected install, or a verified copy (above). The user-token export isn't used for the backup: its output file sits where the user's programs can write.
- **Kept.** The exported bytes go to `%ProgramData%\MesuraTools\nvidia-backups\<run>\profiles.nip`. Its integrity record goes beside it, in `integrity.json`: schema, run, length and SHA-256. Both are in `ProtectedToolFolder`'s explicit, non-inheriting access list. Writing to that folder needs administrator rights, so the record is protected by where it is, not by being next to the file. A backup that can't be kept fails the step, and nothing restorable is left behind.
- **Checked before the import.** Any failure refuses the restore before NVIDIA Profile Inspector starts:
  - Mesura is elevated.
  - No folder from the drive down to the run's folder is a reparse point (junction, symbolic link), and none can be changed by a non-administrator (`ProgramFolderTrust.Why`).
  - Neither file is a reparse point. Each has a trusted owner and no untrusted write, delete, permission or ownership right (`ProgramFolderTrust.FileWhy`).
  - The record is well formed and names this run.
  - The length and SHA-256 match the file, read once with writers blocked.
- **No swap between check and use.** The import gets the checked bytes' length and SHA-256. `ProfileInspectorStager.StageImportFile` copies the file with writers blocked into a fresh protected folder, hashing as it writes. It deletes the copy and starts nothing when the copy differs. NVIDIA Profile Inspector reads only that copy. The path checked and the path imported are both under administrator-only folders, and the bytes imported are bound to the bytes checked.
- **No fallback.** The history copy is never imported. A refused restore is not retried another way. Nothing is partly imported: the import runs once, on the whole checked file, or not at all.
- **Earlier backups** (no record in the protected folder) are refused with their own reason. The file is left as it is and never moved into the protected folder as if checked. The manual way back is in `docs/nvidia-profile.md`.
- **Not elevated.** The backup, the restore and the profile import are refused (previously they ran with the user's own rights). Mesura normally starts elevated (D029).

**What it does not change.** What is put back is the whole export as before: every profile, program and setting, game profiles included (OD-1, `docs/graphics-1.0.md` §8.1).

**What remains.**
- An administrator, or malware already running as one, can still forge the file and its record. That is outside what Mesura can defend (see below).
- The read-back after an import (restore and profile import) used to export with the user's token first. With NVPI in a per-user folder, a file a user's program put there could confirm an import that didn't take (a false "checked"). Fixed 2026-12-12: the read-back uses the same administrator-only route as the backup (`NvidiaTools.ExportTrusted`). Tests: `SetupWorkflowRunnerTests.The_restores_check_reads_the_driver_through_the_trusted_route_...`, `..._still_passes_when_the_import_took_...`, `The_profile_imports_check_reads_the_driver_through_the_trusted_route_...`.
- Protected backups stay in `%ProgramData%\MesuraTools\nvidia-backups` per run; nothing prunes them yet.
- The Windows-level checks (real access lists, a standard-user program trying to change or replace the kept copy) run only elevated: `NvidiaElevatedRealWindowsTests`, Sandbox scenario `nvpi-elevated`.

## What `ProgramFolderTrust` decides

It reads the folder's access list (not by trying to write: an elevated process can write anywhere, which proves nothing) and answers "can something that is not the system, an administrator or
the installer change this folder?": a non-trusted owner, an Allow entry for anyone else with write, append, create, delete or change-permission rights on the folder, or delete/change-permission
rights on the folder itself through any parent. An unreadable list counts as "yes". Program Files and System32 pass; `%LOCALAPPDATA%\Programs\Mesura`, a Downloads folder and an unzipped folder
do not. The tests show it on the real file system: an ordinary process really overwrites a file in the per-user folder, really cannot write into Program Files, and the check agrees with both.

**What this means in practice.** Per-user install and the unelevated functions are untouched. In a per-user install, "ask for administrator rights at start" no longer prompts:
machine-wide settings stay "needs administrator", which the window explains (below). To have both, install for all users (`msiexec /i Mesura.msi ALLUSERS=1`, one UAC prompt, Program Files).

**There is no switch to override this.** Protection is not weakened for convenience. The two supported installs are:

| Install | Where | Administrator rights | What works |
|---|---|---|---|
| Per user (a silent install's default; the wizard selects all users) | `%LOCALAPPDATA%\Programs\Mesura` or any folder users can write | never requested; Mesura says why | everything that needs no administrator rights; machine-wide settings, activation, NVIDIA profile import, all-users updates are skipped or declined with a stated reason |
| All users | `Program Files\Mesura` (`ALLUSERS=1`) | requested at start (UAC) | everything, including administrative operations |

**How the interface says it** (every place that used to say "restart as administrator" now says the true thing in a per-user install, through one rule, `Loc.AdminKey`: a `.PerUser` variant of the string):

- the sidebar chip: "No admin rights" with "How to get full access", which opens an explanation (folder, why, the exact `msiexec ... ALLUSERS=1` route, the technical reason) instead of a prompt that cannot come;
- Settings > Start-up: the "Ask for administrator rights at start" switch is shown off and disabled, with a note that it is not used in a per-user install, and a section "Administrator mode is unavailable in this install" with the reason;
- Setup page: the status chip reads "Per-user install: no administrator rights"; the confirmation before applying says how many changes will be skipped and that installing for all users applies them; the follow-up after a run says the same;
- Tweaks, Debloat, Profiles and the other lists: the "Needs administrator" tag has a tooltip: restart as administrator (all-users install, not elevated) or install for all users (per-user install);
- Activation: the note above the cards;
- NVIDIA step of Setup: "needs administrator rights, which a per-user install never uses: install Mesura for all users";
- at start: a message says that this copy never asks for administrator rights and how to get full access, until "Don't show this again" is ticked; Windows' prompt never comes.
  In an all-users install none of this changes: the original strings are used.

## The machine-wide updater, in order

1. The app (not elevated) downloads the package and manifest into `%LOCALAPPDATA%\Mesura\updates\` and verifies signature, size, SHA-256 (as before). On "Install", it starts
   `Program Files\Mesura\cli\mesura.exe update stage ...` with the UAC prompt. If the install folder is not protected it does not start it at all.
2. `update stage` refuses to run unless it is administrator, **is** the command line registered in HKLM, and the install is machine-wide. It reads the manifest and signature (size-limited), verifies the signature,
   then checks schema, expiry, that the version is newer than the one running, and the package description.
3. It creates `%ProgramData%\MesuraUpdates\run-*` with an access list that gives write access only to SYSTEM and Administrators (users may read, to show the log). The result is **checked after it is made**: if
   someone else made the parent first, or it can otherwise be changed, a new unpredictable parent is used instead.
4. It copies the package into that folder, hashing the bytes it writes; the size and SHA-256 must equal the signed manifest's, otherwise the folder is removed. It writes the verified manifest bytes and
   signature there and copies the command line there.
5. It starts the protected copy: `update apply` with the protected files. That is the updater of rc1 (wait for the app to close, verify again, run `msiexec`, restart), now running from a place users cannot change.
   `update apply` also refuses to run elevated, for a machine-wide install, from a folder users can change.
6. The result is written to the user's data folder; the elevated writer refuses a link (reparse point) where it expects a plain folder or file.

Tested with fakes (`UpdateStagerTests`: signature, hash, size, expiry, downgrade, language, unprotected install, no folder made when refused). **Not run on real hardware**: creating the protected folder with real administrator
rights and the whole path through a real UAC prompt (it needs a test PC or VM); it is listed as not yet verified.

## What is still true (residual risk, stated plainly)

- Running an unzipped or per-user build as administrator **by hand** (right-click, Run as administrator) is the user's own decision: Windows asks, and Mesura works elevated from that folder, as any program would. Mesura does not offer or prompt for it. The command line (`mesura.exe`) has no such guard either, except `update apply` for a machine-wide install.
- The elevated result file and log are written into the user's data folder; the writer rejects links but cannot be made race-free against a user who is actively swapping folders at that moment. The worst it can do is
  put one small JSON file somewhere the updater account can write; it is not code that is run.
- Installers and executables are **not Authenticode-signed** (no certificate): Windows SmartScreen and the UAC prompt show an unknown publisher. The update signature protects updates; the first download should be checked
  against the published SHA-256.
- An attacker who can already run code as an **administrator** has nothing to gain from Mesura.
- A per-user install's `HKCU\Software\Mesura` registration can be edited by any program the user runs; it is only used to choose the (non-elevated) update path, and a machine-wide update reads HKLM only.
- Not yet verified: Windows 10, Windows Home, an elevated session, a second user, Smart App Control.

## Tests that reproduce the problems

- `RevertTrustTests`: forged registry, service and mixed records, with and without the check (the "without" test is the weakness; the "with" test is the fix).
- `ProgramFolderTrustTests`: a real overwrite in a per-user folder; Program Files and System32 protected; a missing folder untrusted.
- `NvidiaToolTrustTests`: elevated refuses a tool in a user-writable folder, not-elevated allows it.
- `CatalogFilesTests`: elevated Mesura ignores an edited (or broken) Windows or apps catalog.
- `ProtectedNvidiaBackupsTests`, `SetupWorkflowRunnerTests` (backup and restore), `NvidiaProfileInspectorLaunchTests` (checked import copy, administrator-only backup export): a replaced, changed, resized or damaged backup or record, a junction, a user-owned file and a backup from an earlier Mesura are each refused before NVIDIA Profile Inspector starts (2026-12-12).
- `UpdateStagerTests`, `UpdateApplierTests`: see above.
