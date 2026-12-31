<?php
/**
 * openmediavault-lcd4linux: settings for lcd4linux on AX206 displays.
 * The first display has its own settings; the others are a list.
 *
 * This program is free software; you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation; either version 2 of the License, or
 * (at your option) any later version.
 */

class OMVRpcServiceLCD4Linux extends \OMV\Rpc\ServiceAbstract
{
    // Where the lcd4linux-ax206 packages put things; lcd4linux-theme uses the same paths.
    const THEMES_DIR = "/usr/share/lcd4linux/themes";
    const CONFIG_FILE = "/etc/lcd4linux/lcd4linux.conf";
    // What lcd4linux-theme calls the first display.
    const MAIN = "main";
    // 1x1 transparent PNG, shown when there is no preview to show.
    const BLANK_PNG = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

    public function getName()
    {
        return "LCD4Linux";
    }

    public function initialize()
    {
        $this->registerMethod("getSettings");
        $this->registerMethod("setSettings");
        $this->registerMethod("enumerateThemes");
        $this->registerMethod("enumeratePorts");
        $this->registerMethod("getDisplayList");
        $this->registerMethod("getDisplay");
        $this->registerMethod("setDisplay");
        $this->registerMethod("deleteDisplay");
        // Served as an image by download.php, for the preview on the settings page.
        $this->registerMethod("getThemePreview", null, ["allowlist" => ["download"]]);
    }

    public function getSettings($params, $context)
    {
        $this->validateMethodContext($context, ["role" => OMV_ROLE_ADMINISTRATOR]);
        $db = \OMV\Config\Database::getInstance();
        return $this->formSettings($db->get("conf.service.lcd4linux"));
    }

    public function setSettings($params, $context)
    {
        $this->validateMethodContext($context, ["role" => OMV_ROLE_ADMINISTRATOR]);
        // Shown on the form only.
        unset($params["current"], $params["preview"]);
        $this->validateMethodParams($params, "rpc.lcd4linux.setsettings");

        $theme = $params["theme"];
        if ($theme !== "" && !in_array($theme, $this->themeNames(), true)) {
            throw new \OMV\Exception(sprintf(gettext("There is no theme called '%s'."), $theme));
        }
        if ($params["enable"] && $theme === "" && !file_exists(self::CONFIG_FILE)) {
            throw new \OMV\Exception(gettext("lcd4linux has no config yet. Pick a theme to start with."));
        }
        if ($params["port"] !== "") {
            if ($theme === "" && !file_exists(self::CONFIG_FILE)) {
                throw new \OMV\Exception(gettext("lcd4linux has no config yet. Pick a theme to start with."));
            }
            $this->requireFreePort($params["port"], self::MAIN);
        }
        // The password goes into a systemd environment file, one line per setting.
        if (preg_match('/[\x00-\x1f\x7f]/', $params["webpassword"])) {
            throw new \OMV\Exception(gettext("The password can't contain line breaks or other control characters."));
        }
        // Without a password the web UI turns every MCP client away.
        if (!empty($params["webmcp"]) && $params["webpassword"] === "") {
            throw new \OMV\Exception(gettext("Set a password for the theme editor first. AI agents need it to connect."));
        }

        $db = \OMV\Config\Database::getInstance();
        $object = $db->get("conf.service.lcd4linux");
        $object->setAssoc($params);
        $db->set($object);
        return $this->formSettings($object);
    }

    /** The settings as the page shows them: with the current theme, and without the list of displays. */
    private function formSettings($object)
    {
        $result = $object->getAssoc();
        unset($result["displays"]);
        $result["current"] = $this->currentTheme(self::MAIN);
        return $result;
    }

    /** The added displays, for the table. */
    public function getDisplayList($params, $context)
    {
        $this->validateMethodContext($context, ["role" => OMV_ROLE_ADMINISTRATOR]);
        $this->validateMethodParams($params, "rpc.common.getlist");
        $db = \OMV\Config\Database::getInstance();
        $result = [];
        foreach ($db->get("conf.service.lcd4linux.display") as $object) {
            $display = $object->getAssoc();
            $display["current"] = $this->currentTheme($display["name"]);
            $systemCtl = new \OMV\System\SystemCtl("lcd4linux-ax206@" . $display["name"]);
            $display["running"] = $systemCtl->isActive();
            $result[] = $display;
        }
        return $this->applyFilter($result, $params["start"], $params["limit"], $params["sortfield"], $params["sortdir"]);
    }

    public function getDisplay($params, $context)
    {
        $this->validateMethodContext($context, ["role" => OMV_ROLE_ADMINISTRATOR]);
        $this->validateMethodParams($params, "rpc.common.objectuuid");
        $db = \OMV\Config\Database::getInstance();
        $result = $db->getAssoc("conf.service.lcd4linux.display", $params["uuid"]);
        $result["current"] = $this->currentTheme($result["name"]);
        return $result;
    }

    /** Adds or changes a display. */
    public function setDisplay($params, $context)
    {
        $this->validateMethodContext($context, ["role" => OMV_ROLE_ADMINISTRATOR]);
        // Shown on the form only.
        unset($params["current"], $params["preview"]);
        $this->validateMethodParams($params, "rpc.lcd4linux.setdisplay");

        // The same rule as lcd4linux-theme: it names a folder and a service.
        $name = $params["name"];
        if ($name === self::MAIN || !preg_match('/^[A-Za-z0-9][A-Za-z0-9_-]{0,31}$/D', $name)) {
            throw new \OMV\Exception(sprintf(
                gettext("'%s' is not a valid name. Use up to 32 letters, digits, - and _, starting with a letter or digit."), $name));
        }
        if (!in_array($params["theme"], $this->themeNames(), true)) {
            throw new \OMV\Exception(sprintf(gettext("There is no theme called '%s'."), $params["theme"]));
        }

        $db = \OMV\Config\Database::getInstance();
        $object = new \OMV\Config\ConfigObject("conf.service.lcd4linux.display");
        $object->setAssoc($params);
        if (!$object->isNew()) {
            $before = $db->get("conf.service.lcd4linux.display", $params["uuid"]);
            if ($before->get("name") !== $name) {
                throw new \OMV\Exception(gettext("The name of a display can't be changed. Delete it and add it again."));
            }
        }
        $db->assertIsUnique($object, "name");

        // Until the first display is tied to its port, it could take this one.
        if ($db->get("conf.service.lcd4linux")->get("port") === "" &&
            strpos($this->portsInUse()[self::MAIN] ?? "", "usb:") !== 0) {
            throw new \OMV\Exception(gettext("The first display isn't tied to a USB port yet, so the two could swap. Choose its USB port in its settings first."));
        }
        $this->requireFreePort($params["port"], $name);

        $db->set($object);
        return $object->getAssoc();
    }

    public function deleteDisplay($params, $context)
    {
        $this->validateMethodContext($context, ["role" => OMV_ROLE_ADMINISTRATOR]);
        $this->validateMethodParams($params, "rpc.common.objectuuid");
        $db = \OMV\Config\Database::getInstance();
        $object = $db->get("conf.service.lcd4linux.display", $params["uuid"]);
        $db->delete($object);
        return $object->getAssoc();
    }

    /** The USB ports for the port pickers: those with a display on them, and those in the settings. */
    public function enumeratePorts($params, $context)
    {
        $this->validateMethodContext($context, ["role" => OMV_ROLE_ADMINISTRATOR]);
        $users = [];
        foreach ($this->portsInUse() as $name => $port) {
            $users[$port] = $name;
        }
        foreach ($this->savedPorts() as $name => $port) {
            $users[$port] = $name;
        }
        $connected = $this->connectedPorts();
        $ports = array_unique(array_merge($connected, array_keys($users)));
        sort($ports, SORT_NATURAL);

        $keep = $params["keep"] ?? false;
        $result = $keep ? [["name" => "", "text" => gettext("As in the current config")]] : [];
        foreach ($ports as $port) {
            if (strpos($port, "usb:") !== 0) {
                continue;
            }
            $notes = [];
            if (isset($users[$port])) {
                $notes[] = $users[$port] === self::MAIN ? gettext("first display") : $users[$port];
            }
            if (!in_array($port, $connected, true)) {
                $notes[] = gettext("not connected");
            }
            $result[] = ["name" => $port, "text" => $notes ? $port . " (" . implode(", ", $notes) . ")" : $port];
        }
        return $result;
    }

    /**
     * The installed themes for the theme pickers. For the first display, an
     * entry on top keeps whatever config lcd4linux has now.
     */
    public function enumerateThemes($params, $context)
    {
        $this->validateMethodContext($context, ["role" => OMV_ROLE_ADMINISTRATOR]);
        $keep = $params["keep"] ?? true;
        $result = $keep ? [["name" => "", "text" => gettext("Keep the current config")]] : [];
        foreach ($this->themeNames() as $name) {
            $result[] = ["name" => $name, "text" => $name];
        }
        return $result;
    }

    /**
     * The preview picture a theme ships, for the image under the theme
     * picker. An empty name means the theme the display runs now. Only
     * installed theme names are looked up, so the path can't be steered
     * elsewhere. No file name is returned, so the browser shows the picture
     * instead of downloading it.
     */
    public function getThemePreview($params, $context)
    {
        $this->validateMethodContext($context, ["role" => OMV_ROLE_ADMINISTRATOR]);
        $this->validateMethodParams($params, "rpc.lcd4linux.getthemepreview");

        $current = $params["theme"] === "";
        $theme = $current ? $this->markerTheme(self::MAIN) : $params["theme"];
        $path = self::THEMES_DIR . "/" . $theme . "/preview.png";
        if ($theme === "" || !in_array($theme, $this->themeNames(), true) || !is_file($path)) {
            return [
                "content" => base64_decode(self::BLANK_PNG),
                "headers" => ["Content-Type" => "image/png", "Cache-Control" => "no-store"]
            ];
        }
        return [
            "filepath" => $path,
            "headers" => [
                "Content-Type" => "image/png",
                // The current theme changes when one is applied; the pictures don't.
                "Cache-Control" => $current ? "no-store" : "private, max-age=3600"
            ]
        ];
    }

    /** The folder with a display's config and marker. */
    private function configDir($name)
    {
        return dirname(self::CONFIG_FILE) . ($name === self::MAIN ? "" : "/displays/" . $name);
    }

    /** The theme name lcd4linux-theme and the web UI recorded for a display, or "". */
    private function markerTheme($name)
    {
        $file = $this->configDir($name) . "/.current-theme";
        return is_readable($file) ? trim(file_get_contents($file)) : "";
    }

    /** The ports in the settings, by display. */
    private function savedPorts()
    {
        $db = \OMV\Config\Database::getInstance();
        $ports = [self::MAIN => $db->get("conf.service.lcd4linux")->get("port")];
        foreach ($db->get("conf.service.lcd4linux.display") as $display) {
            $ports[$display->get("name")] = $display->get("port");
        }
        return array_filter($ports);
    }

    /** The ports in the configs, by display. These include displays added with lcd4linux-theme. */
    private function portsInUse()
    {
        $ports = [];
        foreach ($this->describeDisplays() as $line) {
            if (preg_match('/^  (\S+) +(\S+) +\S+ +\S/', $line, $match)) {
                $ports[$match[1]] = $match[2];
            }
        }
        return $ports;
    }

    private function connectedPorts()
    {
        return array_map("trim", array_values(preg_grep('/^  usb:\S+$/', $this->describeDisplays())));
    }

    private function describeDisplays()
    {
        $cmd = new \OMV\System\Process("lcd4linux-theme", "displays");
        $cmd->setRedirect2to1();
        $cmd->execute($output);
        return $output;
    }

    /**
     * Stops when another display has the port, in the settings or still in
     * its config. The second keeps every change one that can be applied:
     * lcd4linux-theme does not give a display a port that is in use.
     */
    private function requireFreePort($port, $name)
    {
        foreach ($this->savedPorts() as $other => $taken) {
            if ($other !== $name && $taken === $port) {
                throw new \OMV\Exception(sprintf(gettext("%s is already used by the %s display."), $port, $other));
            }
        }
        foreach ($this->portsInUse() as $other => $taken) {
            if ($other !== $name && $taken === $port) {
                throw new \OMV\Exception(sprintf(
                    gettext("%s is still used by the %s display. If you just changed or deleted that one, apply the pending changes first."), $port, $other));
            }
        }
    }

    /**
     * Theme folders that hold a config, as lcd4linux-theme lists them. Only
     * plain names are offered, so a name is safe to pass to the shell.
     */
    private function themeNames()
    {
        $names = [];
        foreach (glob(self::THEMES_DIR . "/*", GLOB_ONLYDIR) ?: [] as $dir) {
            $name = basename($dir);
            if (preg_match('/^[A-Za-z0-9][A-Za-z0-9._-]*$/', $name) && glob($dir . "/*.conf")) {
                $names[] = $name;
            }
        }
        sort($names, SORT_STRING);
        return $names;
    }

    /** What a display runs now, from the marker lcd4linux-theme and the web UI write. */
    private function currentTheme($display)
    {
        $config = $this->configDir($display) . "/lcd4linux.conf";
        if (!file_exists($config)) {
            return gettext("None yet");
        }
        $name = $this->markerTheme($display);
        if ($name === "") {
            return gettext("A custom config");
        }
        if (filemtime($config) > filemtime($this->configDir($display) . "/.current-theme")) {
            return sprintf(gettext("%s, edited since it was applied"), $name);
        }
        return $name;
    }
}
