#!/bin/sh

set -e

. /usr/share/openmediavault/scripts/helper-functions

if ! omv_config_exists "/config/services/lcd4linux"; then
    # Keep the display running if it already was before the plugin arrived.
    enable=0
    if systemctl is-enabled --quiet lcd4linux-ax206.service 2>/dev/null; then
        enable=1
    fi
    omv_config_add_node "/config/services" "lcd4linux"
    omv_config_add_key "/config/services/lcd4linux" "enable" "${enable}"
    omv_config_add_key "/config/services/lcd4linux" "theme" ""
    omv_config_add_key "/config/services/lcd4linux" "port" ""
    omv_config_add_key "/config/services/lcd4linux" "webenable" "0"
    omv_config_add_key "/config/services/lcd4linux" "webport" "8085"
    omv_config_add_key "/config/services/lcd4linux" "webpassword" ""
    omv_config_add_key "/config/services/lcd4linux" "webmcp" "0"
    omv_config_add_node "/config/services/lcd4linux" "displays"
fi

exit 0
