#!/bin/sh
# Tests how the DPF driver picks a display from its Port setting, by running
# the real lcd4linux against a fake USB library (fake_libusb.c).
#
# Usage: tests/dpf-ports.sh [path to lcd4linux]
# Needs a C compiler and the libusb-1.0 headers. No display or root needed.
set -u

here=$(cd "$(dirname "$0")" && pwd)
lcd4linux=${1:-$here/../lcd4linux}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

${CC:-cc} -Wall -Wextra -shared -fPIC -o "$work/fake_libusb.so" "$here/fake_libusb.c" || exit 1

# start <name> <port> <backlight> <usb devices>: runs lcd4linux in the
# background with that Port. The backlight value tells displays apart.
start() {
    cat > "$work/$1.conf" <<EOF
Display dpf {
    Driver 'DPF'
    Port '$2'
    Font '6x8'
    Backlight $3
}
Widget Hello {
    class 'Text'
    expression 'hello'
    width 5
}
Layout Main {
    Row1.Col1 'Hello'
}
Display 'dpf'
Layout 'Main'
EOF
    chmod 600 "$work/$1.conf"
    mkdir -p "$usb"
    FAKE_USB=$4 FAKE_USB_DIR=$usb LD_PRELOAD=$work/fake_libusb.so \
        timeout 20 "$lcd4linux" -F -f "$work/$1.conf" > "$work/$1.out" 2>&1 &
    pid=$!
}

# settle <pid>: waits until lcd4linux drives a display or gives up.
settle() {
    tries=0
    while kill -0 "$1" 2>/dev/null && ! grep -qs picture "$usb"/*.log && [ $tries -lt 100 ]; do
        sleep 0.05
        tries=$((tries + 1))
    done
}

fail() {
    echo "FAIL: $*"
    sed 's/^/    /' "$work/$name.out"
    : > "$work/$name.failed"
}

check_leaks() {
    if grep -q LEAK "$work/$1.out"; then fail "$name: $(grep LEAK "$work/$1.out")"; fi
}

# opens <port> <expected path> <usb devices>
opens() {
    settle "$pid"
    got=$(grep -l '^backlight 3$' "$usb"/*.log 2>/dev/null | sed 's|.*/||; s|\.log$||' | tr '\n' ' ')
    kill "$pid" 2>/dev/null
    wait "$pid"
    if [ "$got" = "$2 " ]; then echo "ok: Port '$1' with [$3] opens $2"
    else fail "Port '$1' with [$3] opened '$got', expected '$2'"; fi
    check_leaks "$name"
}

# refuses <port> <expected message> <usb devices>
refuses() {
    settle "$pid"
    kill "$pid" 2>/dev/null
    wait "$pid"
    if ls "$usb"/*.log >/dev/null 2>&1; then fail "Port '$1' with [$3] opened a display"
    elif ! grep -qF "$2" "$work/$name.out"; then fail "Port '$1' with [$3] did not say '$2'"
    else echo "ok: Port '$1' with [$3] is refused"; fi
    check_leaks "$name"
}

# Every case runs in its own background shell with its own set of displays.
n=0
case_() {
    n=$((n + 1))
    (
        name=case$n
        usb=$work/$name.usb
        start "$name" "$2" 3 "$4"
        "$1" "$2" "$3" "$4"
    ) &
}

# By position, as always.
case_ opens usb0 1-5 "1-5 1-6"
case_ opens usb1 1-6 "1-5 1-6"
case_ opens dpf0 1-5 "1-5 1-6"
case_ opens dpf1 1-6 "1-5 1-6"
case_ opens usb0 1-6 "x1-5 1-6"
case_ opens usb0 1-5 "n1-5"
case_ refuses usb1 "no matching USB device 'usb1'" "1-5"
case_ refuses usb0 "no matching USB device 'usb0'" ""

# By physical port, whatever order libusb lists them in.
case_ opens usb:1-5 1-5 "1-5 1-6"
case_ opens usb:1-5 1-5 "1-6 1-5"
case_ opens usb:1-6 1-6 "1-5 1-6"
case_ opens usb:2-5 2-5 "1-5 2-5"
case_ opens usb:1-12 1-12 "1-1 1-2 1-12"
case_ opens usb:2-1.4 2-1.4 "2-1 2-1.4.3 2-1.4"
case_ opens usb:1-1.2.3.4.5.6.7 1-1.2.3.4.5.6.7 "1-1 1-1.2.3.4.5.6.7"

# A missing display is never replaced by the other one.
case_ refuses usb:1-6 "no matching USB device 'usb:1-6'" "1-5"
case_ refuses usb:1-6 "no matching USB device 'usb:1-6'" "1-5 x1-6"
case_ refuses usb:1-6 "no matching USB device 'usb:1-6'" "n1-6"
case_ refuses usb:2-1 "no matching USB device 'usb:2-1'" "2-1.4"

for port in usb usb10 usbx usb: usb:1 usb:1- usb:-5 usb:1-5. usb:1-5x usb:1-.5 usb:1-0 usb:0-1 \
            usb:1-256 usb:256-1 usb:1-1..2 usb:+1-5 "usb:1- 5" usb:1-1.1.1.1.1.1.1.1 dpf:1-5 usb:4294967297-5; do
    case_ refuses "$port" "wrong device '$port'" "1-5"
done

# Error paths. check_leaks runs after each of them.
case_ opens usb0 1-6 "e1-5 1-6"
case_ refuses usb0 "failed to open usb device 'usb0'" "o1-5"
case_ refuses usb0 "error reading LCD dimensions" "d1-5"
wait

# With no device list there is nothing to free, but the context still is.
name=nolist usb=$work/nolist.usb
export FAKE_USB_LIST_FAILS=1
start $name usb0 3 "1-5"
unset FAKE_USB_LIST_FAILS
refuses usb0 "failed to list USB devices" "no device list"

# The log says which physical port each display is on.
name=ports usb=$work/ports.usb
start $name usb0 3 "1-5 n1-9 2-1.4"
settle "$pid"
kill "$pid"; wait "$pid"
for line in "found AX206 usb0 at usb:1-5" "found AX206 usb1 at an unknown port" "found AX206 usb2 at usb:2-1.4"; do
    if grep -qF "$line" "$work/$name.out"; then echo "ok: the log says '$line'"
    else fail "the log does not say '$line'"; fi
done

# Two processes, two displays, and libusb listing them in a different order
# for each. Then a third process that wants a display already in use.
name=second usb=$work/two.usb
start first usb:1-5 2 "1-5 1-6"; first=$pid
start second usb:1-6 6 "1-6 1-5"; second=$pid
tries=0
while [ $tries -lt 100 ] && ! { grep -qs picture "$usb/1-5.log" && grep -qs picture "$usb/1-6.log"; }; do
    sleep 0.05
    tries=$((tries + 1))
done
start third usb:1-5 7 "1-5 1-6"; third=$pid
wait "$third"
if grep -q "failed to claim usb device" "$work/third.out"; then echo "ok: a display in use is not taken over"
else name=third; fail "a display in use was opened again"; fi
check_leaks third
if kill -0 "$first" 2>/dev/null && kill -0 "$second" 2>/dev/null; then echo "ok: two processes run side by side"
else fail "one of the two processes stopped"; fi
kill "$first" "$second" 2>/dev/null; wait "$first" "$second"
if [ "$(grep backlight "$usb/1-5.log" | sort -u)" = "backlight 2" ] &&
   [ "$(grep backlight "$usb/1-6.log" | sort -u)" = "backlight 6" ]; then
    echo "ok: each process drives its own display"
else fail "the displays got mixed up"; fi
check_leaks first
check_leaks second

failed=$(ls "$work"/*.failed 2>/dev/null | wc -l)
echo
if [ "$failed" -gt 0 ]; then echo "$failed cases failed"; exit 1; fi
echo "All passed"
