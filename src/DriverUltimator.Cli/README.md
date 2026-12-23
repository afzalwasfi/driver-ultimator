# dutool

The Driver Ultimator command line, for admins and scripts. It uses the same engine, sources and checks as the app. It never installs anything: there is no install command in this version.

```
dutool scan [--json]
dutool find <model, model key, device or hardware ID> [--json]
dutool download <query> --to <folder> [--include-firmware]
dutool --version
dutool --help
```

- `scan` checks this PC's drivers against every official source that applies and prints four groups: missing, updates, firmware (firmware and system updates) and up to date. Read-only, no administrator rights needed.
- `find` searches the HP, Dell and Lenovo model catalogs and the Microsoft Update Catalog. Windows only.
- `download` saves packages to a folder with the vendor checksum check and, on Windows, the Authenticode signer check. A file that fails a check is deleted. For a PC model it saves that model's drivers for the Windows version the app would pick (this PC's Windows when the model is this PC, else the newest). Firmware and BIOS need `--include-firmware`. When the query matches models with different keys, nothing is saved and the keys are listed. For a device or hardware ID it saves the newest matching driver. Windows only.
- `--demo` uses built-in sample data and reads nothing from the PC.

Results go to stdout. Progress, warnings and errors go to stderr.

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Success. For `scan`: nothing to install. |
| 1 | Error or cancelled (Ctrl+C). For `scan`, also: a source failed and nothing was found, so the PC can't be called up to date. |
| 2 | `scan` found something to install: a missing driver a source offers, a newer driver, or a firmware or system update. |

```powershell
dutool scan --json > scan.json
if ($LASTEXITCODE -eq 2) { 'Updates available' }
```

## JSON schema, version 1

Every property is always present and is `null` when unknown. Dates are `yyyy-MM-dd`; `completedAt` is ISO 8601 with an offset. New properties may be added within a version; anything renamed, removed or retyped raises `schemaVersion`.

### `dutool scan --json`

```jsonc
{
  "schemaVersion": 1,
  "toolVersion": "1.1.0",
  "completedAt": "2026-12-23T10:15:02.1+01:00",
  "system": { "os": "windows", "osName": "Windows 11 Pro", "osVersion": "10.0.26100", "architecture": "x64", "manufacturer": "HP", "model": "HP EliteBook 840 G5" },
  "summary": { "missing": 1, "missingWithFix": 1, "updates": 2, "firmware": 1, "upToDate": 40, "sourcesFailed": 0, "updatesAvailable": true },
  "missing":  [ /* device */ ],
  "updates":  [ /* device */ ],
  "firmware": [ /* offer */ ],
  "upToDate": [ /* device */ ],
  "sources":  [ { "id": "hp", "name": "HP official catalog", "succeeded": true, "count": 27, "error": null, "seconds": 2.1 } ]
}
```

`summary.updatesAvailable` is true exactly when `scan` exits with 2.

A device:

```jsonc
{
  "device": "Intel(R) Dual Band Wireless-AC 8265",
  "instanceId": "PCI\\VEN_8086&DEV_24FD&...",
  "deviceClass": "Net",
  "status": "update-available",   // missing-with-fix | missing-no-fix | update-available | up-to-date
  "installedVersion": "20.70.16.4", // null when no driver is installed
  "installedDate": "2020-10-12",
  "installedProvider": "Intel",
  "offer": { /* offer */ }          // the newest offer, null when none
}
```

An offer:

```jsonc
{
  "title": "Intel WLAN Driver",
  "version": "23.110.0.5",          // as the vendor shows it
  "releaseDate": "2026-10-07",
  "category": "Network",
  "source": "hp",                   // hp | dell | lenovo | nvidia | mucatalog | fwupd | ...
  "sourceName": "HP official catalog",
  "isFirmware": false,              // in "firmware": true for firmware and BIOS, false for system updates
  "mayRequireReboot": true,
  "downloadUrl": "https://ftp.hp.com/pub/softpaq/...",
  "fileName": "sp158000.exe",
  "sizeBytes": 38900000,
  "detailsUrl": "https://...",
  "description": null
}
```

### `dutool find --json`

```jsonc
{
  "schemaVersion": 1,
  "toolVersion": "1.1.0",
  "query": "EliteBook 840 G5",
  "models": [ { "catalog": "hp", "vendor": "HP", "name": "HP EliteBook 840 G5 Notebook PC", "key": "83B2", "aliases": ["HP EliteBook 850 G5 Notebook PC"] } ],
  "drivers": [ /* offer */ ],
  "sources": [ /* as in scan */ ]
}
```

`find` exits with 0 when the search ran, even with no matches, and with 1 when every source failed.
