#!/bin/bash
# Tests the openmediavault plugin on a real openmediavault: an upgrade of a
# configured system, then added displays through the plugin's RPC and deploy.
#
# It installs packages, changes the config database and hides the USB devices,
# so run it as root on a throwaway system with systemd, such as a container:
#
#   tests/omv-plugin.sh <old .debs> <new .debs> <fake_libusb.so> --throwaway
#
# The folders each hold the lcd4linux-ax206, -themes, -web and plugin packages.
# fake_libusb.so is tests/fake_libusb.c, built as that file describes.
set -u

[ $# -eq 4 ] && [ "$4" = --throwaway ] || { sed -n '2,13p' "$0"; exit 1; }
old=$1 new=$2 fake=$3
etc=/etc/lcd4linux
main=lcd4linux-ax206

failed=0
check() { # <description> <command...>
    local what=$1; shift
    if "$@" >/tmp/check.out 2>&1; then echo "ok    $what"; else echo "FAIL  $what"; sed 's/^/        /' /tmp/check.out | tail -5; failed=$((failed + 1)); fi
}
rpc() { omv-rpc -u admin LCD4Linux "$1" "${2:-null}" 2>&1 | sed 's/,"trace":.*//'; return "${PIPESTATUS[0]}"; }
refused() { # <part of the reason> <method> <params>
    local out; out=$(rpc "$2" "$3") && { echo "accepted: $out"; return 1; }
    case "$out" in *"$1"*) ;; *) echo "$out" | head -3; return 1 ;; esac
}
# With a umask of 0, so that nothing relies on the one it is run with.
deploy() { (umask 0; omv-salt deploy run --quiet lcd4linux) >/tmp/deploy.out 2>&1 || { grep -B2 -A12 -E "Result: False|rror" /tmp/deploy.out | head -40 | grep . || tail -20 /tmp/deploy.out; return 1; }; }
unchanged_by_deploy() { deploy; grep -E "changed=" /tmp/deploy.out && return 1; return 0; }
# With several units, systemctl is content when one of them matches.
running() { for unit; do systemctl is-active "$unit" || return 1; done; }
at_boot() { for unit; do systemctl is-enabled "$unit" || return 1; done; }
not() { ! "$@"; }
install_debs() { dpkg -i "$1"/*.deb >/tmp/dpkg.out 2>&1 || { tail -5 /tmp/dpkg.out; return 1; }; }
settings() { # <enable> <theme> <port>
    printf '{"enable":%s,"theme":"%s","port":"%s","webenable":false,"webport":8085,"webpassword":""}' "$1" "$2" "$3"
}
display() { # <uuid> <enable> <name> <port> <theme>
    printf '{"uuid":"%s","enable":%s,"name":"%s","port":"%s","theme":"%s"}' "$1" "$2" "$3" "$4" "$5"
}
uuid_of() { rpc getDisplayList '{"start":0,"limit":null,"sortfield":null,"sortdir":null}' | python3 -c 'import json,sys; print(next(d["uuid"] for d in json.load(sys.stdin)["data"] if d["name"] == sys.argv[1]))' "$1"; }
listed() { rpc getDisplayList '{"start":0,"limit":null,"sortfield":null,"sortdir":null}' | python3 -c 'import json,sys; print(" ".join("%s:%s:%s:%s" % (d["name"], d["port"], d["current"], d["running"]) for d in json.load(sys.stdin)["data"]))'; }
dashboard() { omv-rpc -u admin Services getStatus '{}' | python3 -c 'import json,sys; print(next("%s:%s" % (d["enabled"], d["running"]) for d in json.load(sys.stdin)["data"] if d["name"] == "lcd4linux"))'; }
# lcd4linux runs the commands in a config as root, so only root may write there.
only_root_writes() { find $etc ! -type l \( -perm /022 -o ! -user root \) -exec ls -ld {} + | tee /tmp/writable; test ! -s /tmp/writable; }
modes() { stat -c %a "$@" | xargs; }
same() { [ "$1" = "$2" ] || { echo "got:      $1"; echo "expected: $2"; return 1; }; }
# A page below the settings page's address stops the settings page from loading
# the saved settings, so that saving it would reset them.
nested_routes() { grep -l 'url: "/services/lcd4linux/' /usr/share/openmediavault/workbench/route.d/*lcd4linux*; }
section() { xmlstarlet sel -t -c /config/services/lcd4linux /etc/openmediavault/config.xml; }
NEW=$(. /etc/default/openmediavault; echo "${OMV_CONFIGOBJECT_NEW_UUID:-fa4b1c66-ef79-11e5-87a0-0002b3a176b4}")

# Two displays, on ports 1-5 and 1-6.
mount -t tmpfs tmpfs /sys/bus
for port in 1-5 1-6 1-7; do
    mkdir -p /sys/bus/usb/devices/$port
    echo 1908 > /sys/bus/usb/devices/$port/idVendor
    echo 0102 > /sys/bus/usb/devices/$port/idProduct
done
mkdir -p /fake
cp "$fake" /usr/lib/fake_libusb.so
for unit in $main.service $main@.service; do
    mkdir -p "/etc/systemd/system/$unit.d"
    printf '[Service]\nEnvironment=LD_PRELOAD=/usr/lib/fake_libusb.so "FAKE_USB=1-5 1-6 1-7" FAKE_USB_DIR=/fake\n' > "/etc/systemd/system/$unit.d/fake.conf"
done

echo "Upgrade"
check "the old version installs" install_debs "$old"
check "its settings are saved" rpc setSettings '{"enable":true,"theme":"SimpleBlue","webenable":true,"webport":8099,"webpassword":"a<b$c"}'
check "and deployed" deploy
sed -i 's/Orientation [0-9]/Orientation 3/' $etc/lcd4linux.conf
echo "# customized" >> $etc/lcd4linux.conf
cp -p $etc/lcd4linux.conf /tmp/before.conf
# What versions 0.18.0 and 0.19.0 left of a display that was removed.
mkdir -p $etc/displays/gone
cp -p $etc/lcd4linux.conf $etc/displays/gone/lcd4linux.conf.bak.1
chmod 777 $etc/displays $etc/displays/gone
chmod 666 $etc/.current-theme $etc/.omv-theme
section > /tmp/before.xml
check "the new version installs" install_debs "$new"
check "only root can write to the configs after it" only_root_writes
check "folders are 755 and markers 644" same "$(modes $etc/displays $etc/displays/gone $etc/.current-theme $etc/.omv-theme)" "755 755 644 644"
# Without the settings that newer versions added, when they are at their defaults.
known() { sed -e 's|<displays/>||; s|<port></port>||; s|<port/>||; s|<webmcp>0</webmcp>||' | tr -d '\n '; }
check "the saved settings are the same" same "$(section | known)" "$(known < /tmp/before.xml)"
check "an empty list of displays was added" test "$(xmlstarlet sel -t -v 'count(/config/services/lcd4linux/displays)' /etc/openmediavault/config.xml)" = 1
check "no page sits below the settings page" not nested_routes
check "deploying works" deploy
check "and leaves the config alone" cmp $etc/lcd4linux.conf /tmp/before.conf
check "the display runs" running $main
check "no other display runs" test -z "$(systemctl list-units --no-legend "$main@*")"
check "migrating twice adds nothing" bash -c 'omv-confdbadm migrate conf.service.lcd4linux 0.17.0-1 && [ "$(xmlstarlet sel -t -v "count(/config/services/lcd4linux/displays)" /etc/openmediavault/config.xml)" = 1 ]'
check "reading the settings leaves the list out" bash -c '! omv-rpc -u admin LCD4Linux getSettings | grep -q displays'

echo "AI agents"
web=/etc/default/lcd4linux-ax206-web
mcp_answers() { # <http status>
    local code
    for _ in $(seq 30); do
        code=$(curl -s -o /dev/null -w '%{http_code}' -H 'Authorization: Bearer a<b$c' -H 'Content-Type: application/json' \
            -H 'Accept: application/json, text/event-stream' -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' http://localhost:8099/mcp)
        [ "$code" = "$1" ] && return
        sleep 1
    done
    echo "got $code"; return 1
}
agents() { # <true or false> <password>
    printf '{"enable":true,"theme":"SimpleBlue","port":"","webenable":true,"webport":8099,"webpassword":"%s","webmcp":%s}' "$2" "$1"
}
check "making themes is off after the upgrade" grep -qx 'ThemeEditor__Mcp=false' $web
check "and the web UI has no MCP server" mcp_answers 404
check "it can't be turned on without a password" refused "password" setSettings "$(agents true '')"
check "it is turned on" rpc setSettings "$(agents true 'a<b$c')"
check "applying works" deploy
check "the web UI has an MCP server" mcp_answers 200
check "applying again changes nothing" unchanged_by_deploy
check "only root can read the password" same "$(stat -c '%a %U' $web)" "600 root"
check "it is turned off" rpc setSettings "$(agents false 'a<b$c')"
check "applying works" deploy
check "the MCP server is gone" mcp_answers 404

echo "Adding a display"
check "refused until the first display has a port" refused "first display" setDisplay "$(display "$NEW" true front usb:1-6 NAS)"
check "a port that is not one is refused" not rpc setSettings "$(settings true SimpleBlue usb0)"
check "the first display's port is saved" rpc setSettings "$(settings true SimpleBlue usb:1-5)"
check "a display is saved" rpc setDisplay "$(display "$NEW" true front usb:1-6 NAS)"
check "nothing runs before it is applied" not running $main@front
check "applying works" deploy
check "the first display is on its port" same "$(lcd4linux-theme port)" usb:1-5
check "and is otherwise as it was" test "$(diff $etc/lcd4linux.conf /tmp/before.conf | grep -c '^<')" = 1
check "the new display is on its port" same "$(lcd4linux-theme port --display front)" usb:1-6
check "both run" running $main $main@front
check "only root can write to its folder" only_root_writes
check "its folder is 755 and its markers 644" same "$(modes $etc/displays $etc/displays/front $etc/displays/front/.current-theme $etc/displays/front/.omv-theme)" "755 755 644 644"
check "the dashboard shows them running" same "$(dashboard)" True:True
systemctl stop $main@front
check "and not when one has stopped" same "$(dashboard)" True:False
systemctl start $main@front
check "both start at boot" at_boot $main $main@front
sleep 6
check "each drew on its own screen" test -s /fake/1-5.log -a -s /fake/1-6.log
check "it is listed" same "$(listed)" "front:usb:1-6:NAS:True"
check "applying again changes nothing" unchanged_by_deploy
echo "# edited" >> $etc/displays/front/lcd4linux.conf
check "an edited config is left alone" bash -c "omv-salt deploy run --quiet lcd4linux >/dev/null && grep -q '# edited' $etc/displays/front/lcd4linux.conf"
check "the first display's settings keep the list" bash -c "omv-rpc -u admin LCD4Linux setSettings '$(settings true SimpleBlue usb:1-5)' >/dev/null"
check "which is still there" same "$(listed)" "front:usb:1-6:NAS, edited since it was applied:True"

echo "Refusals"
front=$(uuid_of front)
check "a name in use" refused "already" setDisplay "$(display "$NEW" true front usb:1-7 NAS)"
check "the name main" refused "name" setDisplay "$(display "$NEW" true main usb:1-7 NAS)"
for name in '' 'a b' '../x' '-x' "x'y" 'x;id' "$(printf 'a%.0s' {1..33})"; do
    check "the name '$name'" not rpc setDisplay "$(display "$NEW" true "$name" usb:1-7 NAS)"
done
check "the first display's port" refused "main" setDisplay "$(display "$NEW" true back usb:1-5 NAS)"
check "another display's port" refused "front" setDisplay "$(display "$NEW" true back usb:1-6 NAS)"
check "another display's port, for the first" refused "front" setSettings "$(settings true SimpleBlue usb:1-6)"
check "a theme that isn't there" refused "theme" setDisplay "$(display "$NEW" true back usb:1-7 Nope)"
check "a new name for a display" refused "name" setDisplay "$(display "$front" true other usb:1-6 NAS)"
check "users who are not administrators" not omv-rpc -u nobody LCD4Linux getDisplayList '{"start":0,"limit":null,"sortfield":null,"sortdir":null}'

echo "Changes"
check "a new theme and port are saved" rpc setDisplay "$(display "$front" true front usb:1-7 SimpleRed)"
check "its old port is free only once that is applied" refused "front" setSettings "$(settings true SimpleBlue usb:1-6)"
check "applying works" deploy
check "the port changed" same "$(lcd4linux-theme port --display front)" usb:1-7
check "only root can write to the configs" only_root_writes
check "the theme changed" same "$(cat $etc/displays/front/.current-theme)" SimpleRed
check "the edited config was backed up" bash -c "grep -l '# edited' $etc/displays/front/lcd4linux.conf.bak.*"
check "the first display can take the old port" rpc setSettings "$(settings true SimpleBlue usb:1-6)"
check "applying works" deploy
check "and is there" same "$(lcd4linux-theme port)" usb:1-6
check "the display is turned off" rpc setDisplay "$(display "$front" false front usb:1-7 SimpleRed)"
check "applying works" deploy
check "it stopped" not running $main@front
check "and won't start at boot" not at_boot $main@front
check "the first one still runs" running $main
check "which is all the dashboard expects" same "$(dashboard)" True:True
check "the first is turned off and the other on" bash -c "omv-rpc -u admin LCD4Linux setSettings '$(settings false SimpleBlue usb:1-6)' && omv-rpc -u admin LCD4Linux setDisplay '$(display "$front" true front usb:1-7 SimpleRed)'"
check "applying works" deploy
check "only the other runs" bash -c "systemctl is-active $main@front && ! systemctl is-active $main"

echo "Removal"
lcd4linux-theme add byhand usb:1-5 >/dev/null 2>&1
check "a display from the command line keeps its port" refused "byhand" setSettings "$(settings true SimpleBlue usb:1-5)"
check "the display is deleted" rpc deleteDisplay "{\"uuid\":\"$front\"}"
check "applying works" deploy
check "it stopped" not running $main@front
check "its config is gone" test ! -e $etc/displays/front/lcd4linux.conf -a ! -e $etc/displays/front/.omv-theme
check "a backup is left" bash -c "ls $etc/displays/front/lcd4linux.conf.bak.*"
check "the one from the command line still runs" running $main@byhand
check "applying again changes nothing" unchanged_by_deploy
check "the one from the command line can be taken over" rpc setDisplay "$(display "$NEW" true byhand usb:1-5 SimpleGreen)"
check "applying works" deploy
check "with the chosen theme" same "$(cat $etc/displays/byhand/.current-theme)" SimpleGreen
check "the log view has the added displays" bash -c "omv-rpc -u admin LogFile getList '{\"id\":\"lcd4linux\",\"start\":0,\"limit\":null,\"sortfield\":\"rownum\",\"sortdir\":\"ASC\"}' | grep -q 'lcd4linux-ax206@byhand'"
check "the plugin is purged" dpkg -P openmediavault-lcd4linux
check "displays and configs stay" bash -c "systemctl is-active $main@byhand && test -f $etc/lcd4linux.conf"
check "its own marks and settings are gone" bash -c "! find $etc -name .omv-theme | grep . && ! grep -q '<lcd4linux>' /etc/openmediavault/config.xml"

echo
[ $failed -eq 0 ] && echo "All passed" || { echo "$failed failed"; exit 1; }
