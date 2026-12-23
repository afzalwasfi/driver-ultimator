# Security policy

Driver Ultimator downloads and installs drivers with administrator or root rights, so security reports are taken seriously.

## Supported versions

Only the [latest release](https://github.com/afzalwasfi/driver-ultimator/releases/latest) receives security fixes. Please check that the problem still exists in it before reporting.

| Version | Supported |
| --- | --- |
| Latest release | Yes |
| Older releases | No |

## Reporting a vulnerability

Please **do not** open a public issue for a security problem.

Report it privately through GitHub Security Advisories:

1. Open the repository's [Security tab](https://github.com/afzalwasfi/driver-ultimator/security).
2. Click **Report a vulnerability**.
3. Describe the problem, the affected version and platform, and the steps to reproduce it. A proof of concept helps.

You'll get a reply as soon as possible. Once a fix is released, the advisory is published and you are credited, unless you prefer not to be.

## Scope

In scope:

- Code in this repository: the scan engine, driver sources, download, checksum and signature verification, and the install pipeline.
- Anything that could make Driver Ultimator download from an unofficial source, install a file that fails verification, or run a command the user didn't approve.
- Privilege problems, such as abuse of the elevated app on Windows or of the pkexec commands on Linux.
- The release packages: the Windows installer and portable zip, the `.deb` and the AppImage, and the build and release workflows that produce them.

Out of scope:

- Vulnerabilities in the drivers, firmware or packages themselves. Report those to the hardware vendor, the LVFS or your distribution.
- Problems in vendor catalogs or download servers (HP, Dell, Lenovo, NVIDIA, Microsoft). Report those to the vendor.
- Problems in third-party tools Driver Ultimator calls, such as fwupd, pkexec, pnputil or your package manager, unless Driver Ultimator uses them unsafely.
- The Windows SmartScreen warning on the unsigned installer. This is known.
