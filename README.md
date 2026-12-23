<div align="center">

<img src="assets/icon-256.png" width="128" alt="Driver Ultimator icon">

# Driver Ultimator

**Find missing and outdated drivers on Windows and Linux, and install the newest ones straight from the manufacturers.**

[![CI](https://img.shields.io/github/actions/workflow/status/afzalwasfi/driver-ultimator/ci.yml?branch=main&label=CI)](https://github.com/afzalwasfi/driver-ultimator/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/afzalwasfi/driver-ultimator?label=release)](https://github.com/afzalwasfi/driver-ultimator/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/afzalwasfi/driver-ultimator/total)](https://github.com/afzalwasfi/driver-ultimator/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Platform: Windows | Linux](https://img.shields.io/badge/platform-Windows%20%7C%20Linux-0078D4)](#download)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshot-dark.png">
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshot-light.png">
  <img src="docs/screenshot-light.png" alt="Driver Ultimator showing the results of a driver scan" width="900">
</picture>

</div>

Driver Ultimator is a free, open-source driver updater for Windows 10, Windows 11 and Linux. It scans your hardware, finds missing drivers and drivers that have newer versions, downloads them from official sources only, verifies them and installs them for you.

<p align="center">
  <img src="docs/demo.gif" alt="A scan finds three missing drivers and three updates, then five drivers install one after another" width="880">
</p>

## Download

| Platform | Package | Notes |
| --- | --- | --- |
| Windows 10 / 11 (x64) | [Installer (`DriverUltimator-Setup-<version>-win-x64.exe`)](https://github.com/afzalwasfi/driver-ultimator/releases/latest) | Recommended. Installs for your account without administrator rights, and adds a Start menu entry and an uninstaller. |
| Windows 10 / 11 (x64) | [Portable zip (`DriverUltimator-<version>-win-x64-portable.zip`)](https://github.com/afzalwasfi/driver-ultimator/releases/latest) | Unzip and run `DriverUltimator.exe`. Nothing to install. |
| Debian / Ubuntu (x64) | [`.deb` package (`driver-ultimator_<version>_amd64.deb`)](https://github.com/afzalwasfi/driver-ultimator/releases/latest) | Ubuntu 22.04 or newer, Debian 12 or newer. |
| Other x64 Linux | [AppImage (`DriverUltimator-<version>-x86_64.AppImage`)](https://github.com/afzalwasfi/driver-ultimator/releases/latest) | Single file. Make it executable and run it. Needs the usual desktop libraries (X11, fontconfig, ICU, OpenSSL 3), which most desktop distributions already have. |

Every release includes `SHA256SUMS.txt`. Check your download with `sha256sum -c SHA256SUMS.txt --ignore-missing` on Linux, or `Get-FileHash <file>` in PowerShell on Windows.

```bash
# Debian / Ubuntu
sudo apt install ./driver-ultimator_<version>_amd64.deb

# AppImage
chmod +x DriverUltimator-<version>-x86_64.AppImage
./DriverUltimator-<version>-x86_64.AppImage
```

## Features

- **Finds missing drivers:** devices with no driver or a driver problem, and graphics cards running on Windows' basic display driver.
- **Finds outdated drivers:** compares each installed driver with the newest version every official source offers, and picks the newest one.
- **Find drivers for any PC or device (Windows):** search an HP, Dell or Lenovo ThinkPad, ThinkCentre or ThinkStation model by name or number, or any device by name or hardware ID, and save the official packages to a folder. Handy before reinstalling Windows, or for a PC that isn't online.
- **Official sources only:** manufacturer catalogs, NVIDIA, the Microsoft Update Catalog, fwupd/LVFS and your distribution's packages. Never third-party driver-pack sites.
- **Verified before install:** vendor checksums and, on Windows, the Authenticode signer of every installer.
- **Safe by default:** creates a restore point first, never pre-selects firmware or BIOS updates, and one failed install doesn't stop the rest.
- **Silent installs:** runs each vendor's package with its own silent install options, so you don't click through wizards.
- **Cross-platform:** one app for Windows and Linux, with light and dark themes.
- **No telemetry,** no account, no ads.

## Where drivers come from

| Source | Platform | What it covers | How it's verified |
| --- | --- | --- | --- |
| HP official catalog | Windows | Drivers, firmware and BIOS for HP PCs | Checksum from HP's catalog, Authenticode signer |
| Dell official catalog | Windows | Drivers, firmware and BIOS for Dell PCs | Checksum from Dell's catalog, Authenticode signer |
| Lenovo official catalog | Windows | Drivers, firmware and BIOS for Lenovo PCs | Checksum from Lenovo's catalog, Authenticode signer |
| NVIDIA driver service | Windows | GeForce and other NVIDIA graphics drivers | Authenticode signer must be NVIDIA |
| Microsoft Update Catalog | Windows | Any device, searched by hardware ID; picked only when its driver is the newest on offer | Authenticode signer must be Microsoft |
| fwupd / LVFS | Linux | Firmware for supported devices (BIOS/UEFI, SSDs, docks, peripherals) | fwupd checks the LVFS signatures and checksums |
| ubuntu-drivers | Linux (Ubuntu and derivatives) | Proprietary graphics, Wi-Fi and other drivers Ubuntu recommends | APT signature checks |
| Distribution packages | Linux | Driver and firmware packages from your distribution's repositories | Your package manager's signature checks |

**Why not just Windows Update?** Windows Update often lags behind the drivers that PC and chip makers publish themselves. Driver Ultimator asks the manufacturers too, and installs whichever official source has the newest version. The Microsoft Update Catalog wins only when its driver is newer than the manufacturer's, or the manufacturer has none.

## Safety

- **Checksums:** when a vendor's catalog publishes a checksum (SHA-256, SHA-1 or MD5), the download must match it. A mismatch stops that install.
- **Signatures:** on Windows, the Authenticode signature of every downloaded `.exe`, `.cab` and `.msi` is checked, and the signer must match the vendor the source expects.
- **Restore point:** on Windows, a System Restore point is created before anything is installed (you can turn this off in Settings). If Windows doesn't create one, for example because System Protection is off, the app says so and carries on, and the log has the reason.
- **No unofficial sites:** drivers are never downloaded from driver-pack or mirror sites.
- **Firmware and BIOS are opt-in:** they are listed, but never selected for you.
- **Linux:** packages are verified by your package manager, and firmware by fwupd. If Timeshift is installed, a snapshot is taken before anything is installed.

## How to use

1. **Scan:** open Driver Ultimator and choose **Scan now** (or press <kbd>F5</kbd>). It reads your hardware and asks every official source that applies to your PC. A scan usually takes under a minute.
2. **Review:** missing drivers are listed first, then updates. Each row shows the installed version, the newest version, where it comes from and when it was released. Expand a row to see what other sources offered.
3. **Install:** keep the drivers you want ticked and choose **Install N updates** (or press <kbd>Ctrl</kbd>+<kbd>I</kbd>). On Windows, choose **Restart as administrator** first if the app asks. When it's done, choose **Restart now** if any driver needs a restart.

### Find drivers for another PC or a device

On Windows, choose **Find drivers** at the top of the window.

1. **Search:** type a PC model or model number (`EliteBook 840 G5`, `Latitude 7420`, `ThinkPad T480`, `20L5`), or a device name or hardware ID (`Intel AX201`, `PCI\VEN_8086&DEV_9D71`). **Search for this PC** fills in your own model.
2. **Choose:** pick a model to see every driver its maker publishes for it, and choose the Windows version. Device searches list matching packages from the Microsoft Update Catalog.
3. **Download:** tick what you want and choose **Download N drivers**. Packages are saved to `Downloads\Driver Ultimator\<model>` (or a folder you choose) after the same checksum and signature checks as an install. They aren't installed: run them on the PC they're for.

![Find drivers, light](docs/screenshot-find.png)

## Command-line options

| Option | What it does |
| --- | --- |
| `--demo` | Shows sample devices and drivers. Never scans or changes your system. |
| `--theme light` / `--theme dark` | Starts in the light or dark theme. |
| `--autoscan` | Starts a scan as soon as the window opens. |
| `--screenshot <file.png>` | Scans, saves a screenshot of the window to the file and exits. Used with `--demo` to make the images in this README. |

## FAQ

<details>
<summary><b>Why does it need administrator rights?</b></summary>

Windows only lets administrators install drivers and create restore points. Scanning doesn't change anything, so Driver Ultimator opens as your normal user and scans without asking. When you want to install, it shows **Restart as administrator**; Windows asks you to confirm, and the app reopens and scans again with the rights it needs. Setup itself doesn't need administrator rights: it installs for your account by default, and also offers an install for all users.
</details>

<details>
<summary><b>Where does it keep its settings and downloads?</b></summary>

In `%LOCALAPPDATA%\DriverUltimator` on Windows and in `~/.config`, `~/.local/state` and `~/.cache` under `DriverUltimator` on Linux: settings, logs, a catalog cache and the packages it downloaded to install. Uninstalling the app leaves this folder in place, so your settings survive a reinstall. Delete those folders to remove everything.
</details>

<details>
<summary><b>Why does Linux ask for my password?</b></summary>

Driver Ultimator itself runs as your normal user. Each command that changes the system, such as `apt install` or `fwupdmgr update`, runs through `pkexec`, so your desktop shows its standard password prompt, naming the program that is about to run. Nothing runs as root without your approval.
</details>

<details>
<summary><b>Why does a device say "No driver found"?</b></summary>

None of the official sources lists a driver for that device on your machine. Common reasons:

- Your PC's maker doesn't publish a catalog that Driver Ultimator reads. The HP, Dell and Lenovo catalogs are supported; for other brands only NVIDIA and the Microsoft Update Catalog are checked.
- The device works with the driver built into Windows or the Linux kernel, and its maker doesn't offer a separate one.
- The driver is only available through the manufacturer's own website or tool. Check its support page for your model.
</details>

<details>
<summary><b>Why doesn't it offer the newest AMD or Intel graphics driver?</b></summary>

Intel and AMD don't offer public driver catalogs that an app can query. Newer AMD and Intel drivers reach you through your PC maker's catalog (HP, Dell, Lenovo) or the Microsoft Update Catalog. For the very latest version, use Intel's or AMD's own updater.
</details>

<details>
<summary><b>Windows SmartScreen says "Windows protected your PC". Is it safe?</b></summary>

The warning appears because the installer isn't code-signed yet. Check the file against `SHA256SUMS.txt` from the same release, then click **More info** and **Run anyway**. You can also build it yourself from this source code.
</details>

<details>
<summary><b>Does it collect any data?</b></summary>

No. There is no telemetry, no analytics and no account. Driver Ultimator only contacts the vendor catalogs and services listed in [Where drivers come from](#where-drivers-come-from), and the download servers they point to. On Linux, fwupd and your package manager contact their usual servers.
</details>

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). The Windows installer also needs [Inno Setup 6](https://jrsoftware.org/isdl.php). The Linux packages need `dpkg-deb` and `curl`.

```bash
git clone https://github.com/afzalwasfi/driver-ultimator.git
cd driver-ultimator

# Run the tests
dotnet test

# Try the app with sample data
dotnet run --project src/DriverUltimator.App -- --demo
```

Build the release packages:

```powershell
# Windows: tests, installer, portable zip and checksums in dist\
./build.ps1
```

```bash
# Linux: .deb, AppImage and checksums in dist/
bash packaging/linux/build-linux.sh
```

The version comes from `<Version>` in `Directory.Build.props`. Both scripts also take it as an argument (`./build.ps1 -Version 1.2.3`, `bash packaging/linux/build-linux.sh 1.2.3`). The app's product version also records the commit it was built from (`1.2.3+<commit>`), so commit before building a release; `build.ps1` warns about uncommitted changes and adds `.dirty` to the commit.

## Project structure

```text
driver-ultimator/
├── src/
│   ├── DriverUltimator.Core/
│   │   ├── Engine/              Scan engine (newest offer wins) and install pipeline
│   │   ├── Infrastructure/      Downloads with checksum checks, logs, app data folders
│   │   ├── Search/              Find drivers by PC model or device, and save them to a folder
│   │   ├── Sources/Windows/     HP, Dell, Lenovo, NVIDIA, Microsoft Update Catalog
│   │   ├── Sources/Linux/       fwupd, ubuntu-drivers, package managers
│   │   ├── Platform/Windows/    WMI device scan, signatures, installers, restore points
│   │   └── Platform/Linux/      lspci/lsusb/sysfs device scan, pkexec installs, Timeshift snapshots
│   └── DriverUltimator.App/     Avalonia desktop app
├── tests/
│   └── DriverUltimator.Tests/   xUnit v3 tests and real catalog fixtures
├── installer/                   Inno Setup script for the Windows installer
├── packaging/linux/             .deb and AppImage build script, desktop entry
├── assets/                      Icons
├── docs/                        Screenshots, design notes (DESIGN.md), product notes (PRODUCT.md)
├── .github/workflows/           CI and release pipelines
└── build.ps1                    Windows release build
```

## Roadmap

These are plans, not promises:

- More official manufacturer catalogs where a public one exists.
- A code-signed Windows installer.
- RPM packaging for Fedora and openSUSE.
- Arm64 builds.
- Translations.

Ideas and bug reports are welcome in [Issues](https://github.com/afzalwasfi/driver-ultimator/issues). For security problems, see [SECURITY.md](SECURITY.md).

## License

[MIT](LICENSE). The app includes Avalonia, SkiaSharp, the IBM Plex Sans font and other open-source components, credited in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Made by [afzalwasfi](https://github.com/afzalwasfi)
