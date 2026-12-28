<?php
/**
 * openmediavault-lcd4linux: a log view for the displays and the web UI.
 *
 * This program is free software; you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation; either version 2 of the License, or
 * (at your option) any later version.
 */
require_once("openmediavault/functions.inc");

// Same parsing as openmediavault's own syslog view. The offset is +0000 on
// openmediavault 7 and +00:00 on 8, so the colon is optional.
\OMV\System\LogFileSpec::registerSpecification("lcd4linux", [
    "command" => "export SYSTEMD_COLORS=0; journalctl --quiet --no-pager --unit=lcd4linux-ax206.service --unit='lcd4linux-ax206@*.service' --unit=lcd4linux-ax206-web.service --output=short-iso",
    "filename" => "lcd4linux",
    "regex" => "/^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}[+-]\d{2}:?\d{2})\s+(\S+)\s+(.+)$/",
    "columns" => [
        "ts" => [
            "index" => 1,
            "func" => function($v) { return strpdate($v, "Y-m-d*H:i:sT"); }
        ],
        "hostname" => 2,
        "message" => 3
    ]
]);
