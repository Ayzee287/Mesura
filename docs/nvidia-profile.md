# Mesura's NVIDIA profile

Mesura's NVIDIA step installs a trimmed driver with NVCleanstall and then imports one driver profile. That profile is
Mesura's own. It was written from NVIDIA's public documentation and is not a copy of anyone else's profile file.

## Where its settings come from

- Setting ids, names and values: NVIDIA's public header
  [`NvApiDriverSettings.h`](https://github.com/NVIDIA/nvapi/blob/main/NvApiDriverSettings.h) (MIT licence). A setting the
  header doesn't list is never in the profile.
- What each setting does: NVIDIA's own help, [Manage 3D Settings (reference)](https://www.nvidia.com/content/Control-Panel-Help/vLatest/en-us/mergedProjects/nv3d/Manage_3D_Settings_(reference).htm)
  and [To set up G-SYNC](https://www.nvidia.com/content/Control-Panel-Help/vLatest/en-us/mergedProjects/Display/To_use_variable_refresh_rates.htm).

## The settings

All three are in the **Base Profile**, which applies to every application. No application profile is created.

| Setting (id) | Value | Why | What it costs |
|---|---|---|---|
| Power management mode (`0x1057EB71`) | Prefer maximum performance | NVIDIA: "Use the GPU only at maximum performance when running most 3D applications." The GPU doesn't spend time raising its clocks when the load changes. | More idle power, heat and fan noise. **Desktops only**: it is left out on a PC that has a battery, or when that can't be told. The gain depends on the game and isn't measured here. |
| VRR requested state (`0x1094F1F7`) | G-SYNC for full screen and windowed | Variable refresh for borderless and windowed games as well as exclusive full screen, which is how most current games run. | Only matters on a G-SYNC or G-SYNC Compatible display. In windowed mode only the window in focus is synchronised, so moving content in another window can look uneven. The driver's default is full screen only. |
| Enable G-SYNC globally (`0x1194F158`) | Full screen and windowed | The matching global switch: the header lists both settings with the same three values and Profile Inspector exports both, so both are set. | The same. |

## Left out on purpose

- **Vertical Sync.** Forcing it on adds latency on a display without variable refresh; the driver's "use the
  application's setting" stays.
- **Maximum pre-rendered frames ("Low Latency Mode").** Left to the driver and the games: forcing one frame helps only
  when the GPU is the limit and can cost frame rate or add stutter when the CPU is, and reports differ on which APIs honour it.
- **Preferred refresh rate.** With G-SYNC on, NVIDIA's help says the control is disabled and the driver uses the highest
  available rate; on a display without variable refresh it would be the only setting that matters, but a duplicate that
  does nothing next to the G-SYNC settings isn't added.
- **Texture filtering, anti-aliasing, anisotropic filtering.** Image quality is the user's choice, and "quality" modes that
  trade picture for speed aren't set for you.
- **Shader cache size.** The header gives the range and a default (`0x4000`) but not the unit.
- **Whisper Mode, NVIDIA Image Scaling's app count, the low-latency frame-rate-limiter state and the "Ultra" latency
  state.** None is in NVIDIA's public header, so an installed driver may not know them, and NVIDIA Profile Inspector then
  skips them without saying so.
- **The preferred OpenGL GPU.** It names one card of one PC.
- **Smooth AFR and other multi-GPU flags.**

## How it is applied

After the driver step (or when none was needed) Mesura imports the profile with NVIDIA Profile Inspector's
`-mergeImport`, which adds or changes only these settings and leaves every other profile and setting as it is, then
exports the driver's profiles and compares each imported setting with the driver's value. A setting the driver didn't
keep is reported by name and the step fails; nothing is reported as done that wasn't. Before the driver step, Mesura
exports your own profiles and puts them back after a clean install; the profile file as imported and a copy of that backup are kept
in that setup's folder, `%LOCALAPPDATA%\Mesura\Setup\history\<run>`. Since 2026-12-12 the backup that is put back is a second
copy kept where only administrators can change it, and it is checked before the import (see "Where the backup is kept and how
it is checked" below). The copy in the setup's folder is yours to read or import by hand; Mesura never imports it.

## Undoing it

In NVIDIA Profile Inspector, import the backup in that folder, or use *Restore current profile to NVIDIA
defaults* on the Base Profile. Nothing else about the driver changes with the profile.

**Putting a backup back by hand.** This is the way when Mesura refused to put a backup back: one made by an earlier
Mesura (Activity: "an earlier Mesura made this backup without an integrity check"), or one that failed its check. The file
in `%LOCALAPPDATA%\Mesura\Setup\history\<run>\files\nvidia-profiles-before.nip` sat in a folder any program you run can
change, so treat it as yours only once you have looked at it:
1. Open the file in Notepad (it is XML). Check that the profiles in it are ones you set yourself: your games' names and
   their programs (`.exe`), nothing you don't recognise. Don't import a file you didn't expect to find, or one dated after
   the setup's backup step.
2. Start NVIDIA Profile Inspector from a folder only administrators can change (Program Files), as administrator.
3. Import the file with NVIDIA Profile Inspector's own profile import. Mesura's restore uses its command line (`-silent -mergeImport <file>`), which merges the file in. The window's import wasn't checked against this, so read what it offers before confirming.
4. Check a game or two in NVIDIA Profile Inspector afterwards.

If in doubt, don't import it: set the values you remember again by hand. Mesura doesn't delete the file, and never treats it
as checked.

## Compatibility

Power management mode needs a GeForce 9 series or later GPU (NVIDIA's help). G-SYNC settings need a G-SYNC or G-SYNC
Compatible display. The profile was not tried on hardware for this release (see the limits in the README): it is
checked by the tests against the format NVIDIA Profile Inspector reads, not on a GPU.

## The second profile: gaming (0.5)

Two built-in profiles, chosen on the NVIDIA card (Main / Gaming / Undo gaming extras). The main profile above is the default and is **unchanged** (its SHA-256 `C6D3F93F76A6530B06E0D998ACFE8BD067376C5C3D7A88F77D53F33B45A9DF51` is pinned by a test, computed from
the committed profile before the gaming one existed); nothing is ever imported unless it is the one chosen.

| Profile | Id | Settings |
|---|---|---|
| Main (default) | `mesura-responsive` | Power management mode (prefer maximum, desktops only), VRR requested state and Enable G-SYNC globally (full screen and windowed) |
| Gaming | `mesura-gaming` | the three above, plus the three below |
| Undo gaming extras | `mesura-gaming-off` | only the three below, at the driver's own defaults |

The three added by the gaming profile, every id and value from NVIDIA's public `NvApiDriverSettings.h` (MIT, read 2026-11-01):

| Setting | id | Value | Why | What it costs |
|---|---|---|---|---|
| Vertical Sync | `0x00A879CF` | `VSYNCMODE_FORCEOFF` `0x08416747` (default `VSYNCMODE_PASSIVE` `0x60925292`) | a frame is shown as soon as it is ready: the lowest delay the driver can give | tearing when the frame rate is not matched to the refresh rate; on a variable refresh display the usual advice is sync on with a frame limit |
| Maximum pre-rendered frames | `0x007BA09E` | `1` (default `0`, application controlled; 1 to 255 a number of frames) | the CPU runs one frame ahead of the GPU: less buffering between input and picture | frame rate can drop or stutter when the CPU is the limit; many DirectX 12 and Vulkan games manage their own queue (not verified here), so the effect varies |
| Shader disk cache maximum size | `0x00AC8497` | `0xFFFFFFFF`, the header's maximum (default `0x4000`) | the driver stops throwing compiled shaders away to stay under a limit, so games do not recompile them | unbounded disk use of the shader cache; whether it removes stutter depends on the game |

Not included: **Low Latency Mode** (its id is not in the public header, so it is unverified and nothing is written for it); any shader cache value in megabytes (the header does not state the unit).
Importing a profile changes nothing outside these settings (merge import, all in the Base Profile), and Mesura backs up the user's other NVIDIA profiles before every import. Reversing the gaming profile is the
"Undo gaming extras" choice, which stores the three defaults explicitly; the backup restores everything else. None of this was imported into a driver (no NVIDIA GPU was available); the effect on frame time or
input lag is not measured and not claimed.

## What the backup and its restore carry (2026-12-12)

Checked against Mesura's code and NVIDIA Profile Inspector's source (`DrsImportService`), not on an NVIDIA GPU. The behaviour is unchanged. The source is the same at the tags of the three releases Mesura accepts (3.0.2.1, 3.0.2.2, 3.0.2.3) and on master; the released executables haven't been run on a driver.

**The backup.** `-exportCustomized` holds every user-created profile and every NVIDIA profile in which the user set a value, game profiles included. Each comes with its programs and only the values the user set. The Base Profile is in it only when the user set something there.

**The restore.** The restore merge-imports that file unfiltered, then checks every backed-up value by read-back:
- A game's own values come back, including its power management mode or maximum pre-rendered frames if the user had set them.
- A profile the driver install removed is created again by NVIDIA Profile Inspector, with its programs.

This puts back the user's own state from before the driver step. It isn't a per-game setting Mesura chooses. Mesura's own profiles above are Base Profile only.

**One limit:** a value the user changes while the setup waits for the driver goes back to its value at backup time.

A second limit stood here until 2026-12-12: the restore imported the backup file from the setup's folder as found, so a file replaced in between was imported. It is fixed; the next section says how.

## Where the backup is kept and how it is checked (2026-12-12)

What is put back is still exactly what was exported: every profile, program and setting id in it, game profiles and their power management mode and maximum pre-rendered frames included. Nothing is filtered. What changed is where the file comes from and what is checked before NVIDIA Profile Inspector is started.

**The export.** With Mesura running as administrator, NVIDIA Profile Inspector runs elevated from a folder only administrators can change: its own Program Files install, or a verified copy of it (`docs/security.md`). The user-token route isn't used for the backup, because the file it writes lands in a folder the user's programs can change. Without administrator rights there is no backup, and the driver step doesn't run.

**Where it is kept.** `%ProgramData%\MesuraTools\nvidia-backups\<run>\` (`ProtectedNvidiaBackups`):
- `profiles.nip`: the exported bytes, unchanged.
- `integrity.json`: schema 1, the run's id, the length and the SHA-256 of `profiles.nip`.

`MesuraTools` has an explicit access list that doesn't inherit: SYSTEM and Administrators full control, Users read only. Both files are written new, read back and checked before the backup step says it is done. If any of that fails, the run's folder is removed and the step fails: no restorable backup is left behind.

**What the restore checks, in order, before anything starts.** Any failure stops the restore with its reason, and NVIDIA Profile Inspector isn't started:
1. Mesura runs as administrator.
2. No folder from the drive down to the run's folder is a link (junction or symbolic link), and none can be changed by a program running as the user (`ProgramFolderTrust`).
3. Neither file is a link. Each is owned by SYSTEM, Administrators or TrustedInstaller, and no one else may write, delete, change its permissions or take it over (`ProgramFolderTrust.FileWhy`).
4. The record is well formed, of schema 1 and for this run.
5. The file's length and SHA-256 match the record. The file is read once, with writers blocked.

**The import.** It reads only the bytes that passed. Those bytes, with their length and SHA-256, go to the import. The file is copied once more into a new protected folder, with writers blocked, and hashed while it is copied. If the copy isn't the checked file, it is deleted and nothing starts. NVIDIA Profile Inspector reads that copy and nothing else. The read-back check compares the driver with the checked bytes, as before (`NipFile.Missing`).

**The refusals.** Activity shows each one in English or Russian:

| Activity says | When |
|---|---|
| not kept: no place only administrators can change was available | the protected copy couldn't be made; the driver step doesn't run |
| not put back: the kept backup didn't match its integrity check | the file or its record was replaced, changed, damaged or removed, or its folder or file could be changed by a user's program |
| not put back automatically: an earlier Mesura made this backup without an integrity check | a setup started before this change (see "Putting a backup back by hand") |
| not put back: Mesura isn't running as administrator | the restore needs administrator rights to check the copy |

With every refusal the driver profiles stay as they are: nothing is partly imported, and nothing falls back to the copy in the setup's folder. A backup from an earlier Mesura is never moved into the protected folder, and its file is left where it is.

**After a restart** the protected copy is still there, and the restore checks it the same way.

**Tests.** `ProtectedNvidiaBackupsTests` and the backup and restore tests in `SetupWorkflowRunnerTests` run with a stand-in for NVIDIA Profile Inspector. `NvidiaProfileInspectorLaunchTests` cover the checked import copy and the administrator-only export. `NvidiaElevatedRealWindowsTests` run only elevated, in the Sandbox scenario `nvpi-elevated`. They check that a program running as the user can't change or replace the real protected copy. The list is in `docs/research/mesura-1.0.0-graphics/mesura-1.0.0-nvidia-backup-integrity-report-2026-12-12.md`.

The boundary with the 1.0 graphics work is in `docs/graphics-1.0.md` §8.1.
