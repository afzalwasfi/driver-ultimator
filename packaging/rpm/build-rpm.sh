#!/usr/bin/env bash
# Builds the RPM of Driver Ultimator for Fedora and openSUSE:
#   dist/driver-ultimator-<version>-1.x86_64.rpm
#   dist/SHA256SUMS-rpm.txt
#
# Usage: packaging/rpm/build-rpm.sh [version]
#   version defaults to <Version> in Directory.Build.props.
#
# Needs: .NET 10 SDK, rpmbuild (rpm-build), desktop-file-utils, rpm2cpio, cpio, tar,
# sha256sum. On Fedora: sudo dnf install rpm-build desktop-file-utils cpio
#
# Set PUBLISH_DIR to reuse an existing self-contained linux-x64 publish output instead
# of publishing again. It must have been published with the same version.
set -euo pipefail
umask 022

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$script_dir/../.." && pwd)"

app_project="$root/src/DriverUltimator.App/DriverUltimator.App.csproj"
# Not publish/linux-x64: build-linux.sh deletes and rewrites that folder.
default_publish_dir="$root/publish/linux-x64-rpm"
dist_dir="$root/dist"
exe_name="DriverUltimator"
pkg_name="driver-ultimator"
spec_file="$script_dir/$pkg_name.spec"
desktop_file="$root/packaging/linux/driver-ultimator.desktop"
icon_256="$root/assets/icon-256.png"
icon_512="$root/assets/icon-512.png"
license_file="$root/LICENSE"
readme_file="$root/README.md"

die() {
    printf 'ERROR: %s\n' "$*" >&2
    exit 1
}

step() {
    printf '\n==> %s\n' "$*"
}

require() {
    command -v "$1" >/dev/null 2>&1 || die "'$1' is required but was not found. $2"
}

# --- Inputs -----------------------------------------------------------------

version="${1:-}"
if [ -z "$version" ]; then
    version="$(sed -n 's:.*<Version>[[:space:]]*\([^<[:space:]]*\)[[:space:]]*</Version>.*:\1:p' "$root/Directory.Build.props" | head -n 1)"
    [ -n "$version" ] || die "No <Version> found in Directory.Build.props. Pass the version as the first argument."
fi
version="${version#v}"
grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?([-+][0-9A-Za-z.-]+)?$' <<< "$version" \
    || die "Version '$version' is not a valid version such as 1.2.3 or 1.2.3-beta.1."

# RPM versions may not contain '-'. '~' sorts before the release, like semver,
# so 1.2.3~beta.1 is older than 1.2.3.
rpm_version="$(printf '%s' "$version" | sed 's/-/~/g')"
rpm_release="1"

for f in "$spec_file" "$desktop_file" "$icon_256" "$icon_512" "$license_file" "$readme_file"; do
    [ -f "$f" ] || die "Required file not found: $f"
done

require rpmbuild "On Fedora: sudo dnf install rpm-build. On openSUSE: sudo zypper install rpm-build."
require desktop-file-install "On Fedora and openSUSE: install desktop-file-utils."
require rpm2cpio "It ships with rpm."
require cpio "On Fedora and openSUSE: install cpio."
require tar "It ships with tar."
require sha256sum "It ships with coreutils."

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

work_dir="$(mktemp -d)"
cleanup() {
    rm -rf "$work_dir"
}
trap cleanup EXIT

# The file name keeps the plain version: GitHub release assets may not keep '~'.
rpm_file="${pkg_name}-${version}-${rpm_release}.x86_64.rpm"
sums_file="SHA256SUMS-rpm.txt"

printf 'Driver Ultimator %s (RPM version %s-%s, x86_64)\n' "$version" "$rpm_version" "$rpm_release"

# --- 1. Publish ---------------------------------------------------------------

if [ -n "${PUBLISH_DIR:-}" ]; then
    publish_dir="$PUBLISH_DIR"
    step "Using the existing publish output in $publish_dir"
else
    publish_dir="$default_publish_dir"

    dotnet_bin="$(command -v dotnet || true)"
    if [ -z "$dotnet_bin" ]; then
        for candidate in "${DOTNET_ROOT:-}/dotnet" "$HOME/.dotnet/dotnet"; do
            if [ -x "$candidate" ]; then
                dotnet_bin="$candidate"
                break
            fi
        done
    fi
    [ -n "$dotnet_bin" ] || die "dotnet was not found. Install the .NET 10 SDK: https://dotnet.microsoft.com/download"
    [ -f "$app_project" ] || die "App project not found at $app_project."

    step "Publishing linux-x64 self-contained single file"
    printf 'dotnet: %s\n' "$dotnet_bin"
    rm -rf "$publish_dir"
    "$dotnet_bin" publish "$app_project" \
        -c Release \
        -r linux-x64 \
        --self-contained true \
        -p:PublishSingleFile=true \
        -p:IncludeNativeLibrariesForSelfExtract=true \
        -p:DebugType=none \
        -p:Version="$version" \
        -o "$publish_dir"
fi

[ -f "$publish_dir/$exe_name" ] || die "$publish_dir/$exe_name was not found. Check the publish output and the App project's AssemblyName."
chmod 0755 "$publish_dir/$exe_name"

# --- 2. Source tarball ----------------------------------------------------------

step "Preparing the rpmbuild tree"
topdir="$work_dir/rpmbuild"
mkdir -p "$topdir/BUILD" "$topdir/BUILDROOT" "$topdir/RPMS" "$topdir/SOURCES" "$topdir/SPECS" "$topdir/SRPMS"

# %setup in the spec expects a folder named <name>-<version>.
src_name="${pkg_name}-${rpm_version}"
src_dir="$work_dir/$src_name"
install -d -m 0755 "$src_dir/publish"
cp -R "$publish_dir/." "$src_dir/publish/"
install -m 0644 "$desktop_file" "$src_dir/$pkg_name.desktop"
install -m 0644 "$icon_256" "$src_dir/icon-256.png"
install -m 0644 "$icon_512" "$src_dir/icon-512.png"
install -m 0644 "$license_file" "$src_dir/LICENSE"
install -m 0644 "$readme_file" "$src_dir/README.md"

tar -C "$work_dir" --owner=0 --group=0 -czf "$topdir/SOURCES/${src_name}-linux-x64.tar.gz" "$src_name"
cp "$spec_file" "$topdir/SPECS/"

# --- 3. RPM ---------------------------------------------------------------------

step "Building $rpm_file"
# xz payload and the v4 package format, so older rpm on openSUSE Leap can read the
# package. Fedora's default zstd payload needs a newer rpm.
rpmbuild -bb \
    --define "_topdir $topdir" \
    --define "du_version $rpm_version" \
    --define "_binary_payload w6.xzdio" \
    --define "_rpmformat 4" \
    "$topdir/SPECS/$pkg_name.spec"

built_rpm="$topdir/RPMS/x86_64/${pkg_name}-${rpm_version}-${rpm_release}.x86_64.rpm"
[ -f "$built_rpm" ] || die "rpmbuild did not produce $built_rpm."

# --- 4. Checks ------------------------------------------------------------------

step "Checking the package"
# The executable must be byte-for-byte the published one. If anything stripped or
# rewrote it, the single-file bundle would be broken and the app would not start.
extract_dir="$work_dir/extract"
mkdir -p "$extract_dir"
(cd "$extract_dir" && rpm2cpio "$built_rpm" | cpio -idm --quiet)
packaged_exe="$extract_dir/opt/$pkg_name/$exe_name"
[ -f "$packaged_exe" ] || die "The package does not contain /opt/$pkg_name/$exe_name."
published_sum="$(sha256sum "$publish_dir/$exe_name" | awk '{ print $1 }')"
packaged_sum="$(sha256sum "$packaged_exe" | awk '{ print $1 }')"
[ "$published_sum" = "$packaged_sum" ] \
    || die "The packaged $exe_name differs from the published one, so rpmbuild changed it. Check that stripping is off in the spec."
[ -L "$extract_dir/usr/bin/$pkg_name" ] || die "The package does not contain the /usr/bin/$pkg_name link."
[ -f "$extract_dir/usr/share/applications/$pkg_name.desktop" ] || die "The package does not contain the .desktop file."

rpm -qp --info "$built_rpm"
printf '\nRequires:\n'
rpm -qp --requires "$built_rpm"
printf '\nRecommends:\n'
rpm -qp --recommends "$built_rpm"

# --- 5. Output ------------------------------------------------------------------

mkdir -p "$dist_dir"
rm -f "$dist_dir/$rpm_file" "$dist_dir/$sums_file"
cp "$built_rpm" "$dist_dir/$rpm_file"

step "Writing $sums_file"
(
    cd "$dist_dir"
    sha256sum "$rpm_file" > "$sums_file"
)

step "Done"
ls -l "$dist_dir/$rpm_file" "$dist_dir/$sums_file"
