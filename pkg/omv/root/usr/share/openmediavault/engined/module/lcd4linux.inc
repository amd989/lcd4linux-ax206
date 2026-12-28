<?php
/**
 * openmediavault-lcd4linux: applies the settings with the "lcd4linux" Salt
 * state and reports the display services on the dashboard.
 *
 * This program is free software; you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation; either version 2 of the License, or
 * (at your option) any later version.
 */

class OMVModuleLCD4Linux extends \OMV\Engine\Module\ServiceAbstract
    implements \OMV\Engine\Notify\IListener, \OMV\Engine\Module\IServiceStatus
{
    public function getName()
    {
        return "lcd4linux";
    }

    public function getStatus()
    {
        $db = \OMV\Config\Database::getInstance();
        $units = $db->get("conf.service.lcd4linux")->get("enable") ? ["lcd4linux-ax206"] : [];
        foreach ($db->get("conf.service.lcd4linux.display") as $display) {
            if ($display->get("enable")) {
                $units[] = "lcd4linux-ax206@" . $display->get("name");
            }
        }
        $enabled = !empty($units);
        // Running means every display that is turned on.
        $running = true;
        foreach ($units ?: ["lcd4linux-ax206"] as $unit) {
            $systemCtl = new \OMV\System\SystemCtl($unit);
            $running = $running && $systemCtl->isActive();
        }
        return [
            "name" => $this->getName(),
            "title" => gettext("LCD4Linux"),
            "enabled" => $enabled,
            "running" => $running
        ];
    }

    public function bindListeners(\OMV\Engine\Notify\Dispatcher $dispatcher)
    {
        $dispatcher->addListener(
            OMV_NOTIFY_MODIFY,
            "org.openmediavault.conf.service.lcd4linux",
            [$this, "setDirty"]
        );
        $dispatcher->addListener(
            OMV_NOTIFY_CREATE | OMV_NOTIFY_MODIFY | OMV_NOTIFY_DELETE,
            "org.openmediavault.conf.service.lcd4linux.display",
            [$this, "setDirty"]
        );
    }
}
