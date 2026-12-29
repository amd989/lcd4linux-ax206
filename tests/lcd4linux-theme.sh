#!/bin/sh
# Tests lcd4linux-theme in a scratch folder: a copy of the script with its
# paths pointed there, and stand-ins for systemctl and id. No root needed.
#
# Usage: tests/lcd4linux-theme.sh [awk to use]
set -u

here=$(cd "$(dirname "$0")" && pwd)
repo=$here/..
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

etc=$work/etc
bin=$work/bin
mkdir -p "$bin" "$work/usb"
[ $# -gt 0 ] && printf '#!/bin/sh\nexec %s "$@"\n' "$1" > "$bin/awk"
# Services in $work/running are active; every other call is recorded.
cat > "$bin/systemctl" <<EOF
#!/bin/sh
if [ "\$1" = is-active ]; then
    for s; do :; done
    grep -qx "\$s" "$work/running" 2>/dev/null; exit
fi
echo "\$*" >> "$work/systemctl"
EOF
# As root: -u says 0, and install doesn't need to change the owner.
cat > "$bin/id" <<EOF
#!/bin/sh
case "\$1" in -u) cat "$work/uid" ;; *) $(command -v id) -gn ;; esac
EOF
chmod +x "$bin"/*
PATH=$bin:$PATH
echo 0 > "$work/uid"

sed -e "s|^    DATA_DIR=/usr/share/lcd4linux$|    DATA_DIR=$(cd "$repo" && pwd)|" \
    -e "s|^    CONFIG_DIR=/etc/lcd4linux$|    CONFIG_DIR=$etc|" \
    -e "s|^USB_DEVICES=.*|USB_DEVICES=$work/usb|" "$repo/lcd4linux-theme" > "$work/lcd4linux-theme"
grep -q "^    CONFIG_DIR=$etc$" "$work/lcd4linux-theme" || { echo "The script's paths were not replaced"; exit 1; }

failed=0
ok() { echo "ok: $1"; }
fail() { echo "FAIL: $1"; [ -n "${out-}" ] && echo "$out" | sed 's/^/    /'; failed=$((failed + 1)); }
check() { name=$1; shift; if "$@"; then ok "$name"; else fail "$name"; fi; }
theme() { out=$(sh "$work/lcd4linux-theme" "$@" 2>&1); }
mode() { stat -c %a "$1"; }
said() { echo "$out" | grep -qF -- "$1"; }
not() { ! "$@"; }

plug() { # plug <path> [vendor]: a USB device as sysfs shows it
    mkdir -p "$work/usb/$1"
    echo "${2:-1908}" > "$work/usb/$1/idVendor"
    echo 0102 > "$work/usb/$1/idProduct"
}
reset() { rm -rf "$etc" "$work/systemctl" "$work/running" "$work/usb"; mkdir -p "$etc" "$work/usb"; }
port_of() { sed -n "s/^[[:space:]]*Port[[:space:]]*'\(usb[^']*\)'.*/\1/p" "$1"; }
backups() { ls "$1".bak.* 2>/dev/null | wc -l; }
conf=$etc/lcd4linux.conf
front=$etc/displays/front/lcd4linux.conf

# The rules, shared with the web server's tests. "taken" lists VNC ports of other displays.
for case in "$here"/display-settings/*/; do
    reset
    cp "$case/current.conf" "$conf"
    for port in $(cat "$case/taken" 2>/dev/null); do
        mkdir -p "$etc/displays/vnc$port"
        printf "Display dpf {\nDriver 'DPF'\n}\nDisplay VNC {\nDriver 'VNC'\nPort '%s'\n}\nDisplay 'dpf'\nMirror 'VNC'\n" "$port" > "$etc/displays/vnc$port/lcd4linux.conf"
    done
    mkdir -p "$work/data/themes/Case"
    cp "$case/theme.conf" "$work/data/themes/Case/theme.conf"
    sed "s|^    DATA_DIR=.*|    DATA_DIR=$work/data|" "$work/lcd4linux-theme" > "$work/case-theme"
    out=$(sh "$work/case-theme" apply Case 2>&1)
    check "$(basename "$case")" cmp "$case/expected.conf" "$conf"
done

# Every shipped theme: byte for byte the same when there is nothing to change.
bad=
for dir in "$repo"/themes/*/; do
    name=$(basename "$dir")
    file=$(ls "$dir"*.conf | head -1)
    reset
    theme apply "$name"
    cmp -s "$file" "$conf" || bad="$bad $name"
    theme apply "$name"
    cmp -s "$file" "$conf" && [ "$(backups "$conf")" -eq 0 ] || bad="$bad $name(again)"
done
out=$bad
check "shipped themes are applied unchanged" test -z "$bad"

# Two displays with the same theme must not share a file: each would see the
# other's last sample. This runs the part of each command that names the file,
# with every variable of the theme standing for the disk sda.
temp_files() { # <display>
    grep -h "exec(.*f=/tmp/" "$repo"/themes/*/*.conf | sed "s/' \. [a-z0-9_]* \. '/sda/g; s/.*exec('\(f=[^;]*\);.*/\1/" |
        while read -r assignment; do LCD4LINUX_DISPLAY=$1 sh -c "$assignment; echo \$f"; done | sort -u
}
out=$(temp_files "")
check "the first display keeps its temp files" test "$(echo $out)" = "/tmp/lcd_io_sda /tmp/lcd_io_sda_r /tmp/lcd_io_sda_w"
out=$(temp_files front)
check "another display has its own" test "$(echo $out)" = "/tmp/lcd_io_frontsda /tmp/lcd_io_frontsda_r /tmp/lcd_io_frontsda_w"

# One display, as before.
reset
echo lcd4linux-ax206 > "$work/running"
theme apply SimpleBlue
check "the config is private" test "$(stat -c %a "$conf")" = 600
check "the marker names the theme" test "$(cat "$etc/.current-theme")" = SimpleBlue
check "the running service is restarted" test "$(cat "$work/systemctl")" = "restart lcd4linux-ax206"
theme current
check "current names the theme" test "$out" = "Current theme: SimpleBlue"
for n in 1 2 3; do echo "# mine $n" >> "$conf"; cp "$conf" "$work/mine$n"; theme apply SimpleBlue; done
all=yes
for n in 1 2 3; do
    found=no
    for b in "$conf".bak.*; do cmp -s "$b" "$work/mine$n" && found=yes; done
    [ $found = yes ] || all=no
done
check "every replaced config has its own backup" test $all = yes
echo 1000 > "$work/uid"; theme apply SimpleRed; echo 0 > "$work/uid"
check "applying needs root" said "requires root"

# Showing and changing the port.
reset
theme apply SimpleBlue
theme port
check "port shows the port" test "$out" = usb0
theme port usb:1-5
check "port sets the port" test "$(port_of "$conf")" = usb:1-5
check "port makes a backup" test "$(backups "$conf")" -eq 1
theme current
check "a new port is not an edited theme" test "$out" = "Current theme: SimpleBlue"
theme apply SimpleRed
check "the port outlives the theme" test "$(port_of "$conf")" = usb:1-5
sed -i 's/^    backlight 7/    backlight 2/' "$conf"
theme port usb:1-6
check "a new port keeps the backlight" grep -qx "    backlight 2" "$conf"
theme apply SimpleBlue
check "the backlight outlives the theme" grep -qx "    backlight 2" "$conf"
theme port usb:1-5
for bad in usb usb:1 usb:1-5x "usb:1-5'" usb10 usb:1-0 usb:1-256 'usb:1-5 '; do
    cp "$conf" "$work/before"
    theme port "$bad"
    if cmp -s "$conf" "$work/before" && said "not a USB port"; then ok "port '$bad' is refused"; else fail "port '$bad' was accepted"; fi
done

# A second display.
reset
plug 1-5; plug 1-6.2; plug 1-7 1d6b
theme apply SimpleBlue
theme add front usb:1-6.2
check "adding waits until the first display is pinned" said "lcd4linux-theme port usb:"
check "and names the connected displays" said "usb:1-6.2"
check "and changes nothing" not test -e "$etc/displays/front"
theme port usb:1-5
theme add front usb:1-6.2 SimpleRed
check "the second display has its own config" test "$(port_of "$front")" = usb:1-6.2
check "it is private" test "$(stat -c %a "$front")" = 600
check "it has its own theme" test "$(cat "$etc/displays/front/.current-theme")" = SimpleRed
check "its service is enabled and started" grep -qx "enable --now lcd4linux-ax206@front" "$work/systemctl"
check "the first display is left alone" test "$(port_of "$conf")" = usb:1-5
theme add front usb:1-8
check "a name is used once" said "already"
theme add back usb:1-5
check "a port is used once" said "already used by the main display"
theme add side usb0
check "a second display needs a physical port" said "not a USB port"
theme port usb:1-6.2
check "the first can't move to the second's port" said "already used by the front display"
theme port usb0
check "the first can't go back to a position" said "physical USB port"
for bad in main .. a/b 'a b' "" -x "$(printf 'a\nb')" @; do
    theme add "$bad" usb:1-9
    if said "not a valid name" || said "Usage"; then ok "name '$bad' is refused"; else fail "name '$bad' was accepted"; fi
done

echo lcd4linux-ax206@front > "$work/running"; : > "$work/systemctl"
theme apply --display front NAS
check "apply --display keeps the port" test "$(port_of "$front")" = usb:1-6.2
check "and restarts that service only" test "$(cat "$work/systemctl")" = "restart lcd4linux-ax206@front"
check "and leaves the first display's theme" test "$(cat "$etc/.current-theme")" = SimpleBlue
theme apply NAS --display=main
check "two VNC mirrors get their own port" grep -q "Port '5901'" "$conf"
theme displays
check "displays lists the first" said "$(printf '  %-14s %-12s %-22s %s' main usb:1-5 NAS stopped)"
check "displays lists the second" said "$(printf '  %-14s %-12s %-22s %s' front usb:1-6.2 NAS running)"
check "displays lists what is connected" said "usb:1-6.2"
check "displays skips other devices" not said "usb:1-7"
theme apply --display nope NAS
check "an unknown display is refused" said "no display called 'nope'"
grep -v "Port" "$front" > "$work/noport"; cp "$work/noport" "$front"
theme apply --display front SimpleRed
check "a second display without a port keeps its config" cmp -s "$work/noport" "$front"
theme port --display front usb:1-6.2
check "and can be given one" test "$(port_of "$front")" = usb:1-6.2

: > "$work/systemctl"; cp "$front" "$work/before"
theme remove front
check "remove stops the service" grep -qx "disable --now lcd4linux-ax206@front" "$work/systemctl"
check "remove takes the display off the list" not test -e "$front"
kept=no; for b in "$front".bak.*; do cmp -s "$b" "$work/before" && kept=yes; done
check "remove keeps the config as a backup" test $kept = yes
theme remove main
check "the main display can't be removed" said "can't be removed"
theme add front usb:1-6.2
check "a removed display can be added again" test "$(port_of "$front")" = usb:1-6.2

# Whoever runs it may have a umask of 0. lcd4linux runs the commands in a config
# as root, so nobody else may write next to it.
reset
umask 0
theme apply SimpleBlue
theme port usb:1-5
theme add front usb:1-6 SimpleRed
umask 022
check "without a umask, the folder of the displays is safe" test "$(mode "$etc/displays")" = 755
check "and the folder of a display" test "$(mode "$etc/displays/front")" = 755
check "and the marker of the first display" test "$(mode "$etc/.current-theme")" = 644
check "and the marker of an added display" test "$(mode "$etc/displays/front/.current-theme")" = 644
check "and the configs are private" test "$(mode "$conf") $(mode "$front")" = "600 600"
reset
umask 077
theme apply SimpleBlue
theme port usb:1-5
theme add front usb:1-6 SimpleRed
umask 022
check "a strict umask gives the same modes" test "$(mode "$etc/displays") $(mode "$etc/displays/front") $(mode "$etc/displays/front/.current-theme")" = "755 755 644"

# Upgrading the package repairs what older versions left behind, the folder of
# a removed display included. This runs its postinst on the scratch folder.
sed -e "s|/etc/lcd4linux|$etc|g" -e "s|/run/systemd/system|$work/no-systemd|g" "$repo/debian/lcd4linux-ax206.postinst" > "$work/postinst"
upgrade() { out=$(sh "$work/postinst" configure 0.19.0-1 2>&1); }
echo "secret" > "$work/outside"; chmod 666 "$work/outside"
mkdir -p "$etc/displays/removed" "$etc/private"
cp "$front" "$etc/displays/removed/lcd4linux.conf.bak.1"
ln -s "$work/outside" "$etc/displays/removed/link"
echo SimpleRed > "$etc/displays/front/.omv-theme"
chmod 777 "$etc/displays" "$etc/displays/front" "$etc/displays/removed"
chmod 666 "$etc/.current-theme" "$etc/displays/front/.current-theme" "$etc/displays/front/.omv-theme"
chmod 700 "$etc/private"
chmod 640 "$conf"
cp -p "$conf" "$work/main"; cp -p "$front" "$work/front"
upgrade
check "the upgrade works" test -z "$out"
check "it leaves nothing others can write to" test -z "$(find "$etc" ! -type l -perm /022)"
check "folders become 755" test "$(mode "$etc/displays") $(mode "$etc/displays/front") $(mode "$etc/displays/removed")" = "755 755 755"
check "markers become 644" test "$(mode "$etc/.current-theme") $(mode "$etc/displays/front/.current-theme") $(mode "$etc/displays/front/.omv-theme")" = "644 644 644"
check "configs keep their contents" cmp "$conf" "$work/main"
check "those of added displays too" cmp "$front" "$work/front"
check "safe modes stay as they were" test "$(mode "$etc/private") $(mode "$conf") $(mode "$front")" = "700 640 600"
check "nothing outside is changed through a link" test "$(mode "$work/outside")" = 666
theme displays
check "the displays are still there" said "usb:1-6"
rm -rf "$etc"
upgrade
check "an upgrade without the folder works" test -z "$out"

echo
if [ $failed -gt 0 ]; then echo "$failed checks failed"; exit 1; fi
echo "All passed"
