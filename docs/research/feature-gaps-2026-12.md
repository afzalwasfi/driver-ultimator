# Feature gaps against official driver tools (December 2026)

How Driver Ultimator compares with the PC makers' own updaters, the chip makers' updaters, Windows Update, one well-known community tool and fwupd, and what to build next. Findings about other tools come from their public documentation, support articles and project pages. Where a public source did not settle a point, the text says so. Findings about Driver Ultimator come from reading `src/` at commit `14f4a1c`.

## Summary

- **BitLocker is the one real safety gap.** Driver Ultimator does nothing about BitLocker itself: there is no `manage-bde`, `Suspend-BitLocker` or `Win32_EncryptableVolume` call anywhere in `src/`. Whether a BIOS update asks for the recovery key on the next start depends entirely on the vendor package's own command line. Dell's and HP's own tools suspend BitLocker before a BIOS update. Driver Ultimator should do this too, warn the user before it starts, and say plainly when protection stays suspended until a restart.
- Driver Ultimator is already ahead of most consumer tools on source hygiene: official catalogs only, a checksum and Authenticode signer check before anything runs, firmware never pre-selected, a restore point, and no telemetry.
- The biggest gaps after BitLocker are pre-flight checks (mains power, a pending restart), undoing a single driver, update urgency, and a scheduled check that only notifies.

## Comparison

"DU" is Driver Ultimator. "Not confirmed" means no public source settled the point.

| Tool | Sources | Restore and rollback | Signature and hash checks | BIOS and BitLocker | Scheduling and notifications | Enterprise: CLI, policy, offline | UX worth learning from |
| --- | --- | --- | --- | --- | --- | --- | --- |
| **Driver Ultimator** | HP, Dell and Lenovo catalogs, NVIDIA, Microsoft Update Catalog (fallback); fwupd/LVFS, ubuntu-drivers, distro packages | System Restore point before a batch (skipped and reported if Windows' 24-hour limit applies). No per-driver backup or rollback | Vendor checksum (SHA-256/SHA-1/MD5) and expected Authenticode signer for `.exe`, `.cab`, `.msi` | Firmware listed last and never pre-selected. **No BitLocker handling of its own**; relies on the vendor package. No mains power check | None: run by hand (`--autoscan` only) | No headless install. Find drivers saves verified packages to a folder but cannot install from it | Per-offer "other sources" detail, release notes link, safe install order, plain errors |
| **HP Image Assistant (HPIA)** | HP reference catalog (the same one DU reads), SoftPaqs | Not a restore tool; it compares the PC against a reference image | SoftPaq signature and catalog checks | BIOS is a category (`/Category:BIOS`). HP's BIOS SoftPaq command in the catalog is `HpFirmwareUpdRec.exe -r -b -s`, where `-b` suspends BitLocker | None of its own: run from a task sequence or script | Full CLI: `/Operation:Analyze /Category /Selection /Action:Install /Silent /ReportFolder`; offline SoftPaq folders; HTML/JSON reports; BIOS password file | The report: what was checked, what's out of date, what was installed, in a file an admin can keep |
| **HP Support Assistant** | HP consumer catalog | Not confirmed | HP-signed packages | Installs HP BIOS SoftPaqs (same `-b` flag) | Tray app, background checks, notifications | None for admins | Simple "updates available" notification. Also carries HP marketing and warranty messages (see "Don't copy") |
| **Dell Command \| Update (DCU)** | Dell catalog (CatalogPC.cab), or a custom catalog from Dell Repository Manager | Advanced Driver Restore reinstalls a full driver set for the model | Dell-signed Dell Update Packages | Dell documents that DCU "contain[s] integrated logic that automatically suspends BitLocker before applying the update" (KB 000216539). `-autoSuspendBitLocker` CLI switch; BIOS updates are skipped when it is disabled. Protection stays suspended until the user restarts | Built-in weekly or monthly schedule, notifications | `dcu-cli /scan /applyUpdates -updateType -updateSeverity -reboot`; custom catalog location; policies; encrypted BIOS password | Severity filter (security, critical, recommended, optional); update type filter |
| **Dell SupportAssist** | Dell catalog | Not confirmed | Dell-signed packages | Same Dell BIOS packages | Scheduled scans, notifications, hardware diagnostics | Consumer tool; Dell account and telemetry tie-ins | Diagnostics next to updates. Upsell to paid support (see "Don't copy") |
| **Lenovo System Update** | Lenovo per-machine-type catalogs (the ones DU reads) | Not confirmed | Lenovo packages carry detection rules and hashes | Installs BIOS with Lenovo's own command, for example `winuptp.exe -r` in DU's fixture. Whether the Lenovo tool or `winuptp` suspends BitLocker is **not confirmed** by any public Lenovo source found | Scheduler and notification settings, controlled through registry or policy | `tvsu.exe /CM -search -action INSTALL -repository`; works against a local repository | Search scope: critical, recommended, all |
| **Lenovo Update Retriever and Thin Installer** | Lenovo catalogs, copied to a local or network repository | Not confirmed | As above | As above | Admin-driven | Update Retriever builds an offline repository; Thin Installer runs from it without being installed | The repository model: download once, install on many PCs, including offline ones |
| **Lenovo Vantage (consumer and Commercial)** | Lenovo catalogs | Not confirmed | As above | As above | Background checks, notifications; Commercial Vantage has admin policies | Commercial Vantage: policy templates | Consumer Vantage also carries offers and promotions (see "Don't copy") |
| **Intel Driver & Support Assistant (DSA)** | Intel Download Center, Intel devices only | None | Intel-signed packages | Not applicable (no BIOS) | Service checks once every 24 hours; notifications Weekly, Daily (default), Immediately or Never; snooze or hide a single update | None | Snooze or hide one update. Also a browser-based UI and an opt-in data program (see "Don't copy") |
| **AMD Software auto-detect** | AMD's own servers, Radeon graphics and Ryzen chipset | Factory reset option for a clean graphics install | AMD-signed packages | Not applicable | AMD Software checks for updates afterwards | None worth copying | Detects the hardware and picks the right package in one step |
| **Snappy Driver Installer Origin (SDIO)** | Community driver packs, distributed by torrent | Offers a restore point; a separate tool backs up drivers | Ranks drivers by match and signature; the backup tool checks certificate chains | Not applicable | None | Portable, fully offline, scripting engine | Very fast offline matching. Third-party packs are exactly what DU avoids |
| **Windows Update, optional driver updates** | Drivers that PC makers and chip makers submit to Microsoft | Device Manager "Roll Back Driver" when the previous driver is still in the driver store | Microsoft-signed | UEFI capsules through Windows. Dell notes Windows Update does not suspend BitLocker when certain PCR bindings are used (KB 000216539); Microsoft says capsule updates are blocked when BitLocker is not bound to PCR7 | Automatic; optional drivers listed under Settings > Windows Update > Advanced options > Optional updates | Group Policy to exclude drivers; driver update approval in Windows Update for Business | Optional drivers are never installed without a click |
| **fwupd and GNOME Firmware (Linux)** | LVFS, vendor-signed | GNOME Firmware and `fwupdmgr` can reinstall or downgrade where the vendor allows | Signed LVFS metadata and checksums | Warns "Full Disk Encryption Detected... ensure you have the volume recovery key before continuing"; checks battery and mains power for devices that need it | `fwupd-refresh` timer refreshes metadata; GNOME Software notifies | `fwupdmgr` CLI, local `.cab` install, custom remotes and mirrors | Release history per device; the plain recovery key warning |

## Driver Ultimator and BitLocker

**Finding:** nothing in `src/DriverUltimator.Core/Platform/Windows/` or `src/DriverUltimator.Core/Engine/` detects, suspends or reports on BitLocker. The install path for a BIOS offer is `InstallCoordinator.InstallAsync` (restore point, then `InstallOrder.Sort` puts firmware last) followed by `WindowsDriverInstaller.InstallAsync`, which runs the vendor's command unchanged. Whether the recovery key is needed on the next start therefore depends on the vendor:

| Source | What DU runs for a BIOS update | BitLocker outcome |
| --- | --- | --- |
| HP | The catalog's `SilentInstall`, for example `"HpFirmwareUpdRec.exe" -r -b -s` (`tests/DriverUltimator.Tests/Fixtures/windows/hp-ref-83b2-excerpt.xml:151`) | Suspended by HP's `-b`, as long as HP's catalog keeps including it. DU does not check that it does |
| Dell | The Dell Update Package with `/s /l=<log>` (`InstallCommands.DellArguments`) | Dell's public KB credits the suspend logic to Dell Command Update and Dell Update. Whether a Dell BIOS package run on its own always does the same was not confirmed |
| Lenovo | Lenovo's command, for example `%PACKAGEPATH%\winuptp.exe -r` (`Fixtures/search/lenovo-n24uj43w_2_.xml:16`) | Not confirmed. No public Lenovo source found says `winuptp` suspends BitLocker |
| Microsoft Update Catalog firmware | An INF capsule through `pnputil /add-driver /install` (`InstallCommands.PnpUtilArguments`) | Left to Windows' firmware update platform, which Dell says does not suspend BitLocker when certain PCR bindings are used |
| fwupd (Linux) | `fwupdmgr update -y --no-reboot-check <id>` (`Sources/Linux/FwupdSource.cs:102`) | `-y` answers yes to fwupd's "Full Disk Encryption Detected" prompt, so its recovery key warning is never shown. This matters on dual-boot PCs with BitLocker and on TPM-bound LUKS |

Three more problems follow from this:

1. **The user is never warned.** Windows 11 turns on Device Encryption by default on many laptops, and home users often don't know where their recovery key is. Vendor tools and fwupd say "have your recovery key"; DU says nothing.
2. **Protection can stay suspended.** When HP's or Dell's package suspends BitLocker and the user chooses not to restart, protection stays off until the next restart (Dell calls this expected). DU shows "Restart now" but doesn't say that disk protection is paused until then.
3. **No mains power check.** Firmware flashers usually refuse to run on battery, and their exit codes appear in DU as a generic failure.

This is gap 1 below.

## The 10 highest-value gaps

Ranked by user value against effort. Effort: S is under a day, M is a few days, L is a week or more.

### 1. BitLocker pre-flight for BIOS and firmware (value: very high, effort: M)

Before any selected offer with `IsFirmware` whose category is BIOS or system firmware (and for Microsoft Update Catalog firmware rows):

- Read the OS volume's protection status from WMI `root\cimv2\Security\MicrosoftVolumeEncryption`, `Win32_EncryptableVolume.GetProtectionStatus` (needs admin, which installs already require).
- If protection is on, ask first: "BitLocker protects this PC. The BIOS update will pause it until the next restart. Make sure you can get your recovery key (for example from your Microsoft account) before you continue." Offer Continue and Skip firmware.
- Suspend for one restart with `Win32_EncryptableVolume.DisableKeyProtectors(1)` (the WMI form of `Suspend-BitLocker -RebootCount 1`). Doing this ourselves is harmless when the vendor package also suspends, and covers Lenovo, Dell packages run on their own and capsules. Log the result.
- After the batch, if protection is suspended, the restart banner says "Disk protection (BitLocker) stays paused until you restart."
- Linux: stop auto-accepting the encryption prompt. Before running `fwupdmgr update` for a `uefi_capsule` device, show fwupd's own warning text in DU's confirmation. Keep `-y` only after the user has confirmed.

Files: new `src/DriverUltimator.Core/Platform/Windows/WindowsBitLockerService.cs`; a new `IDiskEncryptionGuard` in `src/DriverUltimator.Core/Abstractions/Interfaces.cs`; `src/DriverUltimator.Core/Engine/InstallCoordinator.cs` (call before the first firmware offer, after the restore point); `src/DriverUltimator.Core/Platform/PlatformServices.cs`, `WindowsPlatform.cs`, `LinuxPlatform.cs`, `DemoPlatform.cs` (wire up; demo returns "not encrypted"); `src/DriverUltimator.Core/Sources/Linux/FwupdSource.cs` and `FwupdParser.cs` (flag UEFI capsule devices); `src/DriverUltimator.App/ViewModels/MainViewModel.cs` and `Views/MainWindow.axaml` (confirmation and restart banner text). Tests: a fake guard in `tests/DriverUltimator.Tests/Engine/`.

### 2. Mains power check before firmware (value: high, effort: S)

Before any firmware offer runs, check `GetSystemPowerStatus` on Windows and `/sys/class/power_supply/*/online` and `capacity` on Linux. On battery: hold the firmware offers with "Plug in your PC to install firmware updates", and install the drivers anyway. This matches fwupd's battery checks and turns a vendor flasher's opaque refusal into a clear next action.

Files: new `src/DriverUltimator.Core/Platform/Windows/WindowsPowerStatus.cs` and `Platform/Linux/LinuxPowerStatus.cs`; `Abstractions/Interfaces.cs` (`IPowerStatus`); `Engine/InstallCoordinator.cs`; platform wiring as in gap 1.

### 3. Pending restart check (value: high, effort: S)

Vendor installers often fail or roll back when Windows already has a restart pending. Before a batch, read `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending`, `...\WindowsUpdate\Auto Update\RebootRequired` and `PendingFileRenameOperations`. If any is set: "Windows is waiting to restart. Restart first, then install." Offer Install anyway. On Linux the installer already reads `/run/reboot-required`; show it before the batch as well.

Files: new `src/DriverUltimator.Core/Platform/Windows/WindowsPendingRestart.cs`; `Abstractions/Interfaces.cs`; `Engine/InstallCoordinator.cs` or `App/ViewModels/MainViewModel.cs` (pre-flight message).

### 4. Back up and roll back a single driver (value: high, effort: M)

A restore point is all or nothing and Windows skips it within 24 hours of the last one. Before replacing a device's driver, run `pnputil /export-driver <oem#.inf> <backup dir>` for its current third-party INF. After installs, a finished row offers "Undo", which runs `pnputil /add-driver <backup>\*.inf /install`. Prune backups older than 90 days. Device Manager's Roll Back Driver and DCU's Advanced Driver Restore show users expect this.

Files: `src/DriverUltimator.Core/Models/DeviceInfo.cs` (add `InfName`; `DeviceMapper.cs` already reads it at line 97); `Platform/Windows/InstallCommands.cs` (export arguments); `Platform/Windows/WindowsDriverInstaller.cs` (export before INF and vendor installs); new `Engine/DriverBackup.cs`; `Infrastructure/AppPaths.cs` (backup folder); `App/ViewModels/ListItems.cs` and `Views/MainWindow.axaml` (Undo).

### 5. Show update urgency (value: medium-high, effort: S-M)

The catalogs already say how urgent an update is: HP's `ReleaseType` (Critical, Recommended, Routine), Dell's criticality (Urgent, Recommended, Optional) and Lenovo's severity. DU drops this. Add `DriverOffer.Importance`, show a "Critical" or "Security" tag on the row, and sort critical updates first in each group. Never pre-select firmware because of it. DCU's `-updateSeverity` and Lenovo's critical/recommended scope show admins rely on it.

Files: `src/DriverUltimator.Core/Models/DriverOffer.cs`; `Sources/Windows/HpReferenceCatalog.cs`, `DellCatalog.cs`, `LenovoCatalog.cs` (parse it; add fixture tests); `App/ViewModels/ListItems.cs`; `Views/MainWindow.axaml`.

### 6. A scheduled check that only notifies (value: medium-high, effort: M)

An optional setting, off by default: "Check for driver updates every week." On Windows it registers a per-user Task Scheduler task (`schtasks /create /sc weekly`) that runs `DriverUltimator.exe --check --notify`. That run scans without a window and shows one notification ("3 driver updates are available") that opens the app. On Linux it uses a systemd user timer and `notify-send`. It never downloads or installs, so Product Principle 2 holds. Intel DSA's frequency choices (weekly, daily, never) are a good model; its always-on service is not.

Files: `src/DriverUltimator.App/AppOptions.cs`, `Program.cs` (new flags); new `App/Services/ScheduledCheck.cs`; `App/Settings/AppSettings.cs`; `installer/DriverUltimator.iss` (remove the task on uninstall); `packaging/linux/` (timer unit).

### 7. Headless command line for the small-office admin (value: medium, effort: M)

`DriverUltimator.exe --scan --json <file>` writes the scan result. `--install missing|updates|critical [--include-firmware] [--no-restore-point] [--log <file>]` installs without a window and returns documented exit codes (0 done, 1 some failed, 3010 restart needed). The same `ScanEngine` and `InstallCoordinator` run underneath, with the same checks. This covers the HPIA, `dcu-cli` and `tvsu /CM` use case without policies or a server.

Files: `src/DriverUltimator.App/AppOptions.cs`; `Program.cs`; new `App/Services/HeadlessRunner.cs`; `README.md` (command-line table).

### 8. Hide or snooze an update (value: medium, effort: S)

Right-click or expand a row and choose "Hide this update" (until a newer version appears) or "Remind me in 30 days". Store the offer's package key and version in settings; "Show hidden updates (2)" brings them back. Intel DSA and Windows Update both offer this. It stops a known-bad driver from being offered every scan.

Files: `src/DriverUltimator.App/Settings/AppSettings.cs`; `App/ViewModels/MainViewModel.cs` and `ListItems.cs`; `Views/MainWindow.axaml`. Reuse `InstallCoordinator.PackageKey` for the key.

### 9. Install from a saved Find drivers folder (value: medium, effort: M-L)

Find drivers already saves verified packages. Also write a `manifest.json` (offer, install spec, checksum, expected signer, target model and Windows version). On the target PC, "Install from folder" or `--install-from <folder>` checks the model matches, verifies every file again, and installs through `InstallCoordinator`. This is the Update Retriever and Thin Installer model, and HPIA's offline mode, for the "PC that isn't online" job PRODUCT.md already names.

Files: `src/DriverUltimator.Core/Search/` (the saver writes the manifest); new `Engine/OfflineRepository.cs`; `App/ViewModels/FindViewModel.cs` and `Views/FindView.axaml`; `App/AppOptions.cs`.

### 10. Install history and a saveable report (value: medium, effort: S-M)

Keep a history of each batch (date, device, old and new version, source, checksum result, signer, exit code, restart needed) and offer "Save report" as HTML or JSON. HPIA's report is what admins keep for their records, and it makes Product Principle 3 (say plainly what was checked) visible after the window closes.

Files: new `src/DriverUltimator.Core/Engine/InstallReport.cs`; `Engine/InstallCoordinator.cs` (return the details already logged at line 60 as data); `Infrastructure/AppPaths.cs`; `App/ViewModels/MainViewModel.cs`.

### Next in line

- **BIOS password support:** Dell exit code 7 currently says to use Dell's tool. DCU and HPIA accept a BIOS password; for DU's users this is rare. Skip unless asked for.
- **Hand-off to the official updater:** when the PC has Intel or AMD graphics and no catalog offers a newer driver, link to Intel DSA or AMD Software with one line of explanation (the README FAQ already says this).
- **Metered connection notice** before large downloads (NVIDIA packages run past 600 MB).

## Things to deliberately not copy

- **Third-party driver packs and torrent distribution** (SDIO). They break the "official sources only, verified" promise, however good the matching is.
- **Upsells, offers, warranty and paid-support marketing** inside the updater (HP Support Assistant, Dell SupportAssist, consumer Lenovo Vantage).
- **Telemetry, data programs or an account** as a condition or a default (SupportAssist's Dell account ties, Intel's Computing Improvement Program).
- **Always-on services and frequent background scans** (Intel DSA's service, which users report checking hourly). A scheduled task that runs and exits is enough.
- **A browser-based local UI** (Intel DSA). It adds a local web server and confuses users about what is running where.
- **Installing in the background without a click** (Windows Update's automatic drivers, auto-update modes in vendor tools). Optional updates in Windows Update get this right: nothing installs until chosen.
- **Pre-selecting BIOS or firmware because it is marked critical.** Show the urgency, keep firmware opt-in.
- **Letting packages restart the PC on their own.** Lenovo's BIOS command in DU's fixture carries `-r`; check what that flag does, and prefer DU's own "Restart now" after the batch so no install is cut off.
- **Beta or preview driver channels by default** (AMD's optional drivers and similar). Stable only, unless the user asks.
- **Fear-driven counts and scores** ("37 problems found"), common in commercial driver updaters. Say what was found, plainly.
- **"Clean install" or factory-reset style installs as a default** (AMD's factory reset wipes settings). Leave that to the vendor's own tool.

## Sources

- Dell, "BIOS Update Through Windows Update Fails on Computers with a Discrete GPU", KB 000216539: https://www.dell.com/support/kbdoc/en-us/000216539
- Dell, "Updating the BIOS on Dell Computers With BitLocker Enabled", SLN153694: https://www.dell.com/support/article/SLN153694/en
- Dell Command | Update 5.x guides: https://www.dell.com/support/manuals/en-us/command-update/dcu_rg/dell-command-update
- Dell community, BitLocker suspended by a DCU BIOS update until restart: https://www.dell.com/community/en/conversations/latitude/bitlocker-suspended-by-dell-command-bios-update/647f9cbcf4ccf8a8de0e7548
- HP Developers, BIOS updates how-to (HPBIOSUPDREC and `-BitLocker`): https://developers.hp.com/node/41531
- HP community, HPIA silent BIOS install command lines: https://h30434.www3.hp.com/t5/Commercial-PC-Software/Use-HP-Image-Assistant-in-silent-mode-to-update-BIOS-on-a/m-p/6709968
- Lenovo, System Update Suite and administrator tools: https://smartsupport.lenovo.com/solutions/HT037099 and https://lenovo.com/us/en/software/thin-installer
- Intel, change DSA notification frequency: https://intel.com/content/www/us/en/support/articles/000094270.html
- Snappy Driver Installer Origin: https://www.glenn.delahoy.com/snappy-driver-installer-origin/
- fwupd wiki, "Full Disk Encryption Detected": https://github.com/fwupd/fwupd/wiki/Full-Disk-Encryption-Detected
- Microsoft, validating Windows UEFI firmware update platform functionality: https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/validating-windows-uefi-firmware-update-platform-functionality
- Microsoft Support, updating drivers and Device Manager rollback: https://support.microsoft.com/en-us/help/4028443
