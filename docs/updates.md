# Updates (0.3)

How Mesura finds, downloads, verifies and installs a newer version, why the update can be trusted, and what is still outside the repository.

## What the user sees

1. **At start**, five seconds after the window opens, Mesura asks the update server in the background (12 s limit, one request pair). It never delays the
   window. Switch it off in Settings > Updates.
2. **If something is newer**, a card appears at the bottom of the sidebar ("Version 0.3.1 is available"). Click it: the dialog shows the release notes in the
   app's language, the size, and three choices: **Install and restart**, **Remind me tomorrow**, **Skip this version** (a newer one is offered again).
3. **Install and restart** downloads with a progress bar and checks the package. Then one confirmation ("Mesura closes, installs 0.3.1 and opens again"), and
   Mesura closes. A small updater runs the installer and starts Mesura again, which says "Updated to 0.3.1" once.
4. **If the check or the download fails,** nothing is installed. **If the installation fails,** Windows Installer is meant to put the previous version back; it did in the failures tried in Windows Sandbox, on no real PC yet. Mesura says what happened in a sentence (technical details behind a disclosure, the installer's
   own log in `%LOCALAPPDATA%\Mesura\updates\update-install.log`).

Nothing is downloaded or installed without a click. Settings > Updates also has **Check now** and the channel (Stable, Preview).

## Where updates come from

| What | Where |
|---|---|
| Stable manifest | `https://github.com/Ayzee287/Mesura/releases/latest/download/update-stable.json` and `.sig` (assets of the newest non-pre-release) |
| Preview manifest | `https://github.com/Ayzee287/Mesura/releases/download/preview/update-preview.json` and `.sig` (assets of a rolling pre-release tagged `preview`) |
| Package | the `Mesura-<version>-x64.msi` asset of the same release; its URL is inside the signed manifest |
| Test source | `MESURA_UPDATE_BASE=http://127.0.0.1:8099` serves `update-<channel>.json` flat from that base (only https or loopback is accepted) |

The host is not trusted (see below), so a mirror, a proxy or another host would work the same.

## Channels: what each one reads and offers (product quality, Phase 3; audit spec 02)

| Channel in Settings | Reads | Offers |
|---|---|---|
| Stable | `update-stable.json` only | Stable releases only. A preview build on Stable is told "a preview, newer than the latest Stable release" instead of "up to date", and gets the next finished release once it is newer |
| Preview | `update-stable.json` **and** `update-preview.json`, in parallel | the newer of the two; Stable when they name the same version. The card and dialog say which channel the offered release belongs to ("Stable release") |

- Each manifest is judged under the channel it is signed for, so a preview manifest is never accepted as Stable and a Stable one never as preview.
- One feed that is missing, unreachable or refused never blocks or weakens the other; it is written to the session log. If both fail, the more telling failure is shown.
- **Replay marks are per channel** (`UpdateHighestSequenceStable`, `UpdateHighestSequencePreview` in `app-settings.json`; MQ-10). The single mark of 1.0.0 and
  earlier (`UpdateHighestSequence`) starts the selected channel's mark once and is then left as it was. Limit: a copy that was on Preview, accepted a preview
  manifest and then switched to Stable before updating starts its Stable mark too high, so an older Stable manifest is refused until one signed later is
  published (that was every check's behaviour before; it is never a downgrade).
- "Skip this version" on a preview never hides a Stable release; "Remind me later" applies to whatever is offered.
- Switching from Preview to Stable while a preview is downloading: the download finishes but the preview is not installed; the next check offers what Stable has.
- **Copies from 0.4 to 1.0.0 on Preview read only `update-preview.json`.** The preview manifest must therefore always exist and name the newest release of
  either channel (re-signed when only a Stable release ships). These rules are checked by `mesura-release check` (below).

### Publication rules (`mesura-release check`, `Mesura.Core.Update.ReleaseRules`)

| Rule | What breaks it |
|---|---|
| R1 | `update-preview.json` missing, or naming an older version than the Stable manifest |
| R2 | a candidate preview whose version is not above the current Stable |
| R4 | one version published with two different packages (Stable and Preview, or a candidate against either) |
| R5 | a manifest with fewer than 90 days left before it expires |
| R6 | a candidate whose sequence is not above the manifest it replaces |
| (format) | a channel field that doesn't match the file name, an unparseable version, a pre-release on Stable |

```
dotnet run --project tools\Mesura.ReleaseTool -c Release -- check --stable update-stable.json --preview update-preview.json [--candidate new-update-<channel>.json]
```

Exit 0 when the rules hold; 4 with one `BROKEN …` line per rule broken. `tools\verify-published.ps1` runs it on the two published manifests after its own checks.

## The trust model

The threat is not only a corrupted download. A hash published next to the file on the same server proves nothing if the server is what is attacked. So:

- Every release's manifest is **signed with an ECDSA P-256 key** whose private half is a file kept outside the repository on the release machine
  (`%USERPROFILE%\.mesura-release\update-signing.pk8`). The app carries the public half(s) (`Mesura.Core/Update/UpdateKeys.cs`). A manifest whose signature does
  not verify is thrown away before a byte of it is read as data.
- The manifest carries the **SHA-256 and size** of the installer. The downloaded file must match both, so the file is exactly what the signature vouches for,
  wherever it was fetched from. A mismatch deletes the file.
- The manifest carries its **channel**, an **expiry** date and a **sequence number**. A preview manifest cannot be passed off as stable, an old manifest stops
  working after it expires (default 180 days) and an older manifest than one already accepted is a replay and is refused.
- **The test key (D-105, 2026-12-18).** Update end-to-end runs sign with a separate TEST key, never the production one:
  `%USERPROFILE%\.mesura-test-signing\update-signing-test.pk8` (made once with `mesura-release keygen --kind test --dir <that folder>`; outside every
  repository; it is a test key, so it is neither backed up nor kept secret like the production key). Its public half is `UpdateKeys.Test`, which only a build
  made with `-p:MesuraTestUpdateKey=true` trusts (`tools\publish.ps1 -TestUpdateKey`, `tools\sandbox\make-test-packages.ps1 -TestUpdateKey`); the build the
  installer ships trusts `UpdateKeys.Production` alone, and a test in the Release configuration pins that. A test-key build says so in `build.json`
  (`testUpdateKey`) and `BUILD.txt`, and `tools\make-release.ps1` refuses it. `mesura-release check` (with the `.sig` beside each manifest) and
  `mesura-release verify` without `--pub` accept only a production signature and name a test one; `tools\verify-published.ps1` uses them.
  `tools\e2e-update-stage.ps1` and `tools\e2e-update.ps1` sign with the test key; `e2e-update-stage.ps1 -ProductionKey -ConfirmProductionKey` is the only
  way a test run reads the production key.
- The package URL must be https (or this PC itself, for tests). A pre-release is never offered on the stable channel. A version that is not newer is never offered.
- The updater **verifies again** what was staged (manifest signature, package hash, that the version is newer) before it runs the installer, so a file
  swapped in the download folder between the download and the install is caught.
- **Key rotation:** the app trusts a list of keys. To change keys, publish a release signed by the old key whose app lists the new one too, then retire the old one a
  release later. Losing the private key means every installed copy must be updated by hand once (a new installer carries the new public key).

What this does not give: **Authenticode signing** of `Mesura.exe` and the installer needs a code-signing certificate, which does not exist yet. Windows SmartScreen
will warn about the downloaded installer on a first run, and Smart App Control may block it. The update signature protects updates, not the very first download:
verify the first installer's SHA-256 against the value published with the release.

## How the update is applied

An update is **the new installer package run over the installed one** (a Windows Installer major upgrade). Windows Installer is transactional: if it fails part-way
it is meant to restore the previous version, which is the rollback. The running program is never overwritten by itself.

What has been shown of that (Windows Sandbox, 2026-12-19, for a copy installed for one user and for one installed for all users): a package that fails after its files are written, and Cancel during the install, both left the
previous version complete, byte for byte, registered once; after the failed update Mesura started again and said so. In the Sandbox every program has administrator rights, so the Windows prompt was not part of it. Other ways to
fail (power lost during the install, a full disk, a damaged Windows Installer) were not tried, so a rollback is not promised for them.

1. The app (checked it is not in the middle of a run that changes the PC) starts the updater, then exits. **Per-user install:** it copies `cli\mesura.exe` to
   `%LOCALAPPDATA%\Mesura\updates\run-xxxxxxxx\` and starts that copy as `mesura update apply ...` (no elevation: everything runs with the user's own rights). **All-users install:** it starts the
   *installed* `Program Files\Mesura\cli\mesura.exe update stage ...` (one UAC prompt if the app isn't elevated), which verifies the package and moves it into a folder only administrators can write, and starts
   the updater from there (`docs/security.md` has the steps); nothing from the user's folders is run elevated.
2. The updater waits up to 45 s for the app to exit, verifies the staged files, and runs `msiexec /i <package> /qb! /norestart` with the same scope and folder as
   the installed copy (`ALLUSERS=1`, or `ALLUSERS=2 MSIINSTALLPERUSER=1`; `INSTALLFOLDER=<folder>`).
3. It writes `update-result.json` and starts Mesura again (`--updated-from <old>` on success, `--update-failed` otherwise). The app reads the result, shows it
   and cleans the staging folder (`LastUpdate`). A success is said once, by the version that was installed, and the file is deleted. A failure (since 1.1.0) comes before any offer on the update card and the file stays, so it is
   said again at every start until the user closes the message, clicks Install, Remind me tomorrow or Skip, or this copy is that version or a newer one. Up to 1.0.0 the file was deleted when first shown and the start-up check's offer replaced the message after about five seconds.

A copy that is **not installed** (an unzipped folder, a build folder) cannot replace itself: Install opens the verified installer's wizard instead, which installs
Mesura properly. That is also the migration path from a manual unzip (see `docs/installing.md`).

## Failures and what Mesura does

| Situation | Behaviour |
|---|---|
| No internet, DNS failure | silent at start; "Couldn't reach the update server" on Check now; keeps running |
| Server error, 404 (nothing published), timeout | same, with the matching sentence |
| Signature, channel, replay or package description refused | "didn't pass verification and was ignored"; nothing offered |
| Manifest expired | "The update information is out of date" (no retry hint); nothing offered (MQ-27) |
| Preview: one of the two manifests missing or refused | the other is judged on its own; the problem goes to the session log |
| Disk space short | said before downloading (needs twice the package plus 150 MB) |
| Connection drops mid-download | resumed with an HTTP Range request (3 attempts) |
| Hash or size differs | file deleted, "damaged or isn't the official one" |
| Data folder not writable | "couldn't save the update" |
| Mesura does not close in 45 s | nothing is changed, the app is not restarted |
| All-users install in a folder users can change | the elevated stage is not started; "couldn't start the updater" |
| Manifest expired between the check and "Install" | refused again at apply time |
| UAC declined / installer cancelled / Windows busy | nothing changed; named in the notice |
| Installer fails part-way | Windows Installer shows its error box and waits for OK, then rolls back; old version restarted; notice "The update didn't finish", which stays until the user acts on it |

## Language

Since 1.0 one installer holds English and Russian, and Windows Installer picks the wizard's language. The manifest names that one package. Up to 0.9 there were two packages, and the manifest listed the Russian one
with `"language": "ru"`; the installed Mesura took the one in its own language, or the first. The language you chose **inside Mesura** (Settings > Language) is a separate setting and is never changed by an update.

## Publishing a Preview release (an external step: not done by the build)

Everything is prepared locally; publishing is yours to do and nothing here does it:

1. `powershell -File tools\publish.ps1 -Label rc2`, then `tools\build-installer.ps1` (the FAILTEST packages are for testing only and are **never** published).
2. `powershell -File tools\make-release.ps1 -Channel preview -Url https://github.com/Ayzee287/Mesura/releases/download/preview/Mesura-0.3.0-rc2-x64.msi -NotesEn notes-en.md -NotesRu notes-ru.md`
   writes `update-preview.json`, `update-preview.json.sig` and `SHA256SUMS.txt`.
3. On GitHub (the owner's step): a pre-release tagged `preview` with these assets and exactly these names: `Mesura-0.3.0-rc2-x64.msi`, `SHA256SUMS.txt`, `update-preview.json`, `update-preview.json.sig`.
4. Check what is published, the way the app would, without installing anything: `powershell -File tools\verify-published.ps1 -Channel preview -ExpectVersion 0.3.0-rc2`.
   It also checks both manifests as a pair (rules R1–R6 above). Before uploading, run `mesura-release check` on the files you are about to publish.
5. The end-to-end update from the real source: `tools\e2e-update.ps1 -Old <the rc1 build folder> -New <the published build's folder> -RealSource` installs the previous build per user into a throwaway folder,
   uses the real GitHub address and the Preview channel, drives the window, and cleans up after itself.

Until step 3, `mesura update check --channel preview` says nothing has been published (HTTP 404) and `verify-published.ps1` reports the same: that is the true state, not a fault.

## Publishing a release (owner)

```
powershell -File tools\publish.ps1 -Label rc1          # builds the app and command line, the portable zip
powershell -File tools\build-installer.ps1             # builds the installer (English and Russian in one)
powershell -File tools\make-release.ps1 -Channel preview -Url <https url of the msi> -NotesEn notes-en.md -NotesRu notes-ru.md
```

`make-release.ps1` signs the manifest with the key above and writes `update-<channel>.json`, `.sig` and `SHA256SUMS.txt` beside the installers. To publish: create a GitHub
release (stable: a normal release; preview: the `preview` pre-release), attach the installer, `SHA256SUMS.txt` and the two manifest files with exactly those names. Since 1.0.0 the zip is not attached, so `SHA256SUMS.txt` must not name it.

**When a Stable release ships, re-sign `update-preview.json` to name it** (same version and package, channel `preview`, a higher sequence) and replace it on the
`preview` pre-release, unless a newer preview is already there: copies from 0.4 to 1.0.0 on Preview read only that file (R1). Publishing it is the owner's step.
For 1.0.0 it was done on 2026-12-18 (D-116, P-40).

## Still needs doing outside the repository

- A code-signing certificate (Authenticode) for `Mesura.exe` and the installers, if SmartScreen warnings matter.
