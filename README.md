# LCD4Linux for AX206 USB Displays  [![CI Build Test](https://github.com/amd989/lcd4linux-ax206/actions/workflows/ci.yml/badge.svg)](https://github.com/amd989/lcd4linux-ax206/actions/workflows/ci.yml)

Turn a cheap 3.5" AX206 USB display (sold as "AIDA64 3.5" USB display") into a system monitor for Linux and FreeBSD. Most software for these displays is for Windows, or for Turing Smart Screens, which they aren't compatible with. This fork of LCD4Linux supports them and comes with ready-made themes, so you can plug one in and have a good-looking monitor running in minutes.

![Example](lcd4linux_example.png)

This page gets you started. Everything else is in the **[wiki](https://github.com/amd989/lcd4linux-ax206/wiki)**.

## Features

- Over 40 [themes](themes/README.md) for system monitoring and NAS displays, and a command to switch between them
- [Make themes with AI agents](https://github.com/amd989/lcd4linux-ax206/wiki/themes_with_ai_agents) such as Claude: describe what you want and get a finished theme
- A [desktop theme editor](https://github.com/amd989/lcd4linux-ax206/wiki/theme_editor), and a [web UI](https://github.com/amd989/lcd4linux-ax206/wiki/web_ui) that edits and applies themes on the machine with the display
- An [openmediavault plugin](https://github.com/amd989/lcd4linux-ax206/wiki/omv_plugin) and a Docker image
- Packages for Debian, Ubuntu, Raspberry Pi OS, Rocky, RHEL, Fedora and FreeBSD
- [More than one display](https://github.com/amd989/lcd4linux-ax206/wiki/multiple_displays), each with its own theme
- [Gauge](https://github.com/amd989/lcd4linux-ax206/wiki/widget_gauge), [GraphicBar](https://github.com/amd989/lcd4linux-ax206/wiki/widget_graphicbar), [Sparkline](https://github.com/amd989/lcd4linux-ax206/wiki/widget_sparkline) and [TrueType](https://github.com/amd989/lcd4linux-ax206/wiki/widget_truetype) widgets
- [Display mirroring](https://github.com/amd989/lcd4linux-ax206/wiki/ax206_features#driver-mirroring) over VNC or X11, and [brightness](https://github.com/amd989/lcd4linux-ax206/wiki/ax206_features#brightness) in steps finer than the backlight

## Which display to buy

AIDA64 is Windows software, not the name of the display. LCD4Linux works with the 3.5" USB displays sold for it, which use the AX206 chipset of digital photo frames. It doesn't work with the 5" ones, as those are HDMI. Searching for "AX206" finds few of them, so search for "AIDA64 display" and pick a USB version. All the 3.5" USB displays I have bought so far had the right firmware.

## Installation

**Debian and Raspberry Pi OS:**

```bash
curl -fsSL https://packages.alejandro.md/setup.sh | sudo sh
sudo apt install lcd4linux-ax206 lcd4linux-ax206-themes
```

**Rocky, RHEL and Fedora:**

```bash
curl -fsSL https://packages.alejandro.md/setup.sh | sudo sh
sudo dnf install lcd4linux-ax206 lcd4linux-ax206-themes
```

**FreeBSD**, as root:

```bash
fetch -qo - https://packages.alejandro.md/setup.sh | sh
pkg install lcd4linux-ax206 lcd4linux-ax206-themes
```

For **Ubuntu** and other Debian derivatives, and for what the packages contain, see [Installation](https://github.com/amd989/lcd4linux-ax206/wiki/installation). There is also a page for [Docker](https://github.com/amd989/lcd4linux-ax206/wiki/web_ui#docker) and one for [openmediavault](https://github.com/amd989/lcd4linux-ax206/wiki/omv_plugin).

> Still using the old `amd989.github.io/lcd4linux-ax206` repository? It stopped at v0.15.1. Run the setup line above once to switch.

## Pick a theme and start it

```bash
lcd4linux-theme list
sudo lcd4linux-theme apply SimpleBlue
sudo systemctl enable --now lcd4linux-ax206
```

On FreeBSD, the last line is `sysrc lcd4linux_enable=YES && service lcd4linux start`.

**[Browse the theme gallery](themes/README.md)** to see them all. Applying a theme backs up your current config and keeps your display's port and orientation, see [Theme management](https://github.com/amd989/lcd4linux-ax206/wiki/theme_management).

## Make your own

- **With an AI agent:** turn on the MCP server in the desktop editor, the web UI or the openmediavault plugin, and ask for something like "make a portrait theme for my NAS with four drives, in dark green". See [Making themes with AI agents](https://github.com/amd989/lcd4linux-ax206/wiki/themes_with_ai_agents).
- **On your computer:** download the [Theme Editor](https://github.com/amd989/lcd4linux-ax206/wiki/theme_editor) for Windows, Linux or macOS from the [releases page](https://github.com/amd989/lcd4linux-ax206/releases/latest). It is also packaged as **AX206 Theme Editor** for the Microsoft Store and the Mac App Store (Apple silicon); [`pkg/store/`](pkg/store/README.md) has the packaging and release steps, and [PRIVACY.md](PRIVACY.md) the privacy policy.
- **By hand:** the config is `/etc/lcd4linux/lcd4linux.conf`, or `/usr/local/etc/lcd4linux/lcd4linux.conf` on FreeBSD. Its [format](https://github.com/amd989/lcd4linux-ax206/wiki/lcd4linux_conf), the [widgets and layout](https://github.com/amd989/lcd4linux-ax206/wiki/layout) and what [this fork adds](https://github.com/amd989/lcd4linux-ax206/wiki/ax206_features) are in the wiki.

> **Security:** a config can run commands with `exec()`, and lcd4linux usually runs as root. Look at the commands in a theme from somebody else before you apply it. lcd4linux refuses a config that other users can change; if you get a `security error`, see [Who can change the config](https://github.com/amd989/lcd4linux-ax206/wiki/config_permissions).

## Web UI and Docker

A web page to apply themes, edit the live config and restart lcd4linux, for a NAS or any other machine without a screen. See [Web UI and Docker](https://github.com/amd989/lcd4linux-ax206/wiki/web_ui) or the [openmediavault plugin](https://github.com/amd989/lcd4linux-ax206/wiki/omv_plugin).

## Building from source

```bash
./bootstrap
./configure --with-drivers=DPF,VNC,X11
touch lcd4linux.c && make
./lcd4linux -F -f themes/SimpleWhite/dpf_simplewhite.conf
```

The packages you need for this are listed in [Building from source](https://github.com/amd989/lcd4linux-ax206/wiki/building_from_source). If something behaves oddly, look at the [known issues](https://github.com/amd989/lcd4linux-ax206/wiki/known_issues).

## Credits

This is a fork of [ukoda's lcd4linux-ax206](https://github.com/ukoda/lcd4linux-ax206), itself a fork of [MaxWiesel's lcd4linux-max](https://github.com/MaxWiesel/lcd4linux-max), built on [LCD4Linux](https://github.com/amd989/lcd4linux-ax206/wiki/credits).

Many themes are adapted from [turing-smart-screen-python](https://github.com/mathoudebine/turing-smart-screen-python). Their authors are [@takattila](https://github.com/takattila), [@mathoudebine](https://github.com/mathoudebine), [@napobear](https://github.com/napobear) and [@amiltonjr](https://github.com/amiltonjr), and they are licensed under GPL-3.0.
