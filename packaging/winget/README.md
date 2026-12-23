# winget manifests

Manifests for publishing Driver Ultimator to the Windows Package Manager (winget) community repository, [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs). Nothing here is submitted automatically.

```text
packaging/winget/
├── update-manifest.ps1      Writes the manifests for a release
└── manifests/a/afzalwasfi/DriverUltimator/<version>/
    ├── afzalwasfi.DriverUltimator.yaml               version manifest
    ├── afzalwasfi.DriverUltimator.locale.en-US.yaml  default locale (name, description, tags, license)
    └── afzalwasfi.DriverUltimator.installer.yaml     installer URL, SHA256, switches
```

The folder layout matches winget-pkgs, so a version folder can be copied there as it is.

| Field | Value |
| --- | --- |
| PackageIdentifier | `afzalwasfi.DriverUltimator` |
| Schema | 1.28.0 |
| InstallerType | `inno` |
| Scope | `user`: winget passes `/CURRENTUSER`, so Setup installs for the current account without asking for administrator rights |
| ProductCode | `{295D4BC3-6EEE-4486-BE6B-AD0FD5342A2B}_is1` (the Inno Setup `AppId` in `installer/DriverUltimator.iss` plus `_is1`) |
| Installer | `DriverUltimator-Setup-<version>-win-x64.exe` from the GitHub release |

winget adds the usual Inno Setup silent switches (`/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART`) on its own.

## Update for a new release

After the GitHub release is published, with all its assets:

```powershell
cd packaging\winget
.\update-manifest.ps1 -Version 1.2.0
```

The script:

1. Reads the release date from the GitHub release (or takes `-ReleaseDate 2026-12-31`).
2. Downloads `DriverUltimator-Setup-<version>-win-x64.exe` and `SHA256SUMS.txt` to a temporary folder. It never runs the installer.
3. Computes the installer's SHA256 and stops if it differs from `SHA256SUMS.txt`.
4. Writes the three manifests to `manifests\a\afzalwasfi\DriverUltimator\<version>\` as UTF-8 without a BOM, then deletes the download.

It refuses to overwrite an existing version folder unless you add `-Force`. It runs in Windows PowerShell 5.1 and PowerShell 7. If the execution policy blocks it, run `powershell -ExecutionPolicy Bypass -File .\update-manifest.ps1 -Version 1.2.0`.

Then review the generated files. The description, tags and copyright are kept in the script: edit them there when the product changes, so every later version gets the change. Commit the new version folder; older folders can stay as a record.

## Validate

`winget validate` checks the manifests against the schema. It needs App Installer with winget 1.28 or newer (`winget --version`).

```powershell
winget validate --manifest packaging\winget\manifests\a\afzalwasfi\DriverUltimator\1.1.0
```

To try the install in a throwaway environment such as Windows Sandbox (not on your own PC):

```powershell
winget settings --enable LocalManifestFiles
winget install --manifest packaging\winget\manifests\a\afzalwasfi\DriverUltimator\1.1.0
```

Check that Driver Ultimator appears in the Start menu and in Settings > Apps for the current user only, and that `winget list afzalwasfi.DriverUltimator` finds it.

## Submit to winget-pkgs

Do this yourself when you're ready:

1. Fork [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) and create a branch.
2. Copy `manifests/a/afzalwasfi/DriverUltimator/<version>/` to the same path in your fork.
3. Open a pull request and accept the Microsoft CLA when the bot asks. The validation pipeline downloads the installer, scans it and installs it in a test machine; reviewers may ask questions in the pull request.

For later releases, you can submit the folder this script writes in the same way, or use `wingetcreate update afzalwasfi.DriverUltimator --version <version> --urls <installer url>` once the first version is merged.

Notes:

- The installer isn't code-signed yet. winget relies on the SHA256 in the manifest, but the pipeline's malware scan and SmartScreen may still treat an unsigned installer with extra caution.
- `InstallerUrl` must stay downloadable for as long as that version is listed, so don't delete release assets that a manifest points to.
- Setup also supports an all-users install (`/ALLUSERS`, needs administrator rights). To offer it through winget, add a second entry under `Installers` with `Scope: machine`, the same URL and SHA256, and `InstallerSwitches: Custom: /ALLUSERS`.
