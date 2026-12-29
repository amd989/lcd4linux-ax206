#!/bin/sh
# Tests which configs lcd4linux agrees to load, by who owns them and who can
# write to them. A config can run commands, so one that another user controls
# must be refused. Runs the real program against a fake USB library
# (fake_libusb.c), with a config that runs a command.
#
# Usage: tests/config-owner.sh [path to lcd4linux]
# Needs a C compiler and the libusb-1.0 headers. Run it as root to include the
# cases with other owners; those also need setpriv, from util-linux.
set -u
umask 022

here=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
# Other users run lcd4linux too, and may not be able to reach the source tree.
chmod 755 "$work"
cp "${1:-$here/../lcd4linux}" "$work/lcd4linux" || exit 1

${CC:-cc} -Wall -Wextra -shared -fPIC -o "$work/fake_libusb.so" "$here/fake_libusb.c" || exit 1

me=$(id -u)
other=12345
another=12346
failed=0
n=0

# config <mode> [owner]: makes a config in a new folder, $dir, and points $conf
# at it. Its command leaves a file called "ran".
config() {
    n=$((n + 1))
    dir=$work/case$n
    conf=$dir/lcd4linux.conf
    mkdir -m 777 "$dir" "$dir/out"
    chmod 777 "$dir/out"
    cat > "$conf" <<CONF
Display dpf {
    Driver 'DPF'
    Port 'usb:1-5'
    Font '6x8'
}
Widget Command {
    class 'Text'
    expression exec('touch $dir/out/ran', 1000)
    width 5
}
Layout Main {
    Row1.Col1 'Command'
}
Display 'dpf'
Layout 'Main'
CONF
    chown "${2:-$me}" "$conf" || exit 1
    chmod "$1" "$conf"
}

# run [user]: runs lcd4linux on $conf until its command ran or it exits.
# Leaves its exit status in $status, or "running" if it had to be stopped.
run() {
    as=
    [ "${1:-$me}" = "$me" ] || as="setpriv --reuid=$1 --regid=$1 --clear-groups"
    # shellcheck disable=SC2086 # the command and its options are separate words
    FAKE_USB=1-5 FAKE_USB_DIR=$dir/out LD_PRELOAD=$work/fake_libusb.so \
        $as "$work/lcd4linux" -F -f "$conf" > "$dir/log" 2>&1 &
    pid=$!
    tries=0
    while kill -0 $pid 2>/dev/null && [ ! -e "$dir/out/ran" ] && [ $tries -lt 200 ]; do
        sleep 0.05
        tries=$((tries + 1))
    done
    status=running
    kill $pid 2>/dev/null || status=
    wait $pid
    code=$?
    [ -n "$status" ] || status=$code
}

ok() { echo "ok: $1"; }
fail() {
    echo "FAIL: $1"
    sed 's/^/    /' "$dir/log"
    failed=$((failed + 1))
}

loads() { # <description> [user]
    run "${2:-$me}"
    if [ ! -e "$dir/out/ran" ]; then fail "$1 is not loaded (status $status)"
    elif grep -q "security error" "$dir/log"; then fail "$1 is loaded, but with a complaint"
    else ok "$1 is loaded"; fi
}

refuses() { # <description> <part of the reason> [user]
    run "${3:-$me}"
    if [ -e "$dir/out/ran" ]; then fail "the command in $1 was run"
    elif [ "$status" != 1 ]; then fail "$1 ended with status $status, expected 1"
    elif ! grep "security error" "$dir/log" | grep -qF "$2"; then fail "$1 is refused without saying '$2'"
    else ok "$1 is refused"; fi
}

# Packages install the config as 0644, and themes are applied as 0600.
for mode in 600 640 644 444; do
    config $mode
    loads "a config with mode $mode"
done
for mode in 620 660 664 602 646 666 777; do
    config $mode
    refuses "a config with mode $mode" "chmod go-w"
done

# A link says nothing about who controls the config, so its target counts.
link() { mv "$conf" "$dir/target.conf"; ln -s target.conf "$conf"; }
config 644; link
loads "a link to a safe config"
config 666; link
refuses "a link to a config that anyone can write to" "chmod go-w"

# An empty config, to give every setting with -c. Anyone can write to this one.
config 644
conf=/dev/null
run
if grep -q "missing 'Display' entry" "$dir/log"; then ok "/dev/null is an empty config"
else fail "/dev/null is not accepted as an empty config"; fi

if [ "$me" = 0 ]; then
    config 600 $other
    refuses "a config of another user, run by root," "uid $other"
    config 644 $other; link
    refuses "root's link to a config of another user" "uid $other"
    config 644 $another
    refuses "a config of another user, run by a user," "uid $another" $other
    config 600 $other
    loads "a user's own config, run by that user," $other
    config 644 0
    loads "root's config, run by a user," $other
else
    echo "skipped: configs of other users (run this as root to include them)"
fi

echo
if [ $failed -gt 0 ]; then echo "$failed cases failed"; exit 1; fi
echo "All passed"
