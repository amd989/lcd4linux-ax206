#!/bin/sh
# Tests that netdev() follows the counters in /proc/net/dev, with a few and
# with many interfaces, by running the real lcd4linux on a fake /proc/net/dev
# (fake_netdev.c).
#
# Some Linux kernels (seen with 6.14) refuse to seek in /proc/net files. A
# plugin that keeps the file open and rewinds it then returns the first
# counters forever, so every case also runs with seeking turned off.
#
# Usage: tests/netdev.sh [path to lcd4linux]
# Needs a C compiler. No display, network or root needed.
set -u

here=$(cd "$(dirname "$0")" && pwd)
lcd4linux=${1:-$here/../lcd4linux}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

${CC:-cc} -Wall -Wextra -shared -fPIC -o "$work/fake_netdev.so" "$here/fake_netdev.c" -ldl || exit 1

cat > "$work/conf" <<CONF
Display none {
    Driver 'NULL'
}
Display 'none'
CONF
chmod 600 "$work/conf"

rounds=4
step=100000

# counter <round>: the bytes received by then, too large for 32 bits
counter() { echo $((164137681034 + $1 * step)); }

# write_netdev <interfaces> <bytes>: written in place, because a process that
# has /proc/net/dev open sees the new counters too. The interface that counts
# comes last, so all of the file has to be read.
write_netdev() {
    awk -v n="$1" -v bytes="$2" 'BEGIN {
        print "Inter-|   Receive                                                |  Transmit"
        print " face |bytes    packets errs drop fifo frame compressed multicast|bytes    packets errs drop fifo colls carrier compressed"
        row = "%6s: %s       0    0    0    0     0          0         0        0       0    0    0    0     0       0          0\n"
        for (i = 1; i < n; i++) printf row, "veth" i, 0
        printf row, "enp93s0", bytes
    }' > "$dev"
}

# answers <count>: waits up to 5 seconds until lcd4linux gave that many.
answers() {
    tries=0
    until [ "$(grep -c "'" "$dev.out")" -ge "$1" ]; do
        [ $tries -lt 100 ] || return 1
        sleep 0.05
        tries=$((tries + 1))
    done
}

# ask <interfaces>: moves the counter on, then asks for the rate and the
# counter, every 0.2 seconds.
ask() {
    round=1
    while [ $round -le $rounds ]; do
        write_netdev "$1" "$(counter $round)"
        echo "precision(netdev('enp93s0', 'Rx_bytes', 100), 0) . ' ' . precision(netdev('enp93s0', 'Rx_bytes', 0), 0)"
        answers $round || return
        sleep 0.2
        round=$((round + 1))
    done
}

# check <interfaces> <seeks>
check() {
    dev=$work/$1.$2
    if [ "$2" = 1 ]; then name="$1 interfaces"; else name="$1 interfaces, no seeking"; fi
    : > "$dev.out"
    ask "$1" | FAKE_NETDEV=$dev FAKE_NETDEV_SEEKS=$2 LD_PRELOAD=$work/fake_netdev.so \
        timeout 30 "$lcd4linux" -ii -f "$work/conf" > "$dev.out" 2>&1

    # The first rate has nothing to compare with. The others are one step in
    # 0.2 seconds or a little more.
    round=1
    problem=
    while [ $round -le $rounds ]; do
        answer=$(sed -n "s/.*'\([0-9]* [0-9]*\)'.*/\1/p" "$dev.out" | sed -n "${round}p")
        rate=${answer% *}
        bytes=${answer#* }
        [ "$bytes" = "$(counter $round)" ] ||
            problem="$problem; read $round returned '$bytes' bytes, expected $(counter $round)"
        if [ $round -gt 1 ] && ! { [ "${rate:-0}" -gt 0 ] && [ "$rate" -le $((step * 5)) ]; }; then
            problem="$problem; read $round returned a rate of '$rate', expected 1 to $((step * 5))"
        fi
        round=$((round + 1))
    done
    if [ -z "$problem" ]; then echo "ok: $name"; return; fi
    echo "FAIL: $name: ${problem#; }"
    : > "$dev.failed"
}

for interfaces in 3 120; do
    for seeks in 1 0; do
        check $interfaces $seeks &
    done
done
wait

failed=$(ls "$work"/*.failed 2>/dev/null | wc -l)
echo
if [ "$failed" -gt 0 ]; then echo "$failed cases failed"; exit 1; fi
echo "All passed"
