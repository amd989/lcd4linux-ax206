#!/bin/sh

set -e

. /usr/share/openmediavault/scripts/helper-functions

# More than one display: the USB port of the first one, where empty keeps the
# port in its config, and a list of the others.
if ! omv_config_exists "/config/services/lcd4linux/port"; then
    omv_config_add_key "/config/services/lcd4linux" "port" ""
fi
if ! omv_config_exists "/config/services/lcd4linux/displays"; then
    omv_config_add_node "/config/services/lcd4linux" "displays"
fi

exit 0
