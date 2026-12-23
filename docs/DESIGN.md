# Design

Driver Ultimator is for people who want working drivers without risk. The interface should feel calm, plain and trustworthy. Its look comes from the thing it looks after: the circuit board. That means solder-mask green, silkscreen white, and the edge connector whose contacts plug a card into a slot.

![Results, light](screenshot-light.png)

## Colors

One accent. Status colours always come with an icon and words.

| Role | Light | Dark | Used for |
| --- | --- | --- | --- |
| Board | `#F4F6F5` | `#161E1B` | Window background |
| Panel | `#FFFFFF` | `#1E2824` | The results panel, settings pane |
| Ink | `#18211E` | `#E6EDE9` | Text |
| Muted ink | `#56625D` | `#9DABA5` | Secondary text |
| Line | `#DCE3DF` | `#2F3B36` | Hairlines between rows, the board edge under the strip |
| Solder green (accent) | `#0B6E4F` | `#5CC49A` | Primary button, checkboxes, "Up to date", links |
| Update amber | `#8F5A00` (fill `#B7791F`) | `#E3A84A` | "Update available" |
| Missing red | `#B42318` | `#F28B7F` | "Missing driver", failures |

Text colours meet WCAG AA on their backgrounds. Muted ink on the board is about 5.9:1 in light and 6.4:1 in dark, and the accent on white is about 6.3:1. Dark mode puts dark ink (`#0C2219`) on the mint accent.

Fluent2 derives its accent fills by shifting HSL lightness and resolves them statically. The palette inputs in `App.axaml` (`#10A274` light, `#276C51` dark) are pre-compensated, so the rendered fills land exactly on the accent values above.

## Typography

IBM Plex Sans (SIL OFL, bundled in Regular, Medium and SemiBold) is the only family. It comes from engineering and hardware documentation, and it stays legible at small sizes. Version numbers use tabular figures (`tnum`), not a monospace face.

| Class | Size / line | Weight | Use |
| --- | --- | --- | --- |
| `display` | 32 / 40 | SemiBold, -0.4 tracking | The hero sentence |
| `title` | 20 / 28 | SemiBold | Pane titles |
| `subtitle` | 16 / 24 | SemiBold | Group headings |
| `lead` | 16 / 24 | Regular | The hero support line |
| body (default) | 14 / 20 | Regular | Everything else |
| `strong` | | Medium | Device names, versions |
| `caption` | 12 / 16 | Regular | Status, dates, notes |

Font sizes are set only in `src/DriverUltimator.App/Styles/Controls.axaml`, never inline.

## Spacing and shape

- A 4 px grid: 4, 8, 12, 16, 24 and 32.
- Page margins are 32.
- Rows are padded 16 x 12.
- Radii follow hierarchy: 4 for controls, 8 for surfaces.
- There are no drop shadows.
- Rows are separated by hairlines in one panel, not chopped into cards.

## Components

Fluent2 controls, restyled in `src/DriverUltimator.App/Styles/Controls.axaml` and `Tokens.axaml`. No third-party UI library.

| Component | Where | Rules |
| --- | --- | --- |
| Hero button (`Button.hero`) | The hero's actions, Find drivers' Search and Download | 40 px tall, 20 x 8 padding, Medium weight. At most one is accent at a time: the single primary action. |
| Subtle button (`SubtleButton`) | Settings, row toggles, dismiss, model rows | No fill until hovered; hover and pressed use the subtle fills. Icon-only ones are 32 x 32 with a name and tooltip. |
| Link button (`LinkButton`) | "All results", "Search for this PC", official pages | Accent text, no underline, 0.8 opacity on hover. |
| Header tab (`NavButton`) | This PC, Find drivers | Muted ink; the current tab is ink with a 2 px accent rule under it. |
| Result row | Scan results, install list, Find drivers lists | Hairline above, 16 x 12 padding, columns for name and status, version and date, then source or size. Never a card. |
| Group heading | Inside the list panel | `subtitle` with a muted count; collapsible ones turn a chevron in 160 ms. |
| Status icon (`StatusIcon`) | Rows, legend, sources | Icon plus words, never colour alone: check, up arrow, hollow circle with a mark, minus. |
| Connector strip (`ConnectorStrip`) | Under the hero sentence | The one memorable element; see below. |
| InfoBar (`Border.infobar`) | Error, administrator rights, restart confirm | 8 px radius, 1 px border, 16 x 12 padding, icon, bold line, plain sentence, one action. |
| Progress | Hero (overall), rows (per driver) | 4 px bar on a visible track, so an indeterminate stage still reads as a bar. |
| Settings pane | Right edge, 400 px | Slides in 24 px over 160 ms with a scrim; focus moves to its close button. |

## Layout

```
[mark] Driver Ultimator  This PC  Find drivers   HP EliteBook 840 G5, Windows 11 Pro 24H2  Settings
[ InfoBar: error / administrator rights / restart confirm                        ]

6 drivers need attention                               [Scan again] [Install 5 updates]
Checked 10 devices against official sources at 12:07.
▯▯▯▮▮▮▮▮▮▮  (!) 3 missing drivers   (^) 3 updates   (✓) 4 up to date
+----------------------------------------------------------------------------------+
| Missing drivers 3                                                                |
| [x] PCI Data Acquisition ...    8.7.10401.16510     HP official catalog        v |
|     (!) Missing driver  Chipset  Not installed       Released 15 Jan 2025         |
| Updates available 3 ...   Firmware and system updates ...   > Up to date 4       |
| Sample catalog: checked, 7 drivers offered.                                      |
+----------------------------------------------------------------------------------+
```

Content is left-aligned. The window defaults to 1180 x 760, with a minimum of 960 x 640. The system title bar is kept, because a custom one rarely looks right on both Windows and Linux.

## The one memorable element

The **connector strip** sits under the hero sentence. It is a row of edge-connector contacts on a board edge, one contact per device.
- **Filled green:** up to date.
- **Filled amber:** an update is available.
- **Hollow red:** an empty socket, meaning no working driver.

Before the first scan the pads are blank. While scanning, a light travels along them. With hundreds of devices the contacts fold into proportional runs. An icon-and-text legend sits beside the strip, and its counts are the only place counts appear.

## States

- **First run:** blank pads, "Check this PC's drivers", and a three-step explanation of what a scan does.
- **Scanning:** the sweeping strip is the indeterminate progress. Live step text sits beside it ("Checking HP official catalog"), and the button is Cancel.
- **Results:** grouped into Missing drivers, Updates available, Firmware and system updates, and Up to date (collapsed). Fixes are pre-selected; firmware never is, and it is shown only when the setting allows. Rows expand to show the package, other sources, the description and an official link. The panel sizes to its rows and scrolls only when they outgrow the window.
- **Up to date:** the state people see most once their drivers are current. The hero says so, the strip is all green, and the panel holds only the collapsed device list and "Sources checked", which says in plain words what each source answered. The administrator banner is hidden, because nothing needs installing.

![Up to date, light](screenshot-uptodate.png)
- **Installing:** "Installing 3 of 5", the current stage and package, overall progress, and per-row stage and progress. The button is "Stop after this driver".
- **Done:** successes and failures with their reasons. "Restart now" leads to an inline confirmation when a restart is needed.
- **Error and administrator banners:** InfoBar style. Each says what happened and what to do next.
- **Sources checked:** the last section of the list, one line per source with a check or a warning icon.

The primary action moves through **Scan now**, then **Install N updates**, then **Restart now**.

## Find drivers

A second page, reached from the header tabs **This PC** and **Find drivers** (Windows only; the tabs are hidden on Linux). The current tab is ink with a 2 px accent rule under it; the other is muted ink.

```
[mark] Driver Ultimator   This PC   Find drivers       HP EliteBook 840 G5, Windows 10 Pro 22H2   Settings

[ (o) PC model, model number, device or hardware ID ] [Search]   Search for this PC: HP EliteBook 840 G5

< All results
HP EliteBook 840 G5 Notebook PC                          [Change folder] [Download 7 drivers (654 MB)]
This PC. From the HP official catalog, system board 83B2.        Saves to Downloads\Driver Ultimator\...
Windows version [Windows 10, version 22H2 v]                      Select all drivers   Clear selection
+----------------------------------------------------------------------------------------------------+
| Drivers 7                                                                                          |
| [x] Intel WLAN Driver                         23.110.0.5             37.1 MB                       |
|     (v) Saved  Network                        Released 7 Oct 2026                                  |
| Firmware and BIOS 1 ...   Sources searched ...                                                     |
+----------------------------------------------------------------------------------------------------+
```

- **Before a search:** example searches as buttons, and where to find a model number or a hardware ID.
- **Results:** "PC models" (each row opens the model; this PC's row says so) and "Device drivers" from the Microsoft Update Catalog, then "Sources searched".
- **A model:** its drivers for the chosen Windows version, which starts at this PC's own version when the model is this PC. Drivers are pre-selected; firmware and BIOS never are.
- **Downloading:** the primary action becomes **Stop**; each row shows Waiting, Downloading with a bar, then Saved (with the file and its verified signer) or Not saved with the reason. The summary line says where the files went, and **Open folder** opens it.
- Search leads (accent) until something is selected; then **Download** does. One primary action at a time.
- Nothing on this page installs. Saved packages pass the same checksum and signature checks as an install, and a file that fails is deleted.

![Find drivers, light](screenshot-find.png)

## Principles

- **One accent, one primary action.** Spend boldness on the strip; keep everything else quiet.
- **Never colour alone.** Every status has an icon and words: "Up to date", "Update available", "Missing driver", "No driver found".
- **Plain, active, sentence case.** No ALL-CAPS labels, no arrows in buttons, no apologies.
- **Motion only answers an action, at 160 ms.** Row details reveal, the settings pane slides in, chevrons turn. "Reduce motion" (default: the OS setting) turns all of it off, including the scan sweep.
  - When a scan lands, the strip's contacts seat left to right: each fades from a blank pad to its status and settles the last 3 px, 160 ms on a strong ease-out (cubic-bezier 0.23, 1, 0.32, 1). The stagger is capped so the whole wave takes about 400 ms, whatever the device count.
  - While installing, a contact whose driver finishes cross-fades to its new status in 160 ms. Contacts that didn't change stay still.
  - `--screenshot <folder> --screenshot-state tour` records the whole flow as frames; `docs/demo.gif` is made from them with FFmpeg.
- **Keyboard first-class.**
  - F5 scans, Ctrl+I installs the selection and Esc closes settings (or leaves Find drivers).
  - In Find drivers, Enter searches and focus starts in the search box.
  - Focus rings are visible.
  - Icon-only buttons and status icons carry `AutomationProperties.Name`.

## Icon

A solder-green rounded tile carries a silkscreen-white DIP chip seen from above: four pins top and bottom, with the pin-1 notch on the left. The die holds a check whose long stroke rises. The mark says "hardware, kept up to date" without a gear, wrench or download arrow.

Sizes from 40 px up use the master design. 16, 20, 24 and 32 px are placed by hand on the pixel grid: three pins a side, no notch, and at 16 to 24 px a pixel-art check.

The app draws the icon itself. `DriverUltimator --render-icon assets` writes `icon.svg`, `icon-16.png` to `icon-512.png`, and `icon.ico` (16 to 256 px, PNG entries).
