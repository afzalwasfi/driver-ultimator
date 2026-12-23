# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.2.0] - 2026-12-23

### Added

- Before a BIOS or firmware update, BitLocker is paused for one restart and you are told to have your recovery key ready. If it can't be paused, the firmware is skipped and drivers still install. On Linux, a disk encryption warning is shown before firmware runs.
- `dutool`, a command-line companion for scripts: `scan`, `find` and `download`, with JSON output. It never installs.
- Driver backup core (export the drivers about to be replaced), not yet shown in the app.
- RPM packaging for Fedora and openSUSE (untested on real machines), winget manifests, a privacy document, community files and third-party notices.

### Fixed

- Security: the vendor signer check only accepts the certificate's own name and organisation; cancelled downloads leave no partial files; oversized downloads stop; http links use https; a Lenovo extract command can only run the verified download.
- Installs: vendor restart codes are read as documented; Stop waits for the current driver; a failed restore point no longer stops the batch; firmware and BIOS always go last and are never preselected.
- Scans: Dell DCH packages now match devices and are compared by the driver they install; renamed Dell, HP and Lenovo packages no longer show as duplicates; Lenovo package rules are followed; newer drivers with a lower number (Thunderbolt) are offered; NVIDIA versions compare correctly; disabled devices are no longer "missing".
- Find drivers: a file name could crash Download; Stop, All results and Search for this PC behave correctly; pasted queries are cleaned; later catalog pages are read.
- Logs rotate and no longer contain your account name; Bluetooth device addresses are never sent to the Microsoft Update Catalog.
- Linux: dnf5, zypper and pacman lists are read correctly, pkexec results are honest, settings, logs and cache follow the XDG folders.
- Downloads are smaller: debug symbols are no longer shipped.

## [1.1.0] - 2026-12-23

### Added

- **Find drivers** (Windows): a new page to search for drivers by PC model or model number (HP, Dell and Lenovo catalogs) or by device name or hardware ID (Microsoft Update Catalog), and save the official packages to a folder. **Search for this PC** finds your own model and its Windows version. Saved packages get the same checksum and signature checks as an install, and nothing is installed.
- The header has two tabs, **This PC** and **Find drivers**. Esc leaves Find drivers.

### Fixed

- A scan and a search that need the same vendor catalog at the same moment now download it once instead of colliding.

## [1.0.3] - 2026-12-23

### Changed

- The "up to date" screen is finished: the list panel fits its content instead of filling the window, a "Sources checked" section says in plain words what each source answered, and the administrator banner is hidden when there is nothing to install.
- When a scan finishes, the connector strip's contacts seat left to right, and while installing, each contact changes colour as its driver finishes. Reduce motion turns this off.
- The per-driver progress bar during installs now shows its track, so it reads as a progress bar instead of a stray line.
- Opening settings with the mouse no longer shows a keyboard focus ring on the close button.
- The README has an animated demo recorded from the app itself, and the repository has a social preview image.

## [1.0.2] - 2026-12-23

### Fixed

- Drivers that are already newer than the vendor's package are no longer offered again after every install. HP numbers some drivers inconsistently (its 2022 Wireless Button driver 2.1.17.45138 looks newer than the 2025 driver 2.1.17.7), and Windows keeps the driver with the newer date, so these packages were installed but never used. The scan now compares driver dates the way Windows does before it compares versions.

## [1.0.1] - 2026-12-23

### Fixed

- HP SoftPaqs no longer fail with "could not be unpacked (exit code 1168)". The HP extractor returns 1168 after an extract-only run, so the install now goes on when the package's files were extracted.
- Drivers install in a safe order: chipset and platform drivers first, then graphics, then other devices, with network drivers and firmware last. Audio drivers that depend on the graphics driver no longer get skipped, and a new Wi-Fi or Ethernet driver no longer cuts the connection while other packages are still downloading.
- Downloads wait up to 90 seconds for the network to come back after a network driver restarts the adapter, instead of failing straight away.

## [1.0.0] - 2026-12-23

### Added

- Hardware scan that finds missing drivers, devices on generic fallback drivers and outdated drivers.
- Windows driver sources: the HP, Dell and Lenovo official catalogs, the NVIDIA driver service, and the Microsoft Update Catalog as a fallback that is used only when it has a newer driver.
- Linux driver sources: fwupd/LVFS firmware, ubuntu-drivers, and driver packages from the distribution's package manager.
- Install pipeline that downloads, verifies vendor checksums, checks Authenticode signers on Windows and installs each package silently.
- System Restore point before installing on Windows.
- Firmware and BIOS updates listed as opt-in, never pre-selected.
- Privileged Linux commands run through pkexec.
- Avalonia desktop app with light and dark themes, plus the `--demo`, `--theme`, `--autoscan` and `--screenshot` options.
- Windows installer, Windows portable zip, Linux `.deb` package and AppImage, with SHA-256 checksums.
- CI on Windows and Linux, and an automated release workflow.

[Unreleased]: https://github.com/afzalwasfi/driver-ultimator/compare/v1.2.0...HEAD
[1.2.0]: https://github.com/afzalwasfi/driver-ultimator/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/afzalwasfi/driver-ultimator/compare/v1.0.3...v1.1.0
[1.0.3]: https://github.com/afzalwasfi/driver-ultimator/compare/v1.0.2...v1.0.3
[1.0.2]: https://github.com/afzalwasfi/driver-ultimator/compare/v1.0.1...v1.0.2
[1.0.1]: https://github.com/afzalwasfi/driver-ultimator/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/afzalwasfi/driver-ultimator/releases/tag/v1.0.0
