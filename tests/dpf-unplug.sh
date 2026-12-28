#!/bin/sh
# Tests what lcd4linux does when its AX206 display is unplugged, by running
# the real program against a fake USB library (fake_libusb.c).
#
# Usage: tests/dpf-unplug.sh [path to lcd4linux]
# Needs a C compiler and the libusb-1.0 headers. No display or root needed.
set -u

here=$(cd "$(dirname "$0")" && pwd)
lcd4linux=${1:-$here/../lcd4linux}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

${CC:-cc} -Wall -Wextra -shared -fPIC -o "$work/fake_libusb.so" "$here/fake_libusb.c" || exit 1

# start <layout>: runs lcd4linux in the background on the display at 1-6, with
# another display at 1-5. The Busy layout keeps drawing, Still draws once.
# Not run through timeout(1): not every version passes on the exit status.
start() {
    cat > "$usb.conf" <<CONF
Display dpf {
    Driver 'DPF'
    Port 'usb:1-6'
    Font '6x8'
    Backlight 3
}
Widget Blink {
    class 'Text'
    expression test::onoff(0)
    width 5
    update 50
}
Widget Hello {
    class 'Text'
    expression 'hello'
    width 5
}
Layout Busy {
    Row1.Col1 'Blink'
}
Layout Still {
    Row1.Col1 'Hello'
}
Display 'dpf'
Layout '$1'
CONF
    chmod 600 "$usb.conf"
    FAKE_USB="1-5 1-6" FAKE_USB_DIR=$usb LD_PRELOAD=$work/fake_libusb.so \
        "$lcd4linux" -F -f "$usb.conf" >> "$usb.out" 2>&1 &
    pid=$!
}

# wait_for <command>: retries it for up to 5 seconds.
wait_for() {
    tries=0
    until "$@"; do
        [ $tries -lt 100 ] || return 1
        sleep 0.05
        tries=$((tries + 1))
    done
}

pictures() { cat "$usb/1-6.log" 2>/dev/null | grep -c '^picture'; }
drew_more_than() { [ "$(pictures)" -gt "$1" ]; }
exited() { ! kill -0 "$pid" 2>/dev/null; }
logged() { grep -qs "$1" "$usb/1-6.log"; }

fail() {
    echo "FAIL: $name: $*"
    sed 's/^/    /' "$usb.out" | tail -n 15
    : > "$usb.failed"
}

# stop: ends lcd4linux the way systemd does and leaves its exit status in $status.
stop() {
    kill "$pid" 2>/dev/null
    if ! wait_for exited; then
        fail "it did not stop"
        kill -9 "$pid" 2>/dev/null
    fi
    wait "$pid"
    status=$?
}

check_the_rest() {
    if grep -q LEAK "$usb.out"; then fail "$(grep LEAK "$usb.out")"; fi
    if [ -e "$usb/1-5.log" ]; then fail "it used the other display"; fi
    [ -e "$usb.failed" ] || echo "ok: $name"
}

# Exiting with an error is what makes systemd (Restart=on-failure) start it
# again, and starting again is what brings the display back.
replugged() {
    start Busy
    wait_for drew_more_than 3 || fail "it never drew anything"
    : > "$usb/1-6.unplugged"
    if ! wait_for exited; then
        logged '^gone' || fail "it never used the unplugged display"
        # Shows the bug: the display is back, but nothing is drawn on it.
        before=$(pictures)
        rm "$usb/1-6.unplugged"
        if wait_for drew_more_than "$before"; then fail "it kept running"
        else fail "the display stays blank after it is plugged back in"; fi
        stop
        return
    fi
    wait "$pid"
    status=$?
    [ $status -eq 1 ] || fail "it exited with $status, expected 1"
    [ "$(grep -c 'unplugged' "$usb.out")" -eq 1 ] || fail "it did not say once that the display was unplugged"

    # Started again while the display is still away.
    start Busy
    wait_for exited || fail "it started without its display"
    stop
    [ $status -eq 1 ] || fail "without its display it exited with $status, expected 1"

    before=$(pictures)
    rm "$usb/1-6.unplugged"
    start Busy
    wait_for drew_more_than "$((before + 3))" || fail "it did not draw after the display was back"
    stop
    [ $status -eq 0 ] || fail "it exited with $status after a normal stop, expected 0"
}

# glitch <libusb error>: one failed transfer from a display that is still there.
glitch() {
    start Busy
    wait_for drew_more_than 3 || fail "it never drew anything"
    echo "$1" > "$usb/1-6.glitch.new"
    mv "$usb/1-6.glitch.new" "$usb/1-6.glitch"
    wait_for logged "^glitch $1" || fail "the transfer never failed"
    wait_for drew_more_than "$(($(pictures) + 3))" || fail "it stopped drawing"
    if exited; then fail "it exited"; fi
    stop
    [ $status -eq 0 ] || fail "it exited with $status after a normal stop, expected 0"
}

# Stopping the service is not a failure, even if that is when it notices.
stopped_while_unplugged() {
    start Still
    wait_for drew_more_than 0 || fail "it never drew anything"
    sleep 0.5
    : > "$usb/1-6.unplugged"
    stop
    logged '^gone' || fail "it did not use the display while stopping"
    [ $status -eq 0 ] || fail "it exited with $status, expected 0"
}

# Every case runs in its own background shell with its own set of displays.
n=0
case_() {
    n=$((n + 1))
    (
        name=$1
        usb=$work/case$n
        shift
        mkdir "$usb"
        "$@"
        check_the_rest
    ) &
}

case_ "a display that is unplugged and plugged back in is used again" replugged
case_ "an I/O error does not stop it" glitch -1
case_ "a timeout does not stop it" glitch -7
case_ "a stalled endpoint does not stop it" glitch -9
case_ "an unknown error does not stop it" glitch -99
case_ "stopping it while the display is unplugged is not a failure" stopped_while_unplugged
wait

failed=$(ls "$work"/*.failed 2>/dev/null | wc -l)
echo
if [ "$failed" -gt 0 ]; then echo "$failed cases failed"; exit 1; fi
echo "All passed"
