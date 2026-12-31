#!/bin/sh

set -e

. /usr/share/openmediavault/scripts/helper-functions

# Whether AI agents (MCP clients) can make themes through the web UI.
if ! omv_config_exists "/config/services/lcd4linux/webmcp"; then
    omv_config_add_key "/config/services/lcd4linux" "webmcp" "0"
fi

exit 0
