# Privacy and network use

Driver Ultimator has no telemetry, no analytics, no crash reporting, no account and no ads. There is no Driver Ultimator server: the app never sends anything to the developer. It talks only to the driver makers' own services listed below, and only when you ask it to.

## When the app goes online

Opening the app sends nothing. It reads your PC's make, model and Windows or Linux version from the system, on your PC, to show them in the header.

The app makes network requests only when you:

- start a scan (the **Scan** button, scanning again from the results, or the scan shortcut),
- choose **Restart as administrator**: the app reopens and scans straight away,
- click **Install** or **Download**,
- search in **Find drivers** (Windows only),
- click a link to a vendor page or to the project page. These open in your web browser.

Demo mode (`--demo`) makes no network requests at all.

## Windows: who is contacted and what they see

| Host | When | What is sent |
| --- | --- | --- |
| `hpia.hpcloud.hp.com` (HP) | Scan on an HP PC. Any Find search, and opening an HP model in Find. | First HP's full platform list, which is the same file for everyone. Then the catalog for one model, whose address holds the baseboard ID (such as `83B2`) and the Windows release (such as `11.0.24H2`). |
| `downloads.dell.com` (Dell) | Scan on a Dell PC. Any Find search, and opening a Dell model in Find. | First Dell's full catalog index, the same file for everyone. Your system ID is matched against it on your PC. Then the catalog file for your model, so Dell can tell which model it is. |
| `download.lenovo.com` (Lenovo) | Scan on a Lenovo PC. Any Find search, and opening a Lenovo model in Find. | The catalog named after your machine type and Windows generation (such as `20QD_Win11.xml`), then the package descriptions it lists. Find also gets Lenovo's model list, the same file for everyone. A retry may add a random, single-use `nocache=` value. |
| `gfwsl.geforce.com` (NVIDIA) | Scan, only if the PC has an NVIDIA graphics card. | The graphics chip's device ID (such as `1F99`) and the Windows build number, plus fixed values: 64-bit Windows 10 or 11, US English, DCH driver. |
| `catalog.update.microsoft.com` (Microsoft Update Catalog) | Scan. Find, for typed searches. | Scan: up to 40 searches by hardware ID. These cover devices with a missing or generic driver, plus graphics, network, audio, Bluetooth, camera and imaging devices. Each search sends an ID such as `PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C`. The app then reads the details of matching updates and asks where to download the chosen ones, sending Microsoft's update IDs. The `SUBSYS` part often names your PC's maker and board, so Microsoft can often tell the model. Find: the words you type (3 characters or more). |
| The download address the catalog lists | Install, or Download in Find. | A plain request for that file. These are usually `ftp.hp.com`, `downloads.dell.com`, `download.lenovo.com`, `us.download.nvidia.com` and `catalog.s.download.windowsupdate.com`. If a download fails, the app looks up that host's name again every few seconds while it waits for the network. |
| Certificate revocation servers (the authority that issued the vendor's signing certificate) | Install or Download, while Windows checks a file's digital signature. | Windows itself asks whether the vendor's certificate was revoked. The app sends nothing extra. |

Every request carries the header `User-Agent: DriverUltimator/<version> (+https://github.com/afzalwasfi/driver-ultimator)`, plus the standard headers any HTTP client sends. The app uses your system proxy settings, and it follows redirects, usually to the vendor's download network. Cookies a server sets stay in memory and are gone when the app closes. As with any connection, each server sees your IP address.

The vendor installers the app runs (HP SoftPaqs, Dell Update Packages, Lenovo packages, NVIDIA setup) are the vendors' own programs. What they do once started is up to the vendor.

## Linux: who is contacted

The app makes no web requests of its own on Linux, and **Find drivers** isn't offered there. A scan runs these tools on your PC:

- `ubuntu-drivers devices`,
- `fwupdmgr get-updates --json --no-unreported-check --no-metadata-check`,
- `apt list --upgradable`, `dnf -q check-update`, `zypper -q list-updates`, or `checkupdates` (otherwise `pacman -Qu`).

An install runs `apt-get`, `dnf`, `zypper`, `pacman` or `fwupdmgr update` through `pkexec`, or directly when the app runs as root.

Those tools contact your distribution's mirrors and the LVFS (fwupd's firmware service) according to their own settings. Some package managers refresh their package lists during a check. Whether fwupd uploads update reports to the LVFS is set in fwupd, and Driver Ultimator never changes that setting. Vendor pages open in your browser through `xdg-open`.

## What is stored on your computer

Everything goes in one folder, in the profile of the account the app runs as:

- **Windows:** `%LOCALAPPDATA%\DriverUltimator`
- **Linux:** settings in `~/.config/DriverUltimator`, logs in `~/.local/state/DriverUltimator`, catalogs and downloads in `~/.cache/DriverUltimator` (or the matching `$XDG_CONFIG_HOME`, `$XDG_STATE_HOME` and `$XDG_CACHE_HOME`)

| Item | What it holds | Kept for |
| --- | --- | --- |
| `logs\driver-ultimator-YYYY-MM-DD.log` | One file per day. It holds your PC's make, model, baseboard ID and system SKU, your OS version, device counts, the words you searched for in Find, catalog addresses, the hardware IDs of searches that failed, installer command lines and output, and error details. File paths in it include your user folder, so **your account name appears in the log**. | Until you delete it |
| `cache\` (Windows) | Downloaded vendor catalogs. They are reused for 24 hours, then downloaded again. | Until you delete it |
| `downloads\<date-time>\` | Driver packages downloaded for installs, their unpacked files and the scripts that ran them. On Linux these folders stay empty. | Until you delete it |
| `settings.json` | Theme, the restore point setting, the firmware setting and reduced motion. Nothing else. | Until you delete it |

Drivers saved with **Find drivers** go to `Downloads\Driver Ultimator\<model or search>` in your user folder, or to a folder you pick.

Nothing in these folders is ever uploaded. If you attach a log to a bug report, read it first: it shows your account name in paths and your PC's model.

### How to delete it

Close Driver Ultimator, then delete the folder:

- **Windows:** `rmdir /s /q "%LOCALAPPDATA%\DriverUltimator"` in a command prompt, or delete it in File Explorer.
- **Linux:** `rm -rf ~/.config/DriverUltimator ~/.local/state/DriverUltimator ~/.cache/DriverUltimator`

Uninstalling the app does **not** remove this folder. If you ran the app as a different administrator account, or as root on Linux, that account has its own copy. Restore points and Timeshift snapshots belong to Windows and Timeshift. Manage them there.

## What is never collected

- No usage statistics, telemetry, crash reports, analytics, advertising IDs or install IDs.
- No account, sign-in, email address or licence key.
- The app never reads serial numbers, the system UUID, Linux's machine-id, the computer's name, product keys or your documents.
- It sends nothing to any address other than the ones listed above.

One caveat about hardware IDs. The app sends IDs in the PCI, USB or HD Audio style cut down to the chip and board, as in the table above. An ID in another style is sent exactly as Windows reports it. For some Bluetooth devices Windows may put the device's Bluetooth address in that ID.

---

## Appendix for maintainers

Paths starting with `App/` are under `src/DriverUltimator.App/`. Other code paths are under `src/DriverUltimator.Core/`. Update this document when any of these change.

**HTTP client and headers**
- `src/DriverUltimator.Core/Platform/PlatformFactory.cs`: the one shared `HttpClient`. Sets the User-Agent and `AutomaticDecompression = All`, and leaves the defaults for cookies (in memory), redirects and proxy.
- `src/DriverUltimator.Core/Sources/Windows/WindowsHttp.cs`: adds a fallback User-Agent only when the shared client has none.

**Hosts**
- HP: `Sources/Windows/HpCatalogSource.cs` (scan), `Search/HpModelCatalog.cs` (Find). The reference catalog address is built in `Sources/Windows/HpPlatformList.cs` (`ReferenceUrl`). SoftPaq URLs without a scheme get `https://` in `Sources/Windows/HpReferenceCatalog.cs` (`WithScheme`).
- Dell: `Sources/Windows/DellCatalogSource.cs` (the SKU is matched locally against `CatalogIndexPC.cab`), `Search/DellModelCatalog.cs`, and download URLs in `Sources/Windows/DellCatalog.cs`.
- Lenovo: `Sources/Windows/LenovoCatalogSource.cs` (`CatalogUrl`, `PastServerCache`), `Search/LenovoModelCatalog.cs` (`ModelListUrl`), and download URLs in `Sources/Windows/LenovoCatalog.cs`.
- NVIDIA: `Sources/Windows/NvidiaSource.cs` (`LookupUri`, the query JSON) and `Sources/Windows/NvidiaDriverResponse.cs` (the download URL).
- Microsoft Update Catalog: `Sources/Windows/MicrosoftUpdateCatalogSource.cs` (`SearchUrl`, `DetailsUrl`, the `DownloadDialog.aspx` POST, `MaxQueries = 40`), `Sources/Windows/MuCatalogSelection.cs` (`ShouldQuery`, `InterestingClasses`, `QueriesFor`), `Sources/Windows/MuCatalogDownloadDialog.cs` (rewrites http to https), and `Search/MicrosoftUpdateCatalogSearch.cs` (Find sends the typed text).
- Find only sends typed text to Microsoft. Model matching for HP, Dell and Lenovo runs locally on the downloaded lists (`Search/DriverFinder.cs`, `Search/ModelSearch.cs`). "This PC" searches use `FindModelsAsync`, which skips Microsoft (`App/ViewModels/FindViewModel.cs`).
- Downloads: `Infrastructure/HttpDownloader.cs`, which also polls DNS in `WaitForHostAsync`. Catalogs: `Sources/Windows/CatalogCache.cs`.
- Revocation checks: `Platform/Windows/WindowsSignatureVerifier.cs` (`WinVerifyTrust` with whole-chain revocation, retried offline).
- Browser and file manager: `App/Views/MainWindow.axaml.cs` (`Launcher.LaunchUriAsync`), `App/ViewModels/MainViewModel.cs` (`OpenProjectPage`), `Platform/Windows/WindowsDriverInstaller.cs` (`OpenInBrowser`), `Platform/Linux/LinuxDriverInstaller.cs` (`xdg-open`), `App/Services/SystemActions.cs`.
- Wiring per OS: `Platform/WindowsPlatform.cs` and `Platform/LinuxPlatform.cs` (no HTTP sources and no Finder on Linux). Demo mode: `Platform/DemoPlatform.cs`.

**When requests start**
- `App/App.axaml.cs`: at startup it only reads system info (`LoadMachineAsync`). It scans only with `--autoscan`, which `MainViewModel.cs` passes when relaunching as administrator. `App/AppOptions.cs`: `AutoScan` is off by default.

**Linux tools**
- `Sources/Linux/UbuntuDriversSource.cs`, `Sources/Linux/FwupdSource.cs` (the flags above), `Sources/Linux/PackageManagerSource.cs`, `Platform/Linux/LinuxDriverInstaller.cs`, `Platform/Linux/PrivilegedCommand.cs`.

**System facts read**
- Windows: `Platform/Windows/WindowsSystemInfoProvider.cs` (WMI `Manufacturer, Model, SystemSKUNumber`, `Win32_BaseBoard.Product`, OS caption, version and build, registry `DisplayVersion`) and `Platform/Windows/WindowsDeviceInventory.cs` (`Win32_PnPEntity`, `Win32_PnPSignedDriver`).
- Linux: `Platform/Linux/LinuxSystemInfoProvider.cs` (`/sys/class/dmi/id/` `sys_vendor`, `product_name`, `product_version`, `product_sku`, `board_name`, `/etc/os-release`, the kernel release) and `Platform/Linux/LinuxDeviceInventory.cs` (`lspci`, `lsusb`, `modinfo`).

**Local storage**
- `Infrastructure/AppPaths.cs`: data, logs, downloads, cache and settings paths. `Infrastructure/FileAppLog.cs`: daily file, no rotation, exceptions logged with stack traces. `App/Settings/AppSettings.cs`: the settings fields. `Engine/InstallCoordinator.cs`: the `downloads/<yyyyMMdd-HHmmss>` batch folders. `App/ViewModels/FindViewModel.cs` (`UpdateFolder`): the Find save folder.
- Log lines that contain full paths, and so the account name: `Platform/Windows/WindowsDriverInstaller.cs` (`Run.ExecAsync` and `ExecBatchAsync` log command lines, working folders and up to 4000 characters of installer output), `Search/DriverSaver.cs` (saved file path), `App/ViewModels/FindViewModel.cs` (folder that could not be created), `App/Services/SystemActions.cs` (folder that could not be opened), and any logged exception.
- Nothing deletes logs, cache or downloads automatically. `installer/DriverUltimator.iss` (at the repository root) has no uninstall cleanup of the data folder.
