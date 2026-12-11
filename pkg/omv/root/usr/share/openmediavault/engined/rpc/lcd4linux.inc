<?php
/**
 * openmediavault-lcd4linux: settings for lcd4linux on AX206 displays.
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
    const MARKER_FILE = "/etc/lcd4linux/.current-theme";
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
        // Served as an image by download.php, for the preview on the settings page.
        $this->registerMethod("getThemePreview", null, ["allowlist" => ["download"]]);
    }

    public function getSettings($params, $context)
    {
        $this->validateMethodContext($context, ["role" => OMV_ROLE_ADMINISTRATOR]);
        $db = \OMV\Config\Database::getInstance();
        $object = $db->get("conf.service.lcd4linux");
        $object->add("current", "string", $this->currentTheme());
        return $object->getAssoc();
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
        // The password goes into a systemd environment file, one line per setting.
        if (preg_match('/[\x00-\x1f\x7f]/', $params["webpassword"])) {
            throw new \OMV\Exception(gettext("The password can't contain line breaks or other control characters."));
        }

        $db = \OMV\Config\Database::getInstance();
        $object = $db->get("conf.service.lcd4linux");
        $object->setAssoc($params);
        $db->set($object);
        $object->add("current", "string", $this->currentTheme());
        return $object->getAssoc();
    }

    /**
     * The installed themes for the theme picker. The first entry keeps
     * whatever config lcd4linux has now.
     */
    public function enumerateThemes($params, $context)
    {
        $this->validateMethodContext($context, ["role" => OMV_ROLE_ADMINISTRATOR]);
        $result = [["name" => "", "text" => gettext("Keep the current config")]];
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
        $theme = $current ? $this->markerTheme() : $params["theme"];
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

    /** The theme name lcd4linux-theme and the web UI recorded, or "". */
    private function markerTheme()
    {
        return is_readable(self::MARKER_FILE) ? trim(file_get_contents(self::MARKER_FILE)) : "";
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

    /** What the display runs now, from the marker lcd4linux-theme and the web UI write. */
    private function currentTheme()
    {
        if (!file_exists(self::CONFIG_FILE)) {
            return gettext("None yet");
        }
        $name = $this->markerTheme();
        if ($name === "") {
            return gettext("A custom config");
        }
        if (filemtime(self::CONFIG_FILE) > filemtime(self::MARKER_FILE)) {
            return sprintf(gettext("%s, edited since it was applied"), $name);
        }
        return $name;
    }
}
