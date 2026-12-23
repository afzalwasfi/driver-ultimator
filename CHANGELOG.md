# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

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

[Unreleased]: https://github.com/afzalwasfi/driver-ultimator/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/afzalwasfi/driver-ultimator/releases/tag/v1.0.0
