<p align="center"><img src="https://raw.githubusercontent.com/Ayzee287/Mesura/main/docs/images/mesura-logo.png" width="112" alt="Mesura logo"></p>

# Mesura

Mesura sets up and tunes a Windows 10 or 11 PC, and says what it did. It installs your apps, applies a reviewed set of
Windows settings (every change previewed first and recorded; a setting can be put back from Activity, a removed app only if Windows still has its copy), restores your app settings on a fresh install,
and sets up an NVIDIA driver and profile. The window is in English and Russian.

It is free software under the [MIT licence](LICENSE). It is not signed, not affiliated with Microsoft, NVIDIA or any app
it installs, and makes no promise that your games run faster: see [What it does not claim](#what-it-does-not-claim).

## What it does

- **Home** is the start page; **Optimization** is where you choose **Mesura Reference** or **Maximum performance**, look at the plan for *this* PC, then apply it.
  - *Mesura Reference*: everyday Windows with telemetry off, less promotion, ad profiling and nagging, Game Mode, the Balanced Mesura power plan and, for each network adapter it finds, the preset
    for that adapter's maker and kind (29 settings, plus 4 offered unticked, among them removing the promotional apps Windows installs). Without those it removes nothing, and it touches no service or security setting; the network presets change the adapter's own driver
    settings, and the adapter restarts for a few seconds when a value is written.
  - *Maximum performance*: Reference plus fewer optional background functions, the Maximum Performance Mesura power plan and the processor, memory, storage and desktop power settings. It also **removes 19 bundled apps**
    for your account (News, Weather, Solitaire, Clipchamp, Cortana, the Copilot app and others) and **turns off three Windows components** (the legacy Media Player, XPS printing, PowerShell 2.0). Undo registers an app again only where Windows still has its copy; otherwise it comes back from the Store. Each shows its price
    (72 settings, plus 21 offered unticked, among them hardware-accelerated GPU scheduling, which has no confirmed gain, and SmartScreen off, which gives up a protection).
    Graphics driver settings, Radeon Anti-Lag among them, are held back since 1.0.0 and not applied. Settings that do not apply to the PC (no battery, no NVMe, no Radeon, no matching network adapter, Windows Home) are listed under "not on this PC" with the reason and are never written.
  - The lists are on the Optimization page, each setting with what it changes and what it costs; `cli\mesura.exe windows presets` prints the settings applied by default. Neither promises a frame-rate or latency change.
- **Tweaks** has 184 entries in eight groups: 174 settings Mesura can write, 5 it only reads and 5 guides with steps for you. The groups are real performance, gaming, power, privacy, maintenance, convenience, experimental and the removable components. Each entry is a card with a risk label, what it writes, its status, and what is known
  about it (documented by Microsoft, verified, or community-only). Pick any of them one by one, or a collection (Edge
  policies, less data sharing, fewer network discovery protocols, desktop performance and more).
  Two collections are for people who accept the price: *Security protections off* (memory integrity, virtualization-based security, the Spectre and Meltdown mitigations, not starting the hypervisor, SmartScreen, the download mark)
  and *Less in the background* (Store apps in the background, location, Store and driver updates, OneDrive sync, the telemetry service, printing). Neither level applies them (Maximum performance offers two, SmartScreen off and the telemetry service off, unticked), each names what it costs (anti-cheat may refuse to start, lower protection, Hyper-V and WSL stop working), none promises a faster PC, and each can be undone from Activity.
- **Debloat** removes bundled apps for your account, turns off Windows' AI features (Recall, Click to Do, Copilot,
  Paint AI) and the programs that start with Windows. Nothing Windows itself depends on can be removed, and Undo
  registers an app again where Windows still has its copy.
- **BIOS** reads the board, BIOS, boot mode, Secure Boot, TPM, virtualization, memory profile and channels, Resizable BAR and the Intel microcode, and says which few firmware
  settings are worth a look on this PC, with the menu steps for its maker. It changes nothing in the firmware; its one action is Windows' own *restart to firmware*.
- **Graphics** shows your graphics cards and which one games run on, your displays and variable refresh rate, and the graphics settings Mesura knows. Those not yet checked on real hardware are held back and can't be applied.
- **Apps** installs apps through winget (browsers, Steam, Discord, Telegram, AyuGram, Git, runtimes and the like), detecting what is there. One choice for the whole install: Mesura's prepared settings, your own saved ones, or none.
- **Backups** has two tabs. *PC setup* saves a PC's setup (apps, their settings, Windows settings) and runs it again on a new one; it lists the apps you removed with Mesura but removes none on the new PC unless you tick it there; *App settings* exports and restores a short allowlist of app settings (Steam, Brave, Discord, Vencord, Spotify). Mesura recognises which kind a file is.
- **NVIDIA** (when the PC has a GeForce card): looks up the current WHQL driver, prepares it in NVCleanstall
  with the selection you choose (you install NVCleanstall yourself and press Install in it), and imports [Mesura's own driver profile](docs/nvidia-profile.md), backing up and putting
  back your own profiles around the install.
- **Activation** shows the Windows and Office licence state, and installs a product key you own and activates it through
  Windows' own licensing service, with a link to Microsoft's explanation. Mesura doesn't store or log the key and contains no activation workaround.
- **System** shows this PC at a glance (processor, memory, graphics, drives, displays, power, firmware, Windows) and copies or saves the report.
- **Activity** is the history of what Mesura changed, with the exact previous value, and undoes it. Mouse pointers, a product key installed on Activation and `mesura network restore` are not listed there.
- A command line, `cli\mesura.exe`, does the same from a terminal; anything that changes the PC previews by default and
  acts only with `--apply`.

## Install

**With the installer (recommended).** Download `Mesura-<version>-x64.msi` (one installer, English and Russian) from the release, check its SHA-256 against `SHA256SUMS.txt`
(`Get-FileHash .\Mesura-<version>-x64.msi`), and run it. The wizard asks who Mesura is for: **all users of this PC** (recommended and selected; Windows asks for administrator approval) or **only you** (no administrator rights).
Windows SmartScreen may warn, because the installer is not code-signed: *More info*, then *Run anyway*, once you have checked the hash. Mesura then updates itself (see below).
Details, silent install and all-users install: `docs/installing.md`.

**No portable download.** Since 1.0.0 a release has only the installer. A portable copy from before that still checks for updates, and "Install" opens the verified installer.

**Administrator rights depend on the install.** An **all-users** install (`Program Files`, `ALLUSERS=1`) asks Windows for administrator rights as soon as it starts (one Windows prompt, no dialog in front of it; decline it and Mesura keeps running without them and says which changes are skipped; Settings chooses between always asking Windows, a question first, and never), because changes to the whole PC need administrator rights, and has every function.
A **per-user** install ("only for me", and what a silent install does unless told otherwise) lives in your profile, where any program you run could replace `Mesura.exe`, so Mesura never asks for administrator rights from there: functions that need none work, and the
window says which ones are skipped and how to get full access (install for all users). There is no setting to override this. `docs/security.md`.
**Nothing changes until you confirm an Apply, Install, Undo or profile run.**

**Updates.** Mesura checks when it starts (Settings > Updates turns it off; Stable or Preview channel) and offers a new version in the window. It downloads and installs only when you click,
after checking a signature that only the author can make. If the installation fails, Windows Installer is meant to put the previous version back. This held in the failures tried in Windows Sandbox, for a copy installed for one user and for one installed for all users; not every possible failure was tried, and none on a real PC. `docs/updates.md`.

It needs Windows 10 22H2 (64-bit) or Windows 11 and no other software: the .NET runtime is inside `Mesura.exe`. It is developed and tested on Windows 11; on Windows 10 it is expected to work but not tested for each release.

## If Mesura doesn't start

1. Run the installer again and choose *Repair*. `Mesura.exe` needs the `.dll` files beside it, so don't copy it out of its folder; Mesura says so if they are missing. A portable copy from before 1.0.0 needs its **whole** archive unzipped.
2. Windows 11 with **Smart App Control** on blocks unsigned programs it doesn't know; Mesura isn't signed yet. Turn it off in Windows Security > App & browser control > Smart App Control (it cannot be turned back on without resetting Windows), or use a PC where it is off.
3. If Windows blocks the installer: once you have checked its SHA-256, right-click it > Properties > *Unblock*, or answer *More info > Run anyway* in SmartScreen.
4. Download [`tools/diagnose/Diagnose-Mesura.ps1`](https://github.com/Ayzee287/Mesura/blob/v1.1.0/tools/diagnose/Diagnose-Mesura.ps1) and run it in PowerShell from the folder you saved it in: `powershell -ExecutionPolicy Bypass -File .\Diagnose-Mesura.ps1 -Folder "$env:ProgramFiles\Mesura"` (installed only for you: `"$env:LOCALAPPDATA\Programs\Mesura"`). It reads (and changes nothing) and writes `Mesura-diagnostics-<time>.txt` on the Desktop. Send it with the report. Mesura's own start log is `%LOCALAPPDATA%\Mesura\logs\mesura-startup.log`.

Requirements: Windows 10 22H2 (build 19045) or later (64-bit) or Windows 11. No .NET or Visual C++ install is needed. Only the command line checks the Windows version; the installer and the window do not.

## Limits you should know about

- **Little real-PC use.** Most changes were tested only against simulated components and in Windows Sandbox (real Windows, no GPU, virtual network adapter). On real PCs, with version 0.6, both levels were applied as a whole,
  read back and undone on two Windows 11 PCs (one GeForce RTX 3080, one Radeon RX 9070 XT) where part of each level was already in place. **What the levels gained since (Maximum's app removals and Windows components among it) has not been applied as a whole on a real PC.**
  Also run: a full Radeon Anti-Lag write, read-back and undo (one RX 9070 XT, version 0.6; held back since), three network presets applied, read back and undone on one real adapter each (Intel Wi-Fi AX201, Intel Ethernet I225-V without a cable, Realtek 2.5GbE; a later Realtek run failed, cause unknown), and read-only GPU and hardware reports (a Radeon and a GeForce PC). **The Killer Ethernet and Realtek Wi-Fi presets have not been written on a real adapter**.
  Nothing was applied on Windows 10 or on Windows Home, and the NVIDIA driver settings workflow has not been validated on a GeForce card. The preview shows what would be written before anything is: treat the first run as one.
- **The advanced settings and the 14 generic network adapter settings** (see Tweaks) were applied and undone only in Windows Sandbox (the adapter ones on simulated adapters: the Sandbox has no physical adapter); none has run on a real PC. Neither level applies them. The security ones lower protection on purpose and some break things you may use (anti-cheat, Hyper-V, WSL, Windows Sandbox, OneDrive sync, printing); read what each costs before you tick it.
- **The administrator prompt at start** was checked in Windows Sandbox, where it is already elevated, so the Windows prompt itself (accepting and declining it) is confirmed only by the unit tests of its decision table and by the manual steps in `docs/admin-start-0.7.md`.
- **The AMD driver is used through the command line.** The window asks `cli\mesura.exe` for everything that calls AMD's library, so a crash inside it cannot take the window down.
- **Russian Windows.** The Russian interface was checked on an English Windows; a full check on a Russian Windows is not recorded. Boot settings that Windows prints in its display language can read "couldn't check"; Mesura then doesn't change them.
- **Importing app settings.** Close the app, also in the notification area, before you import its settings or undo an import, and keep it closed until the result is shown. If it starts meanwhile, Mesura says that the result isn't confirmed; close the app and apply the settings again. Mesura doesn't watch what the app does to its settings file afterwards. Discord Stable, PTB and Canary share Vencord's settings, so close every one you have open.
- **PC setups saved by 1.0.0 or earlier** can name apps that were never on that PC as removed. This version leaves them installed. Mesura 1.0.0 itself would remove them together with their data, so open such a file here, or save the setup again with this version on the PC it came from. A setup saved by this version removes no app in 1.0.0; 1.0.0 restores its settings, but Mesura Reference comes there without its power plan, Balanced Mesura, except on a Ryzen X3D with two core dies. Services, Windows features, scheduled tasks, power and network values, boot settings, hibernation and memory compression that an older file lists outside a level are applied only when you tick them.
- **Some apps you install by hand.** Vencord (its card says so) and NVCleanstall; Spotify's installer refuses administrator rights, so where every program gets them Mesura leaves it to you.
- **Windows Home** ignores machine policies. Mesura marks those entries "Not for this PC" there instead of writing them.
- **Telemetry:** Mesura reduces what Windows lets you reduce. Windows always sends its *Required* diagnostic data on Home
  and Pro; Edge, Microsoft 365, Store apps, OneDrive and third-party software have their own settings. See the
  [telemetry table](docs/profile-review-2026-10.md#telemetry-what-mesura-controls-and-what-it-cant).
- **Network use:** Mesura itself contacts GitHub for its own updates (at start unless you turn that off, and when you check or install one) and to verify or fetch NVIDIA Profile Inspector when you use it,
  and NVIDIA's public driver lookup (your GPU's device id and Windows build, on NVIDIA PCs only). It has no telemetry and no account. The tools it starts at your request use the
  network as they always do: winget and the installers it runs, NVCleanstall, and Windows' own activation service.
- **Third-party marks:** the small app icons in Apps and Setup are the apps' own marks, used only to show which app is
  meant. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## What it does not claim

No setting in Mesura is claimed to raise your frame rate or lower your latency. Where Microsoft or NVIDIA documents what
a setting does, Mesura says that; where the effect is unmeasured, it says so. Several settings (high-performance power
plan, disabling background functions, Radeon Anti-Lag, the network adapter presets, the GPU's maximum-performance power mode) are standard advice with an unmeasured gain on
current hardware, and each costs something (power, heat, a feature). Hardware-accelerated GPU scheduling is offered but not applied, because no independent test shows a gain. The point of Mesura is that you see exactly what
changes and can put it back, not that any number goes up.

## Build

```
dotnet build Mesura.slnx
dotnet test Mesura.slnx
powershell -File tools\publish.ps1 -Label ''      # a release build into artifacts\current
```

Needs the .NET SDK named in `global.json`. [`docs/build-and-publish.md`](docs/build-and-publish.md) explains the build
folders. The code is split so that `src/Mesura.Core` has no operating-system calls (parsers, models, the catalogs), the
`Platform.Windows` project only reads, and everything that writes lives in `Mesura.Setup.Windows`.

---

## По-русски

Mesura настраивает Windows 10 и 11 и показывает, что именно сделала: ставит приложения, применяет проверенный набор
настроек Windows (каждое изменение сначала показывается и записывается; параметр можно вернуть через «Журнал», удалённое приложение — только если у Windows осталась его копия), возвращает настройки приложений на
новой системе и ставит драйвер NVIDIA с собственным профилем. Интерфейс на русском и английском. Лицензия — MIT, файл не
подписан, прироста кадров программа **не обещает**.

- **Эталон Mesura** — повседневная Windows: телеметрия выключена, меньше рекламы и навязчивых подсказок, игровой режим, план
  питания Balanced Mesura и для каждого найденного сетевого адаптера пресет по его производителю и типу (параметров: 29, ещё 4 предлагаются без галочки, в том числе
  удаление рекламных приложений Windows); без них ничего не удаляется, службы и безопасность не затрагиваются, а пресеты меняют собственные настройки драйвера
  адаптера (при записи адаптер перезапускается на несколько секунд). **Максимальная производительность** — эталон плюс план
  Maximum Performance Mesura, процессор, память, накопители и питание настольного ПК. Этот уровень также **удаляет 19 встроенных приложений**
  для вашей учётной записи (Новости, Погода, Solitaire, Clipchamp, Cortana, Copilot и другие) и **отключает три компонента Windows** (старый
  Media Player, печать XPS, PowerShell 2.0). Отмена возвращает приложение, только если у Windows осталась его копия, иначе его нужно ставить из Store. Цена каждого пункта названа (параметров: 72, ещё 21 предлагаются без галочки, среди них аппаратное
  планирование GPU без подтверждённого прироста и отключение SmartScreen, то есть отказ от защиты). Настройки видеодрайвера, включая
  Radeon Anti-Lag, с версии 1.0.0 в Mesura отключены и не применяются. Неприменимое к этому ПК не записывается и показывается с причиной.
- Нужна Windows 10 22H2 (сборка 19045) или новее либо Windows 11, 64-разрядная. Программа разрабатывается и проверяется на Windows 11; на Windows 10 она должна работать, но не проверяется в каждом выпуске.
- Установка: скачайте `Mesura-<версия>-x64.msi` (один установщик на двух языках), сверьте SHA-256 с `SHA256SUMS.txt` и запустите. Установщик спросит,
  для кого ставить: для всех пользователей ПК (рекомендуется и выбрано, Windows попросит права администратора) или только для вас (права не нужны).
  Архива для запуска без установки нет, начиная с версии 1.0.0.
  SmartScreen может предупредить, что программа не распознана (файл не подписан): «Подробнее» → «Выполнить в любом случае».
  Ничего не меняется, пока вы не подтвердите применение.
- Ограничения: большинство изменений проверено только на имитированных компонентах и в Windows Sandbox. На реальных ПК в версии 0.6 оба уровня целиком применены, прочитаны и
  отменены на двух ПК с Windows 11 (GeForce RTX 3080 и Radeon RX 9070 XT), где часть каждого уровня уже была на месте; **то, что добавлено в уровни
  позже (в том числе удаление приложений и компоненты Windows), на реальном ПК целиком не применялось**. Также проверены полный цикл
  записи, чтения и отмены Radeon Anti-Lag (одна RX 9070 XT, версия 0.6; с тех пор эта запись отключена); три сетевых пресета применены, прочитаны и отменены каждый на одном реальном адаптере (Intel Wi-Fi AX201, Intel Ethernet I225-V без кабеля, Realtek 2.5GbE; более поздний запуск на Realtek завершился ошибкой, причина не установлена); **пресеты Killer Ethernet и Realtek Wi-Fi на реальном адаптере не записывались**; на Windows 10 и Windows Home не применялось ничего; на Windows Home политики помечаются «Не для этого ПК»; применение настроек драйвера NVIDIA пока
  не проверено на видеокарте GeForce; обязательные диагностические данные Windows отключить нельзя — программа
  сокращает только то, что Windows позволяет сократить.
- Если обновление не удалось, Windows Installer должен вернуть прежнюю версию. Так и было в сбоях, испытанных в Windows Sandbox при установке для одного пользователя и для всех; испытаны не все виды сбоев, на реальном ПК — ни один.
- Русский интерфейс проверен на английской Windows; полная проверка на русской Windows не записана. Параметры загрузки, которые Windows выводит на языке интерфейса, могут показываться как «не удалось проверить»; Mesura их тогда не меняет.
- Перед импортом настроек приложения и перед отменой импорта закройте это приложение, в том числе в области уведомлений, и не открывайте его, пока не появится результат. Если оно запустится в это время, Mesura напишет, что результат не подтверждён: закройте приложение и примените настройки ещё раз. Что приложение делает со своим файлом настроек позже, Mesura не отслеживает. У Discord Stable, PTB и Canary настройки Vencord общие, поэтому закройте все, что открыты.
- **Копии ПК, сохранённые версией 1.0.0 или раньше,** могут называть удалёнными приложения, которых на том ПК никогда не было. Эта версия оставляет их установленными. Сама Mesura 1.0.0 удалила бы их вместе с данными, поэтому открывайте такой файл здесь или сохраните копию заново этой версией на том ПК, с которого она снята. Копия, сохранённая этой версией, в 1.0.0 не удаляет ни одного приложения; 1.0.0 восстанавливает её параметры, но «Эталон Mesura» приходит туда без своего плана питания Balanced Mesura, кроме ПК с Ryzen X3D с двумя кристаллами ядер. Службы, компоненты Windows, задачи планировщика, значения питания и сети, параметры загрузки, гибернация и сжатие памяти, которые старый файл перечисляет отдельно от уровня, применяются, только если вы их отметите.
- Некоторые приложения ставите вы сами: Vencord (так написано на его карточке) и NVCleanstall, а также Spotify там, где права администратора получает любая программа: его установщик от них отказывается.
