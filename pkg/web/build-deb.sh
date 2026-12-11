#!/bin/sh
# Builds the lcd4linux-ax206-web .deb for one architecture: a self-contained
# build of ThemeEditor.Web (no .NET install needed on the target) plus a
# systemd unit that is installed but not enabled.
#
# Usage: pkg/web/build-deb.sh <version> <amd64|arm64|armhf> <output-dir>
# Run from the repository root. Needs the .NET 10 SDK and dpkg-deb.
set -eu

version=$1
arch=$2
out=$3

case "$arch" in
    amd64) rid=linux-x64 ;;
    arm64) rid=linux-arm64 ;;
    armhf) rid=linux-arm ;;
    *) echo "Unknown architecture: $arch" >&2; exit 1 ;;
esac

here=$(cd "$(dirname "$0")" && pwd)
root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT

app="$root/usr/lib/lcd4linux-ax206-web"
# Single file, but native libraries (libSkiaSharp.so) stay next to it: a
# bundled native library is extracted under $HOME at startup, and a system
# service has no home directory to extract into.
dotnet publish ThemeEditor.Web/ThemeEditor.Web.csproj \
    -c Release -r "$rid" --self-contained \
    -p:PublishSingleFile=true \
    -p:EnableCompressionInSingleFile=true \
    -p:DebugType=None \
    -p:Version="$version" \
    -o "$app"

# Set modes explicitly rather than trusting the checkout's.
find "$app" -type d -exec chmod 0755 {} +
find "$app" -type f -exec chmod 0644 {} +
chmod 0755 "$app/ThemeEditor.Web"

install -D -m 0644 "$here/lcd4linux-ax206-web.service" "$root/usr/lib/systemd/system/lcd4linux-ax206-web.service"
install -D -m 0644 "$here/README.Debian" "$root/usr/share/doc/lcd4linux-ax206-web/README.Debian"
install -D -m 0644 "$here/copyright" "$root/usr/share/doc/lcd4linux-ax206-web/copyright"

mkdir -p "$root/DEBIAN"
installed_size=$(du -sk --exclude=DEBIAN "$root" | cut -f1)
sed -e "s/@VERSION@/$version/" -e "s/@ARCH@/$arch/" -e "s/@INSTALLED_SIZE@/$installed_size/" \
    "$here/control" > "$root/DEBIAN/control"
for script in postinst prerm postrm; do
    install -m 0755 "$here/$script" "$root/DEBIAN/$script"
done

mkdir -p "$out"
deb="$out/lcd4linux-ax206-web_${version}-1_${arch}.deb"
dpkg-deb --build --root-owner-group -Zxz "$root" "$deb"
echo "Built $deb"
