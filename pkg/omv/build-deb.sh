#!/bin/sh
# Builds the openmediavault-lcd4linux .deb (Architecture: all).
#
# Usage: pkg/omv/build-deb.sh <version> <output-dir>
# Run from the repository root. Needs dpkg-deb.
set -eu

version=$1
out=$2

here=$(cd "$(dirname "$0")" && pwd)
root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT

cp -R "$here/root/." "$root/"
install -D -m 0644 "$here/../web/copyright" "$root/usr/share/doc/openmediavault-lcd4linux/copyright"

# Set modes explicitly rather than trusting the checkout's.
find "$root" -type d -exec chmod 0755 {} +
find "$root" -type f -exec chmod 0644 {} +
chmod 0755 "$root/usr/share/openmediavault/confdb/create.d/conf.service.lcd4linux.sh"

mkdir -p "$root/DEBIAN"
installed_size=$(du -sk --exclude=DEBIAN "$root" | cut -f1)
sed -e "s/@VERSION@/$version/" -e "s/@INSTALLED_SIZE@/$installed_size/" \
    "$here/DEBIAN/control" > "$root/DEBIAN/control"
install -m 0755 "$here/DEBIAN/postinst" "$root/DEBIAN/postinst"
install -m 0755 "$here/DEBIAN/postrm" "$root/DEBIAN/postrm"
install -m 0644 "$here/DEBIAN/triggers" "$root/DEBIAN/triggers"

mkdir -p "$out"
deb="$out/openmediavault-lcd4linux_${version}-1_all.deb"
dpkg-deb --build --root-owner-group -Zxz "$root" "$deb"
echo "Built $deb"
