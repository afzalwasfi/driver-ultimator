# Test coverage, December 2026

Measured on 2026-12-23 against `wave2/coverage` (base commit 14f4a1c), Debug build, Windows 10.
Test run: 591 tests, 586 passed, 5 skipped, 0 failed (the same counts under `dotnet test` on Microsoft.Testing.Platform and under the VSTest run that collected coverage).

## Headline

| Scope | Line coverage | Branch coverage |
|---|---:|---:|
| DriverUltimator.Core, hand-written code | **81.9%** (4,639 / 5,663) | **76.1%** (2,494 / 3,277) |
| DriverUltimator.Core, including generated regex code | 79.2% (7,358 / 9,291) | 70.9% (3,323 / 4,686) |
| DriverUltimator.App | not measured | not measured |

The generated file is `obj/.../RegexGenerator.g.cs` (source-generated `[GeneratedRegex]` code). It is left out of every figure below.
The test project references only Core, so App is never loaded during tests. App has no tests at all, including the view-model rules that decide what is pre-selected for install (see risk 14).

## How it was measured

`Microsoft.Testing.Extensions.CodeCoverage` is not in the offline NuGet cache, so the MTP `--coverage` switch could not be used without a network restore. Instead the run used the Microsoft.CodeCoverage 18.13.0 collector that `Microsoft.NET.Test.Sdk` already restores, driven through `dotnet vstest` (xunit.runner.visualstudio is already referenced). `DriverUltimator.Tests.csproj` is unchanged.

```powershell
dotnet build tests\DriverUltimator.Tests\DriverUltimator.Tests.csproj -c Debug -m:1
dotnet vstest tests\DriverUltimator.Tests\bin\Debug\net10.0\DriverUltimator.Tests.dll `
  --collect:"Code Coverage;Format=Cobertura" `
  --TestAdapterPath:"$env:USERPROFILE\.nuget\packages\microsoft.codecoverage\18.13.0\build\netstandard2.0" `
  --ResultsDirectory:"$env:TEMP\du-coverage"
```

Untested alternative for later, once the package can be restored: add `<PackageReference Include="Microsoft.Testing.Extensions.CodeCoverage" Version="18.*" />` to the test project and run `dotnet test -- --coverage --coverage-output-format cobertura`.

Branch counts come from the Cobertura `condition-coverage` attribute (IL branch points), merged per source line across compiler-generated classes. A partly covered line (`2/4`) does not say which side was missed, so the risk list below only names paths whose body lines have zero hits.

## Coverage by area

| Area | Files | Lines | Line % | Branches | Branch % |
|---|---:|---:|---:|---:|---:|
| Engine | 3 | 162/233 | 69.5% | 108/174 | 62.1% |
| Infrastructure | 4 | 212/301 | 70.4% | 70/99 | 70.7% |
| Matching | 1 | 21/22 | 95.5% | 12/12 | 100.0% |
| Models | 5 | 22/23 | 95.7% | 11/14 | 78.6% |
| Platform (factory, wiring, demo) ¹ | 5 | 0/240 | 0.0% | 0/28 | 0.0% |
| Platform/Linux | 15 | 677/779 | 86.9% | 367/497 | 73.8% |
| Platform/Windows | 10 | 688/977 | 70.4% | 368/512 | 71.9% |
| Search | 9 | 799/844 | 94.7% | 428/474 | 90.3% |
| Sources/Linux | 7 | 459/506 | 90.7% | 257/330 | 77.9% |
| Sources/Windows | 21 | 1526/1651 | 92.4% | 840/1091 | 77.0% |
| Versioning | 1 | 73/87 | 83.9% | 33/46 | 71.7% |
| **Core total** | 81 | **4639/5663** | **81.9%** | **2494/3277** | **76.1%** |
| App | 18 | not instrumented | | | |

¹ 147 of the 240 lines are `DemoPlatform.cs` (sample data for screenshots). The rest is `PlatformFactory`, `PlatformServices`, `WindowsPlatform` and `LinuxPlatform`, which only wire services together.
`Abstractions/Interfaces.cs` has no executable code and does not appear.

The parsers and catalog readers (Search, Sources) are well covered. The gaps are in the code that acts: the install coordinator, the Windows installer, the signature verifier, the scan orchestrator and process handling.

## The 15 riskiest uncovered branches

Ranked by what goes wrong if the branch is broken: installing something unverified or unwanted first, then deleting or running the wrong thing, then wrong decisions about what to offer.
"Not run here" means a test exists but skipped or needs the other OS. Every other entry has no test that reaches it.

| # | Location (Core unless noted) | What is untested | Test idea |
|---:|---|---|---|
| 1 | `Engine/InstallCoordinator.cs:80-86` | The signature gate before install. The coordinator tests use a verifier with `IsSupported => false` (`tests/.../InstallCoordinatorTests.cs:70`), so a failed Authenticode check stopping the install has never run. | Fake verifier with `IsSupported = true` that returns invalid for an `.exe`: expect `Failed` and the installer never called. |
| 2 | `Platform/Windows/WindowsSignatureVerifier.cs:39-56` (and the revocation fallback at 33-37) | Signer mismatch, unreadable signer, and the retry without revocation checking. Not run here: the tests skip unless `DU_SIGNED_SAMPLE` is set, and CI (`.github/workflows/ci.yml`) does not set it. | Move the post-WinTrust decision into a pure function of (WinTrust result, subject, expected signer) and test a `CN=Someone Else` subject plus a revocation-offline result that retries exactly once. |
| 3 | `Engine/InstallCoordinator.cs:99-102` | An exception from the downloader or installer becoming a `Failed` result, which is what keeps "one failure never stops the rest" true. | Downloader throws `InvalidDataException` (hash mismatch) for the first offer: expect it `Failed` and the second offer still installed. |
| 4 | `Platform/Windows/WindowsDriverInstaller.cs:223-225` (and 234-235) | Lenovo extract command naming a rooted path that exists: that program runs instead of the verified download. The fallback to the downloaded file is also untested. | Lenovo offer whose extract command names `C:\Windows\System32\cmd.exe`: expect the downloaded file to run (or the offer refused), never the named path. |
| 5 | `Engine/InstallCoordinator.cs:31-37` | Creating the restore point before installing. | Fake restore service with `IsSupported = true`: expect one `CreateAsync` call before the first install, and none when every offer is `OpenUrl`. |
| 6 | `Engine/ScanEngine.cs:19-37`, `157-189` | All of `ScanAsync`: per-source support checks and failure isolation. A throwing source should give a failed `SourceReport`, not abort the scan. | Two fake sources, one throws from `FindOffersAsync`: expect the other's offers merged and a report with `Succeeded = false`. |
| 7 | `Engine/ScanEngine.cs:112-114`, `148-152` | An offer whose version cannot be parsed counting as "not newer", and the ranking of unparseable versions below parseable ones. | Installed `1.0` with an offer `A12-beta`: expect `UpToDate`. Two offers, one unparseable: expect the parseable one as `BestOffer`. |
| 8 | `Platform/Windows/WindowsDriverInstaller.cs:174-176`, `181-183` | `InfCab` refusing a file that is not a `.cab`, and stopping when `expand.exe` fails. | `InfCab` offer with an `.exe` download: expect `Failed` with no process started. Fake runner returning 1 for expand: expect `Failed` and pnputil never run. |
| 9 | `Platform/Windows/WindowsDriverInstaller.cs:193-196` | A pnputil exit code that pnputil calls failure but the catalog lists as success or reboot. | `InfCab` offer with `SuccessExitCodes = [5]` and pnputil returning 5 through the fake runner: expect `Succeeded`. Without the entry: expect `Failed`. |
| 10 | `Platform/Windows/WindowsDriverInstaller.cs:117-119`, `142-144` | HP or Lenovo offers without a silent-install command must fail instead of running an installer that may open UI. | HP offer with empty `Arguments`: expect `Failed` and the runner never called. Same for Lenovo. |
| 11 | `Sources/Windows/MuCatalogDownloadDialog.cs:29-32` | Upgrading `http://` download links from the Microsoft Update Catalog to HTTPS. | `Parse` on a dialog snippet with an `http://download.windowsupdate.com/...` URL: expect scheme `https` and default port. |
| 12 | `Infrastructure/ProcessRunner.cs:49-65` | Timeout and cancel: killing the whole process tree, then `TimeoutException` versus rethrowing the caller's cancel. | Run `ping -n 30 127.0.0.1` with a 1 s timeout: expect `TimeoutException` and no process left. Cancel the token instead: expect `OperationCanceledException`. |
| 13 | `Platform/Windows/WindowsDriverInstaller.cs:240-243`, `Sources/Windows/CabExtractor.cs:72-75` | Recursive `Directory.Delete` of an existing extract folder before reuse. | Pre-create `<work>/softpaq` with a file and a sibling folder: expect only `softpaq` emptied and the sibling untouched. |
| 14 | App `ViewModels/ListItems.cs:89`, `107`; `ViewModels/MainViewModel.cs:613-616` | Firmware never pre-selected, and hidden firmware never reaching `SelectedRows`. App is not referenced by the test project. | Reference App from the tests (or move the rule into Core): a firmware offer gives `IsSelected = false`, and with `IncludeFirmware = false` it is not in the install list. |
| 15 | `Sources/Windows/NvidiaDriverResponse.cs:57-68` | Reading `IsBeta` when NVIDIA sends `true` or a string (`"1"`, `"true"`). `NvidiaSource.cs:67` skips betas on this flag, so a misread offers a beta driver. | Parse fixtures with `"IsBeta": true` and `"IsBeta": "1"`: expect `IsBeta == true` and no offer from `NvidiaSource`. |

### Also uncovered, lower risk

- `Platform/Windows/WindowsDriverInstaller.cs:81-88`: an installer that needs elevation (Win32 error 740) or cannot start.
- `Platform/Windows/WindowsDriverInstaller.cs:74`: an unknown `InstallMethod`.
- `Platform/Linux/LinuxDriverInstaller.cs:58-60`, `78-84`, `117-119`, `129-131`: empty command, install timeout, missing `xdg-open`.
- `Sources/Windows/HpCatalogSource.cs:50-53` (x64-only guard), `DellCatalogSource.cs:43-46`, `LenovoCatalogSource.cs:42-45`, `55-58`: guards that stop a source from offering packages for the wrong machine.
- `Search/DriverSaver.cs:73-96`: cancel cleanup, network and folder-permission errors when saving.
- `Infrastructure/HttpDownloader.cs:50-80`, `131-134`: waiting for the network to return between retries.
- `Sources/Windows/CatalogCache.cs:152-159`: failure to delete a stale cache file.
- `Platform/Windows/WindowsRestorePointService.cs:33-103`: all of the WMI restore-point code (needs a seam over WMI to unit test).
- Not run here: `Platform/Linux/LinuxElevation.cs:46-51` and `Infrastructure/ProcessRunner.cs:30-34` run only on Linux. The ubuntu-latest CI job covers them, but this report measured Windows only.

## Appendix: coverage per file (Core, hand-written)

Paths are relative to `src/DriverUltimator.Core`.

| File | Lines | Line % | Branches | Branch % |
|---|---:|---:|---:|---:|
| Engine/InstallCoordinator.cs | 62/83 | 74.7% | 26/66 | 39.4% |
| Engine/InstallOrder.cs | 22/22 | 100.0% | 18/18 | 100.0% |
| Engine/ScanEngine.cs | 78/128 | 60.9% | 64/90 | 71.1% |
| Infrastructure/AppPaths.cs | 8/11 | 72.7% | 0/0 | n/a |
| Infrastructure/FileAppLog.cs | 5/30 | 16.7% | 0/6 | 0.0% |
| Infrastructure/HttpDownloader.cs | 172/217 | 79.3% | 65/85 | 76.5% |
| Infrastructure/ProcessRunner.cs | 27/43 | 62.8% | 5/8 | 62.5% |
| Matching/HardwareId.cs | 21/22 | 95.5% | 12/12 | 100.0% |
| Models/DeviceInfo.cs | 3/3 | 100.0% | 0/0 | n/a |
| Models/DriverOffer.cs | 6/6 | 100.0% | 2/2 | 100.0% |
| Models/InstallModels.cs | 7/8 | 87.5% | 5/8 | 62.5% |
| Models/ScanResult.cs | 5/5 | 100.0% | 4/4 | 100.0% |
| Models/SystemInfo.cs | 1/1 | 100.0% | 0/0 | n/a |
| Platform/DemoPlatform.cs | 0/147 | 0.0% | 0/18 | 0.0% |
| Platform/LinuxPlatform.cs | 0/20 | 0.0% | 0/0 | n/a |
| Platform/Linux/DeviceClasses.cs | 41/62 | 66.1% | 22/78 | 28.2% |
| Platform/Linux/DeviceMappers.cs | 104/110 | 94.5% | 79/90 | 87.8% |
| Platform/Linux/LinuxDeviceInventory.cs | 142/154 | 92.2% | 63/74 | 85.1% |
| Platform/Linux/LinuxDriverInstaller.cs | 81/97 | 83.5% | 53/66 | 80.3% |
| Platform/Linux/LinuxElevation.cs | 16/21 | 76.2% | 5/6 | 83.3% |
| Platform/Linux/LinuxFileSystem.cs | 28/41 | 68.3% | 9/12 | 75.0% |
| Platform/Linux/LinuxRestorePointService.cs | 21/34 | 61.8% | 4/8 | 50.0% |
| Platform/Linux/LinuxSignatureVerifier.cs | 2/2 | 100.0% | 0/0 | n/a |
| Platform/Linux/LinuxSystemInfoProvider.cs | 60/63 | 95.2% | 36/49 | 73.5% |
| Platform/Linux/LspciParser.cs | 75/82 | 91.5% | 34/38 | 89.5% |
| Platform/Linux/LsusbParser.cs | 19/21 | 90.5% | 7/8 | 87.5% |
| Platform/Linux/OsReleaseParser.cs | 38/40 | 95.0% | 31/40 | 77.5% |
| Platform/Linux/PrivilegedCommand.cs | 20/22 | 90.9% | 14/18 | 77.8% |
| Platform/Linux/ProcessRunnerExtensions.cs | 8/8 | 100.0% | 0/0 | n/a |
| Platform/Linux/ToolLocator.cs | 22/22 | 100.0% | 10/10 | 100.0% |
| Platform/PlatformFactory.cs | 0/25 | 0.0% | 0/10 | 0.0% |
| Platform/PlatformServices.cs | 0/14 | 0.0% | 0/0 | n/a |
| Platform/WindowsPlatform.cs | 0/34 | 0.0% | 0/0 | n/a |
| Platform/Windows/CommandLine.cs | 118/118 | 100.0% | 60/62 | 96.8% |
| Platform/Windows/DeviceMapper.cs | 118/118 | 100.0% | 80/84 | 95.2% |
| Platform/Windows/InstallCommands.cs | 105/114 | 92.1% | 85/115 | 73.9% |
| Platform/Windows/SystemInfoMapper.cs | 56/59 | 94.9% | 27/33 | 81.8% |
| Platform/Windows/WindowsDeviceInventory.cs | 0/35 | 0.0% | 0/12 | 0.0% |
| Platform/Windows/WindowsDriverInstaller.cs | 161/200 | 80.5% | 57/85 | 67.1% |
| Platform/Windows/WindowsElevation.cs | 12/47 | 25.5% | 4/12 | 33.3% |
| Platform/Windows/WindowsRestorePointService.cs | 46/103 | 44.7% | 23/46 | 50.0% |
| Platform/Windows/WindowsSignatureVerifier.cs | 72/101 | 71.3% | 32/53 | 60.4% |
| Platform/Windows/WindowsSystemInfoProvider.cs | 0/82 | 0.0% | 0/10 | 0.0% |
| Search/DellModelCatalog.cs | 153/155 | 98.7% | 59/60 | 98.3% |
| Search/DriverFinder.cs | 53/58 | 91.4% | 40/44 | 90.9% |
| Search/DriverSaver.cs | 46/66 | 69.7% | 15/22 | 68.2% |
| Search/FinderHelpers.cs | 56/56 | 100.0% | 50/52 | 96.2% |
| Search/HpModelCatalog.cs | 109/116 | 94.0% | 38/46 | 82.6% |
| Search/LenovoModelCatalog.cs | 187/187 | 100.0% | 108/122 | 88.5% |
| Search/MicrosoftUpdateCatalogSearch.cs | 72/81 | 88.9% | 48/56 | 85.7% |
| Search/ModelSearch.cs | 113/115 | 98.3% | 68/70 | 97.1% |
| Search/SearchContracts.cs | 10/10 | 100.0% | 2/2 | 100.0% |
| Sources/Linux/DriverPackageMatcher.cs | 39/41 | 95.1% | 31/32 | 96.9% |
| Sources/Linux/FwupdParser.cs | 81/96 | 84.4% | 56/84 | 66.7% |
| Sources/Linux/FwupdSource.cs | 59/65 | 90.8% | 18/24 | 75.0% |
| Sources/Linux/PackageManagerSource.cs | 97/106 | 91.5% | 54/72 | 75.0% |
| Sources/Linux/UbuntuDriversParser.cs | 53/55 | 96.4% | 16/18 | 88.9% |
| Sources/Linux/UbuntuDriversSource.cs | 60/66 | 90.9% | 27/34 | 79.4% |
| Sources/Linux/UpgradableListParsers.cs | 70/77 | 90.9% | 55/66 | 83.3% |
| Sources/Windows/CabExtractor.cs | 45/53 | 84.9% | 24/30 | 80.0% |
| Sources/Windows/CatalogCache.cs | 87/93 | 93.5% | 20/22 | 90.9% |
| Sources/Windows/DellCatalog.cs | 207/211 | 98.1% | 188/224 | 83.9% |
| Sources/Windows/DellCatalogSource.cs | 60/66 | 90.9% | 13/22 | 59.1% |
| Sources/Windows/HardwareIdMatcher.cs | 52/52 | 100.0% | 47/50 | 94.0% |
| Sources/Windows/HpCatalogSource.cs | 47/59 | 79.7% | 19/28 | 67.9% |
| Sources/Windows/HpPlatformList.cs | 53/57 | 93.0% | 27/42 | 64.3% |
| Sources/Windows/HpReferenceCatalog.cs | 145/151 | 96.0% | 92/114 | 80.7% |
| Sources/Windows/LenovoCatalog.cs | 124/130 | 95.4% | 98/144 | 68.1% |
| Sources/Windows/LenovoCatalogSource.cs | 82/89 | 92.1% | 18/26 | 69.2% |
| Sources/Windows/MicrosoftUpdateCatalogSource.cs | 166/189 | 87.8% | 50/60 | 83.3% |
| Sources/Windows/MuCatalogDetailsParser.cs | 23/23 | 100.0% | 9/10 | 90.0% |
| Sources/Windows/MuCatalogDownloadDialog.cs | 29/37 | 78.4% | 14/20 | 70.0% |
| Sources/Windows/MuCatalogOsRule.cs | 73/73 | 100.0% | 36/38 | 94.7% |
| Sources/Windows/MuCatalogSearchParser.cs | 46/50 | 92.0% | 15/20 | 75.0% |
| Sources/Windows/MuCatalogSelection.cs | 100/107 | 93.5% | 58/84 | 69.0% |
| Sources/Windows/NvidiaDriverResponse.cs | 30/42 | 71.4% | 15/40 | 37.5% |
| Sources/Windows/NvidiaSource.cs | 84/92 | 91.3% | 25/36 | 69.4% |
| Sources/Windows/NvidiaVersion.cs | 13/15 | 86.7% | 11/12 | 91.7% |
| Sources/Windows/WindowsCatalogHelpers.cs | 26/28 | 92.9% | 30/36 | 83.3% |
| Sources/Windows/WindowsHttp.cs | 34/34 | 100.0% | 31/33 | 93.9% |
| Versioning/DriverVersion.cs | 73/87 | 83.9% | 33/46 | 71.7% |
