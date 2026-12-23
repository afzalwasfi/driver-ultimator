# RPM package (Fedora and openSUSE)

> **Status: untested.** The spec and the build script were written against the Fedora
> Packaging Guidelines and the .deb in `packaging/linux/build-linux.sh`, but they have not
> yet been built or installed on a real Fedora or openSUSE machine. Treat the first RPM as
> a beta until someone has installed it on both.

## What it builds

`build-rpm.sh` publishes the app as a self-contained linux-x64 single file (the same
`dotnet publish` flags as the .deb and the AppImage), wraps it in a source tarball and runs
`rpmbuild` on `driver-ultimator.spec`. It writes:

- `dist/driver-ultimator-<version>-1.x86_64.rpm`
- `dist/SHA256SUMS-rpm.txt`

The package installs the same files as the .deb:

| Path | What |
|---|---|
| `/opt/driver-ultimator/DriverUltimator` | the application |
| `/usr/bin/driver-ultimator` | link to the application |
| `/usr/share/applications/driver-ultimator.desktop` | menu entry |
| `/usr/share/icons/hicolor/{256x256,512x512}/apps/driver-ultimator.png` | icons |

It needs `pciutils`, `usbutils` and `/usr/bin/pkexec` (polkit), the libraries the .NET
runtime and Avalonia load (listed by soname so the same RPM resolves on both
distributions), and recommends `fwupd` for firmware updates.

## Building

On a current Fedora release (or in a `fedora` container), with Microsoft's .NET 10 SDK
installed through `dotnet-install.sh` or, in CI, `actions/setup-dotnet`:

```sh
sudo dnf install rpm-build desktop-file-utils cpio libicu
packaging/rpm/build-rpm.sh            # version from Directory.Build.props
packaging/rpm/build-rpm.sh 1.2.0      # or an explicit version
```

Fedora's own `dotnet-sdk-10.0` package has not been tried. It has to satisfy `global.json`
and be able to publish a self-contained linux-x64 app. To package a publish output that
already exists, set `PUBLISH_DIR=/path/to/publish/linux-x64`.

Versions with a pre-release part, such as `1.2.0-beta.1`, become `1.2.0~beta.1` inside the
RPM so that they sort before `1.2.0`. The file name in `dist/` keeps the plain version,
because GitHub release assets may not keep `~`.

After building, the script checks that the packaged executable is byte-for-byte the
published one, and prints the package's `Requires` so they can be read in the build log.

## Installing

```sh
sudo dnf install ./driver-ultimator-1.2.0-1.x86_64.rpm      # Fedora
sudo zypper install ./driver-ultimator-1.2.0-1.x86_64.rpm   # openSUSE
```

The package is not signed, so zypper asks for confirmation before installing it.

## Decisions worth knowing about

- **Prebuilt binary, not built from source in `%build`.** Fedora's own repositories do not
  accept pre-built binaries, and they need an SDK that can restore NuGet packages without a
  network connection. This RPM is meant for GitHub releases, not for the Fedora or openSUSE
  repositories, so it packages the published single file the same way the .deb does.
- **`/opt/driver-ultimator`.** The Fedora guidelines reserve `/opt` for vendors and allow
  Fedora's own packages only `/opt/fedora`. A third-party package that is not part of the
  distribution is the vendor case the FHS has in mind, and it keeps the layout the same as
  the .deb.
- **No stripping, no debuginfo, no build-id links.** The executable is a .NET single-file
  bundle. `strip` drops the bundled payload and the app would no longer start. The spec
  explains this next to the macros that turn it off, as the guidelines ask.
- **One RPM for both distributions.** `Release` has no `%{?dist}` tag. Dependencies use
  sonames (`libssl.so.3()(64bit)`, `libX11.so.6()(64bit)` and so on), the file path
  `/usr/bin/pkexec` (polkit on Fedora, a separate `pkexec` package on newer openSUSE), and
  `(tzdata or timezone)`. `libicu` is Fedora's package name. On openSUSE Tumbleweed the
  `libicuNN` packages provide `libicu`. This has not been checked on openSUSE Leap.
- **xz payload, v4 package format.** Fedora's default zstd payload and rpm 6's v6 format
  need a newer rpm than some openSUSE releases ship.
- **No scriptlets.** Both distributions update the desktop database and the icon cache
  with file triggers.
- **.NET 10 support.** Check Microsoft's .NET 10 supported-OS list for the Fedora and
  openSUSE releases the bundled runtime supports. Releases without OpenSSL 3 cannot
  install the package.

## Why there is no Flatpak

A Flatpak would not work without breaking out of its own sandbox, and Flathub would not
accept it. In detail:

- **Elevation.** Every install runs through `pkexec`. pkexec is a setuid program, and
  Flatpak runs apps with no-new-privileges set, so setuid programs cannot gain root inside
  the sandbox.
- **The tools live on the host.** The app runs `lspci`, `lsusb`, `modinfo`, `fwupdmgr`,
  `dnf`, `zypper`, `apt` and `ubuntu-drivers`, and it reads `/var/run/reboot-required`.
  None of these are in a Flatpak runtime, and bundling them would be pointless: `dnf`
  inside the sandbox updates nothing on the real system. `modinfo` also needs the host's
  `/lib/modules`, which the sandbox does not see.
- **The only way out is a sandbox escape.** Running each command as
  `flatpak-spawn --host pkexec dnf upgrade ...` needs the `--talk-name=org.freedesktop.Flatpak`
  permission. That permission lets the app run any command on the host as the user, so the
  sandbox no longer protects anything, and the code would need a separate path to wrap every
  command.
- **Firmware alone could almost work.** fwupd has a system D-Bus API, so
  `--system-talk-name=org.freedesktop.fwupd` would let a sandboxed app list and install
  firmware. But the app uses the `fwupdmgr` command line today, so this would mean rewriting
  the fwupd source against D-Bus. It would also cover only the firmware part of the app,
  not kernel modules, graphics drivers or packages.
- **Flathub's rules exclude it.** The
  [Flathub requirements](https://docs.flathub.org/docs/for-app-authors/requirements) say
  that "System utilities which are generally used on host will not be accepted", that
  "Applications that rely on host components ... for core functionality will not be
  accepted", and that static permissions "must be kept to an absolute minimum". A driver
  updater that needs host command execution breaks all three.

The .deb, the RPM and the AppImage all run directly on the host, which is what a driver
updater needs. A Flatpak would only make sense for a firmware-only build that talks to fwupd
over D-Bus, and that would be a different, smaller product.
