# RPM package of Driver Ultimator for Fedora and openSUSE.
#
# This spec does not compile anything. It repackages the self-contained linux-x64
# publish output that packaging/rpm/build-rpm.sh produces, with the same layout as
# the .deb from packaging/linux/build-linux.sh. Build it with build-rpm.sh, which
# makes the source tarball and passes the version:
#
#   rpmbuild -bb --define "du_version 1.2.3" driver-ultimator.spec
#
# One RPM is meant to install on both Fedora and openSUSE, so the dependencies use
# shared library sonames, file paths and package names that are the same on both.

%{!?du_version:%{error:Pass the version, e.g. rpmbuild --define "du_version 1.2.3". packaging/rpm/build-rpm.sh does this.}}

# The executable is a .NET single-file bundle: a native host with the managed code and
# native libraries appended after the ELF sections. strip drops that payload and leaves
# a program that cannot start, and there is nothing to split into a -debuginfo package
# because the build already ran with DebugType=none. So debuginfo is off and the
# post-install steps that strip or rewrite files are skipped.
%global debug_package %{nil}
%global __strip /bin/true
%global __os_install_post %{nil}
# Every .NET apphost shares build IDs, so /usr/lib/.build-id links would clash with
# other .NET applications installed from RPMs.
%global _build_id_links none

%global exe_name DriverUltimator
%global install_dir /opt/driver-ultimator

Name:           driver-ultimator
Version:        %{du_version}
# No %%{?dist}: the same RPM is meant for Fedora and openSUSE.
Release:        1
Summary:        Find and install the newest official drivers
License:        MIT
URL:            https://github.com/afzalwasfi/driver-ultimator
Source0:        %{name}-%{version}-linux-x64.tar.gz

# The publish output is built for linux-x64 only.
ExclusiveArch:  x86_64

BuildRequires:  desktop-file-utils

# rpm cannot see these, because .NET and Avalonia load them with dlopen at run time,
# so they are listed by hand. They follow the Depends line of the .deb.
#   .NET runtime: OpenSSL 3, Kerberos GSS-API, zlib, ICU (globalization is enabled),
#   CA certificates and time zone data.
Requires:       libssl.so.3()(64bit)
Requires:       libgssapi_krb5.so.2()(64bit)
Requires:       libz.so.1()(64bit)
Requires:       libstdc++.so.6()(64bit)
# Fedora's package is libicu. openSUSE's libicuNN packages provide "libicu".
Requires:       libicu
Requires:       ca-certificates
# Fedora calls the zoneinfo package tzdata, openSUSE calls it timezone.
Requires:       (tzdata or timezone)
#   Avalonia on X11 and its Skia renderer.
Requires:       libX11.so.6()(64bit)
Requires:       libICE.so.6()(64bit)
Requires:       libSM.so.6()(64bit)
Requires:       libfontconfig.so.1()(64bit)
Requires:       libXrandr.so.2()(64bit)
Requires:       libXext.so.6()(64bit)
Requires:       libXi.so.6()(64bit)
Requires:       libXcursor.so.1()(64bit)
Requires:       libXfixes.so.3()(64bit)
Requires:       libGL.so.1()(64bit)
#   Device scan (lspci, lsusb) and privileged installs. pkexec is in the polkit package
#   on Fedora and in its own pkexec package on newer openSUSE, so depend on the path.
Requires:       pciutils
Requires:       usbutils
Requires:       /usr/bin/pkexec
#   Owns the icon directories.
Requires:       hicolor-icon-theme

# Firmware updates come from fwupd and the LVFS. The app still scans and offers
# package updates without it.
Recommends:     fwupd

%description
Driver Ultimator scans the computer for missing and outdated drivers and
firmware, and installs the newest versions from official sources: fwupd and
the LVFS for firmware, and the distribution's own package manager (dnf or
zypper) for kernel modules, graphics drivers and other driver packages.

Every privileged command runs through pkexec, so the system asks for a
password before anything is installed.

%prep
%setup -q

%build
# Nothing to build: the tarball holds the published, self-contained application.

%install
install -d -m 0755 %{buildroot}%{install_dir} %{buildroot}%{_bindir}
cp -a publish/. %{buildroot}%{install_dir}/
chmod -R u=rwX,go=rX %{buildroot}%{install_dir}
chmod 0755 %{buildroot}%{install_dir}/%{exe_name}
ln -s %{install_dir}/%{exe_name} %{buildroot}%{_bindir}/%{name}

desktop-file-install --dir=%{buildroot}%{_datadir}/applications %{name}.desktop
install -D -m 0644 icon-256.png %{buildroot}%{_datadir}/icons/hicolor/256x256/apps/%{name}.png
install -D -m 0644 icon-512.png %{buildroot}%{_datadir}/icons/hicolor/512x512/apps/%{name}.png

# No scriptlets: Fedora and openSUSE refresh the desktop database and the icon cache
# with file triggers when files land in these directories.

%files
%license LICENSE
%doc README.md
%{install_dir}/
%{_bindir}/%{name}
%{_datadir}/applications/%{name}.desktop
%{_datadir}/icons/hicolor/256x256/apps/%{name}.png
%{_datadir}/icons/hicolor/512x512/apps/%{name}.png

%changelog
* Wed Dec 23 2026 afzalwasfi <110922714+afzalwasfi@users.noreply.github.com> - %{version}-%{release}
- Package Driver Ultimator as an RPM for Fedora and openSUSE.
- Release notes for each version are in CHANGELOG.md.
