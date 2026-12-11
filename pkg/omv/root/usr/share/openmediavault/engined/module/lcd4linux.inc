<?php
/**
 * openmediavault-lcd4linux: applies the settings with the "lcd4linux" Salt
 * state and reports the display service on the dashboard.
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
        $object = $db->get("conf.service.lcd4linux");
        $systemCtl = new \OMV\System\SystemCtl("lcd4linux-ax206");
        return [
            "name" => $this->getName(),
            "title" => gettext("LCD4Linux"),
            "enabled" => $object->get("enable"),
            "running" => $systemCtl->isActive()
        ];
    }

    public function bindListeners(\OMV\Engine\Notify\Dispatcher $dispatcher)
    {
        $dispatcher->addListener(
            OMV_NOTIFY_MODIFY,
            "org.openmediavault.conf.service.lcd4linux",
            [$this, "setDirty"]
        );
    }
}
