# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Stack

A desktop app, not a website: C# on .NET 10 with Avalonia 12 (Fluent2 theme) for Windows 10/11 and Linux. "web" above is the nearest platform Impeccable records; there is no iOS or Android app. Shipped as a Windows installer (Inno Setup), a portable zip, a .deb and an AppImage.

## Users

People who want their PC's drivers current without risk or fuss: home users and the person who looks after the family's or a small office's PCs. Typical moments: after a fresh Windows install, when a device misbehaves, or when Windows Update offers only old generic drivers. A second job: fetching the drivers for a particular laptop model, or for one device, before reinstalling Windows or for a PC that isn't online.

## Product Purpose

Driver Ultimator finds missing and outdated drivers and installs the newest official ones, with checks a user can trust. Find drivers searches by PC model or device and saves the official packages to a folder. Success is a PC whose drivers are current, installed from the maker's own catalog, with nothing broken and nothing installed that the user didn't choose.

## Positioning

It asks the makers' own catalogs (HP, Dell, Lenovo, NVIDIA), with the Microsoft Update Catalog only as a fallback, because Windows Update often pushes outdated drivers. It never uses third-party driver-pack sites. Every download is checked against the vendor's checksum and, on Windows, its Authenticode signer before anything runs. Free, open source (MIT), no telemetry, no account, no ads.

## Operating Context

A one-window utility run now and then, mostly on laptops, usually at a desk. Scanning works as a normal user; installing on Windows needs administrator rights (the app offers to restart elevated), on Linux it asks through pkexec. A scan takes under a minute; installs run one driver at a time and can be stopped after the current one. A restore point is made first on Windows.

## Capabilities and Constraints

- Scan: lists devices, compares installed drivers with every applicable official source, and keeps the newest offer. Groups: Missing drivers, Updates available, Firmware and system updates, Up to date.
- Install: silent vendor installers, in a safe order; one failure never stops the rest; restart when needed.
- Find drivers (Windows only): HP and Dell models, Lenovo ThinkPad, ThinkCentre and ThinkStation; device search by name or hardware ID through the Microsoft Update Catalog. Saves, never installs.
- Linux: fwupd/LVFS, ubuntu-drivers and the distribution's packages.
- Firmware and BIOS updates are shown but never pre-selected.
- No catalog exists for AMD or Intel drivers on their own, or for Lenovo consumer lines; those reach users through PC makers' catalogs or the Microsoft Update Catalog.
- The Windows installer is not code-signed yet (SmartScreen warns).

## Brand Commitments

- Name: Driver Ultimator. The sole contributor is afzalwasfi; no other names appear as authors.
- Voice: plain, active, sentence case; errors say what happened and what to do; no apologies, no hype.
- Icon: a solder-green tile with a white DIP chip and a check (`assets/icon*.png`, drawn by the app itself).
- Visual identity lives in `docs/DESIGN.md`.

## Evidence on Hand

- Screenshots and an animated demo recorded from the app itself in `docs/` (demo mode uses sample data, `--demo`).
- Social preview card: `assets/social-preview.png`.
- No testimonials, user counts, press or benchmarks exist; don't invent any.

## Product Principles

1. Official sources only, verified before anything runs.
2. Nothing is installed or changed until the user chooses; firmware is always opt-in.
3. Say plainly what was checked, what was found, and what each source answered.
4. One clear next action at a time.
5. Safe to stop: a stopped or failed install leaves the PC as it was, apart from drivers that finished.

## Accessibility & Inclusion

Inferred from the app, not separately specified: WCAG AA contrast in light and dark themes, full keyboard use (F5, Ctrl+I, Esc, Enter to search), visible focus rings, accessible names on icon-only controls and status icons, status never shown by colour alone, and a Reduce motion setting that follows the OS.
