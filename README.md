# LCD4Linux for AX206 USB Displays  [![CI Build Test](https://github.com/amd989/lcd4linux-ax206/actions/workflows/ci.yml/badge.svg)](https://github.com/amd989/lcd4linux-ax206/actions/workflows/ci.yml)

This is a fork of [ukoda's lcd4linux-ax206](https://github.com/ukoda/lcd4linux-ax206), which itself is a fork of [MaxWiesel's lcd4linux-max](https://github.com/MaxWiesel/lcd4linux-max), focused on making AX206 USB LCD displays (commonly sold as "AIDA64 3.5" USB displays") easy to set up on modern Linux and FreeBSD systems including Rocky/RHEL, Ubuntu/Mint, Raspberry Pi, and FreeBSD.

The 3.5" AX206 USB displays are cheap and widely available, but most of the software ecosystem around them targets Windows (AIDA64) or uses Turing Smart Screen protocols that these displays aren't compatible with. LCD4Linux supports them natively on Linux, but getting a good-looking setup has historically required writing config files from scratch with little visual guidance.

This fork aims to fix that by providing ready-to-use themes ported from the [Turing Smart Screen](https://github.com/mathoudebine/turing-smart-screen-python) theme ecosystem and adapted to work with LCD4Linux's config system. In the process, new widgets were added: **Gauge** (circular arc rings) and **Sparkline** (line graph history); to support the variety of visual styles these themes use. The goal is to make it as easy as possible to plug in a display and have a polished system monitor running in minutes.

For more information visit the [LCD4Linux-ax206 Wiki](https://github.com/amd989/lcd4linux-ax206/wiki).

![Example](lcd4linux_example.png)

## Features

- DPF, VNC, and X11 display drivers
- Display mirroring (e.g. DPF + VNC for remote viewing)
- Pixel-level brightness control (0-100) separate from hardware backlight (0-7)
- GraphicBar widget with color thresholds
- TrueType font rendering with background color support
- `precision()` function for formatted numeric display
- MySQL/MariaDB reconnect fix
- (NEW✨) APT, DNF, and FreeBSD pkg repositories — install with `apt install`, `dnf install`, or `pkg install`
- (NEW✨) Pre-built packages for amd64, arm64, and armhf (including Raspberry Pi) and FreeBSD amd64
- (NEW✨) Pre-built themes for system monitoring and NAS displays
- (NEW✨) Sparkline widget for line graph history (e.g. temperature, I/O over time)
- (NEW✨) Gauge widget for circular arc gauges (CPU, RAM, disk usage rings)

## Warnings

Be aware that AIDA64 is actually Windows software, not the displays themselves.  While LCD4Linux works with the 3.5" AIDA64 USB displays, it will not work with 5" AIDA64 displays as those are HDMI.  The 3.5" USB displays use the AX206 chipset designed for photo frames but can be hacked for general use.  All 3.5" USB displays I have purchased so far have the correct firmware for use with LCD4Linux.  Searching online for AX206 displays yields few results so you are better searching for AIDA64 displays then filtering for USB versions only.

## Installation

Pre-built packages are available for Debian/Ubuntu, Rocky/RHEL/Fedora, and FreeBSD systems. Packages are built automatically by CI for amd64, arm64, and armhf (Debian), x86_64 and aarch64 (RPM), and amd64 (FreeBSD pkg) architectures, so manual cross-compilation is not needed.

Packages are published to [packages.alejandro.md](https://packages.alejandro.md), a shared repository for all of my projects. One setup script detects your package manager and configures it.

> **Upgrading from the old `amd989.github.io/lcd4linux-ax206` repository?** That repository is frozen at v0.15.1 and no longer receives updates. Run the setup script below once to switch to the new repository; on apt and dnf it also removes the old source and key.

### Debian / Raspberry Pi OS (APT)

Supported releases: bookworm and trixie.

```bash
# Add the repository
curl -fsSL https://packages.alejandro.md/setup.sh | sudo sh

# Install
sudo apt install lcd4linux-ax206
sudo apt install lcd4linux-ax206-themes  # optional
```

### Ubuntu and other Debian derivatives (APT)

The setup script only recognises Debian codenames, so add the `stable` suite by hand:

```bash
# Add the repository key and source
sudo curl -fsSL https://packages.alejandro.md/gpg.key -o /usr/share/keyrings/alejandro-md.asc
echo "deb [signed-by=/usr/share/keyrings/alejandro-md.asc] https://packages.alejandro.md/deb stable main" | sudo tee /etc/apt/sources.list.d/alejandro-md.list

# Install
sudo apt update
sudo apt install lcd4linux-ax206
```

### Rocky / RHEL / Fedora (DNF)

```bash
# Add the repository
curl -fsSL https://packages.alejandro.md/setup.sh | sudo sh

# Install
sudo dnf install lcd4linux-ax206
sudo dnf install lcd4linux-ax206-themes  # optional
```

### FreeBSD (pkg)

```bash
# Add the repository (as root)
fetch -qo - https://packages.alejandro.md/setup.sh | sh

# Install
pkg install lcd4linux-ax206
pkg install lcd4linux-ax206-themes  # optional
```

The FreeBSD repository is unsigned: `pkg` cannot verify it with the OpenPGP key used for the deb and rpm channels.

### What gets installed

**Linux (`lcd4linux-ax206`):**
- `/usr/bin/lcd4linux` — the binary
- `/etc/lcd4linux/lcd4linux.conf` — default configuration (320x240 DPF layout)
- `/etc/lcd4linux/examples/` — additional example configs
- `lcd4linux-ax206.service` — systemd service unit

**Linux (`lcd4linux-ax206-themes`, optional):**
- `/usr/bin/lcd4linux-theme` — theme management CLI
- `/usr/share/lcd4linux/themes/` — 39 pre-built themes
- `/usr/share/lcd4linux/fonts/` — bundled TrueType fonts

**FreeBSD:**
- `/usr/local/bin/lcd4linux` — the binary
- `/usr/local/bin/lcd4linux-theme` — theme management CLI
- `/usr/local/etc/lcd4linux/lcd4linux.conf` — default configuration
- `/usr/local/etc/lcd4linux/examples/` — additional example configs
- `/usr/local/share/lcd4linux/themes/` — 39 pre-built themes
- `/usr/local/share/lcd4linux/fonts/` — bundled TrueType fonts
- `/usr/local/etc/rc.d/lcd4linux` — rc.d service script

### Starting the service

**Linux:**
```bash
sudo systemctl start lcd4linux-ax206
sudo systemctl enable lcd4linux-ax206    # start on boot
```

**FreeBSD:**
```bash
sudo sysrc lcd4linux_enable=YES
sudo service lcd4linux start
```

The service reads from `/etc/lcd4linux/lcd4linux.conf` (Linux) or `/usr/local/etc/lcd4linux/lcd4linux.conf` (FreeBSD). Edit this file to match your display and desired layout.

## Building from source

If you prefer to build from source, or need to modify the code:

### Build dependencies

**Debian/Ubuntu:**
```bash
sudo apt install build-essential autoconf automake libtool libtool-bin pkg-config \
    libusb-1.0-0-dev libgd-dev libvncserver-dev libx11-dev libxext-dev libxpm-dev
```

**Rocky/RHEL:**
```bash
sudo dnf install epel-release
sudo dnf config-manager --set-enabled crb    # or powertools on older versions
sudo dnf install gcc make autoconf automake libtool pkgconfig \
    libusbx-devel gd-devel libvncserver-devel \
    libX11-devel libXext-devel libXpm-devel gettext-devel
```

**FreeBSD:**
```bash
# libusb is part of FreeBSD base — no package needed
sudo pkg install autoconf automake libtool pkgconf gettext-tools \
    libgd libvncserver xorg-libraries
```

### Build

```bash
./bootstrap
./configure --with-drivers=DPF,VNC,X11
touch lcd4linux.c && make
```

You can select only the drivers you need:
```bash
./configure --with-drivers=DPF          # USB display only
./configure --with-drivers=DPF,X11      # USB + X11 window
./configure --with-drivers=DPF,VNC,X11  # USB + VNC server + X11
```

### Run

```bash
./lcd4linux -F -f /path/to/config.conf   # foreground mode
./lcd4linux -l                            # list available drivers/plugins
```

## Known issues

### Variables evaluated alphabetically

Variables in the config are evaluated in alphabetical order, not definition order. This means:

```
Variables {
    white      'ffffff'
    std_fg     white
}
```
`std_fg` will be empty because `std_fg` is evaluated before `white` (s < w). Use the hex value directly or choose variable names that sort correctly.

### New widget struct field order

When creating a new widget, the `typedef struct WIDGET_MYNEWWIDGET` must have its first fields (up through `visible`) in the same order as `WIDGET_IMAGE`. Internal code casts widget pointers to `WIDGET_IMAGE*`, so mismatched field order causes subtle bugs.

Config file information
=======================

The best documentation on the configuration file is at [The unofficial LCD4Linux Wiki](https://wiki.lcd4linux.tk/doku.php/start). Full documentation for features specific to this fork is on the [AX206 fork wiki](https://github.com/amd989/lcd4linux-ax206/wiki/ax206_features). Brief summaries are below.

## Who can change the config

A config can run commands with `exec()`, and lcd4linux usually runs as root. So it only loads a config that belongs to root or to the user running it, and that group and others can't write to. Otherwise it stops with a `security error` that says what is wrong. A config that others can only read is fine, but keep one with passwords in it private (`chmod 600`).

If your config is refused, look at what is in it first, as somebody else may have changed it. Then fix it:

```bash
sudo chown root /etc/lcd4linux/lcd4linux.conf
sudo chmod go-w /etc/lcd4linux/lcd4linux.conf
```

For a symlink, the file it points to counts. `sudo ./lcd4linux` also refuses a config in your home directory, since that one belongs to you: run lcd4linux as yourself, or give root a copy with `sudo install -m 600 my.conf /etc/lcd4linux/lcd4linux.conf`.

## Display settings

A `brightness` setting (0–100) has been added alongside `backlight` for smooth dimming without flicker. A `LCD::brightness` plugin mirrors `LCD::backlight` for runtime adjustment via a Timer widget.

See [AX206 Fork Features](https://github.com/amd989/lcd4linux-ax206/wiki/ax206_features) on the wiki for details.

### Choosing a display with `Port`

With one display connected, `Port 'usb0'` is all you need. `usb0` to `usb9` count the AX206 displays in the order the system lists them, and that order can change after a reboot or replug. With two or more displays, name the physical USB port instead:

```
Display dpf {
    Driver 'DPF'
    Port   'usb:1-5'
    ...
}
```

The value is `usb:` plus the name Linux gives the port in `/sys/bus/usb/devices`: the bus, a dash and the port, such as `usb:1-5`, or `usb:1-5.2` for port 2 of a hub on port 5. lcd4linux prints the port of every display it finds when it starts:

```
dpf_ax_open: found AX206 usb0 at usb:1-5
dpf_ax_open: found AX206 usb1 at usb:1-6
```

If nothing is connected to that port, lcd4linux stops with an error rather than use another display. It also stops with an error when its display is unplugged while it runs. The packaged systemd service then starts it again every 10 seconds, so the display comes back on its own after you plug it back into the same port. If you move a display to another socket, update its `Port`.

### More than one display

Each lcd4linux process drives one display, so every extra display gets its own config and service. The first display is called `main` and keeps using `/etc/lcd4linux/lcd4linux.conf` and `lcd4linux-ax206.service`. This needs the `lcd4linux-ax206-themes` package on a Linux system with systemd.

```bash
# Tie the display you already have to its USB port, so the two can't swap
sudo lcd4linux-theme port usb:1-5

# Add the second one, with a name, its port and a theme
sudo lcd4linux-theme add front usb:1-6 SimpleBlue

# List the displays and what is connected
lcd4linux-theme displays

# Work on one display
sudo lcd4linux-theme apply --display front NAS
sudo lcd4linux-theme port --display front usb:1-7
sudo systemctl restart lcd4linux-ax206@front

# Remove it, keeping a backup of its config
sudo lcd4linux-theme remove front
```

If you don't know which port is which, unplug one display and run `lcd4linux-theme displays`: it shows the port of the one still connected.

The `front` display uses `/etc/lcd4linux/displays/front/lcd4linux.conf` and `lcd4linux-ax206@front.service`. Its service sets `LCD4LINUX_DISPLAY=front`, which a theme can use to keep a temp file per display.

In Docker, add displays from the [web page](#web-ui-and-docker) instead. On openmediavault, use the [plugin](#openmediavault-plugin).

On FreeBSD, `Port 'usb:...'` works too, but the package has a service for one display.

## TrueType Widget

Renders text using TrueType fonts via libgd. Supports variable font size, alignment, background color, and a debug border mode.

See the [TrueType Widget wiki page](https://github.com/amd989/lcd4linux-ax206/wiki/widget_truetype) for full field reference and examples.

## Driver mirroring

Allows a second driver (VNC or X11) to display a live copy of the primary display — useful for remote viewing of a physical AX206 display. Both drivers must be graphics displays with the same resolution.

See [AX206 Fork Features](https://github.com/amd989/lcd4linux-ax206/wiki/ax206_features#driver-mirroring) on the wiki for the full config example.

## Gauge Widget

A circular arc gauge that fills proportionally to a value. Supports configurable start angle, sweep, ring thickness, fill direction, color thresholds, and reverse fill mode.

See the [Gauge Widget wiki page](https://github.com/amd989/lcd4linux-ax206/wiki/widget_gauge) for full field reference and examples.

## GraphicBar Widget

A pixel-based bar graph for graphics displays. Supports pixel-level sizing, negative minimums, directional fill (N/E/S/W), color thresholds, and hollow style.

See the [GraphicBar Widget wiki page](https://github.com/amd989/lcd4linux-ax206/wiki/widget_graphicbar) for full field reference and examples.

## Sparkline Widget

A line graph widget that records historical values in a ring buffer and renders a connected trend line. Auto-scales Y-axis by default; supports fixed range and color thresholds.

See the [Sparkline Widget wiki page](https://github.com/amd989/lcd4linux-ax206/wiki/widget_sparkline) for full field reference and examples.

## precision function

Formats a float with a fixed number of decimal places (adds trailing zeros for alignment). Returns a string — apply it after any math.

```
expression  precision(file::readline(F_PW, 3), 3) . ' kW '
```

## Theme Editor

A visual theme editor is included in the [`ThemeEditor/`](ThemeEditor/) directory — a cross-platform desktop app (Avalonia UI, .NET 10) for opening, previewing, and editing lcd4linux theme config files. Supports drag-to-reposition, a color picker, undo/redo, and zoom.

See [AX206 Fork Features](https://github.com/amd989/lcd4linux-ax206/wiki/ax206_features#theme-editor) on the wiki for build instructions and usage.

## Web UI and Docker

[`ThemeEditor.Web/`](ThemeEditor.Web/) is a small web server for managing lcd4linux on the machine it runs on, such as a NAS. It shows every installed theme with a preview drawn by the same renderer as the desktop editor, applies a theme the way `lcd4linux-theme apply` does (backing up a config that differs), lets you edit the live config in the browser and restarts lcd4linux.

Its editor works like the desktop one: drag widgets with snapping, resize them with handles, align and space a selection, add, duplicate, rename, re-layer and delete widgets, and change properties in a panel that knows each widget class. Undo and redo cover every change, and saving only touches the lines you changed.

If the picture is upside down, choose the other **Orientation** below the preview. It offers the two that fit the theme, as each theme is drawn for portrait or landscape; to go from one to the other, apply a theme with that shape.

**Backlight**, next to it, sets how bright the display's light is, from 7 (brightest) to 1, or 0 for off. A config that works out its own backlight doesn't show it. For finer steps, add a `Brightness` line (0 to 100) to the `Display` section with **Edit text**; that one darkens the picture instead of the light.

The [`Dockerfile`](Dockerfile) builds one image with lcd4linux, the themes and the web UI, which suits TrueNAS SCALE apps, Unraid, Portainer or plain Docker:

```bash
docker build -t lcd4linux-ax206 .
docker run -d --name lcd4linux --restart unless-stopped \
  --device /dev/bus/usb \
  -p 8080:8080 \
  -e ThemeEditor__Password=choose-one \
  -v lcd4linux-config:/etc/lcd4linux \
  lcd4linux-ax206
```

To keep the config in a folder of the host instead, use `-v /path/to/folder:/etc/lcd4linux`. A config you put there yourself must belong to root and not be writable by others, or lcd4linux [refuses it](#who-can-change-the-config). On a share that can't store owners and permissions, use the volume.

Then open `http://<host>:8080`. Settings are environment variables:

| Variable | Default | Meaning |
|---|---|---|
| `ThemeEditor__Password` | none | Needed to apply themes, read or edit the live config and restart lcd4linux. Without it the page is read-only. |
| `ThemeEditor__Daemon` | `Child` in Docker, `Command` otherwise | `Child` runs lcd4linux itself, `Command` runs `ThemeEditor__RestartCommand`, `None` only writes the config. |
| `ThemeEditor__RestartCommand` | `systemctl restart lcd4linux-ax206` | Used in `Command` mode, for a host install next to the packaged service. |
| `ThemeEditor__DisplayRestartCommand` | `systemctl restart lcd4linux-ax206@{display}` | The same for an added display; `{display}` stands for its name. |
| `ThemeEditor__DataDir` | `/usr/share/lcd4linux` | lcd4linux's working directory, holding `themes/` and `fonts/`. |
| `ThemeEditor__ConfigFile` | `/etc/lcd4linux/lcd4linux.conf` | The config the first display runs. Added displays have theirs in `displays/` next to it. |
| `ThemeEditor__Mcp` | `false` | `true` lets [MCP clients](#making-themes-with-claude) make themes at `/mcp`. Needs the password. |
| `ThemeEditor__PicturesDir` | none | A folder MCP clients may import pictures from. |

Theme configs can run shell commands through `exec()`, so anyone who can save the config can run commands as root on the machine. Use a strong password and keep the port on your local network, or put it behind your NAS's reverse proxy. Outside Docker the server listens on `localhost:5000` unless you set `ASPNETCORE_URLS`.

The NAS and OPNSense themes also mirror the display over VNC. To see the mirror from another machine, add `-p 5900:5900` to `docker run` and point a VNC client at `<host>:5900`. The bundled themes set no VNC password, so anyone who can reach that port can watch the display. Only publish it on a trusted network, or add a `Password` to the config's `Display VNC` section. With host networking the port is open without `-p`. A second display with such a theme gets the next free port, `5901`, so publish that one too.

Readings in the previews use the sample level slider, the same as the desktop editor; the display itself shows the real values.

With more than one display, a picker at the top of the page chooses the one you preview, edit, restart and read the log of. In Docker, which runs one lcd4linux per display, "Add display" and "Remove display" are on the page too. Adding the second one also asks which USB port the first is on, so the two can't swap. On a host install, add and remove displays with `lcd4linux-theme`, as described in [More than one display](#more-than-one-display).

### Without Docker

The `lcd4linux-ax206-web` package installs the web UI next to the packaged service, with its own runtime (no .NET install needed). It is installed disabled; `/usr/share/doc/lcd4linux-ax206-web/README.Debian` shows how to set the port and password and turn it on. It restarts lcd4linux with `systemctl restart lcd4linux-ax206`.

### OpenMediaVault plugin

On openmediavault 7 or 8, add the repository as above and install the plugin, or pick it under System > Plugins:

```bash
sudo apt install openmediavault-lcd4linux
```

It adds Services > LCD4Linux, where you can:

- turn the display on or off,
- pick one of the bundled themes, with a preview of the one you pick (applied when you change it there, after backing up a config that differs; a theme picked or edited in the theme editor is left alone),
- turn on the theme editor (the web UI above), set its port and password, and open it,
- tie the display to a USB port and add more displays, each with its own port and theme,
- read the display and theme editor logs under Diagnostics > Logs.

To add a second display, choose the first one's USB port on that page and save, then open More displays and create one with a name, a port and a theme. Apply the changes as usual. The table lists the displays added there. To manage one you added with `lcd4linux-theme`, create it with the same name; its config is backed up if the theme you choose differs. Deleting a display keeps a backup of its config in `/etc/lcd4linux/displays/`.

## Making themes with Claude

[`ThemeEditor.Mcp/`](ThemeEditor.Mcp/) is an [MCP](https://modelcontextprotocol.io) server that lets Claude, or any other MCP client, make themes. It can start a theme or copy one, draw a background, add and arrange widgets, look at a preview drawn by the same renderer as the editor, fix what is cut off or overlaps, and save the result to `themes/`. Ask for something like "make a portrait theme for my NAS with four drives, in dark green".

It isn't in the packages yet, so build it from a checkout. You need the .NET 10 SDK:

```bash
dotnet build ThemeEditor.Mcp -c Release
```

**Claude Code:** register it with full paths, so it works from any folder:

```bash
claude mcp add --scope user lcd4linux-themes -- dotnet /path/to/lcd4linux-ax206/ThemeEditor.Mcp/bin/Release/net10.0/ThemeEditor.Mcp.dll --data-dir /path/to/lcd4linux-ax206
```

**Claude Desktop:** open Settings > Developer > Edit Config, add this to `claude_desktop_config.json` and restart Claude Desktop. On Windows, write the paths with forward slashes or double backslashes.

```json
{
  "mcpServers": {
    "lcd4linux-themes": {
      "command": "dotnet",
      "args": [
        "/path/to/lcd4linux-ax206/ThemeEditor.Mcp/bin/Release/net10.0/ThemeEditor.Mcp.dll",
        "--data-dir", "/path/to/lcd4linux-ax206",
        "--pictures", "/path/to/pictures"
      ]
    }
  }
}
```

| Option | Default | Meaning |
|---|---|---|
| `--data-dir` | the nearest folder with `themes/` and `fonts/`, going up from the current one | Where themes are read from and saved to. |
| `--pictures` | none | The only folder pictures can be imported from. Leave it out if you don't want that. |

### On a server, over HTTP

The [web UI](#web-ui-and-docker) can serve the same tools, so themes end up on the machine with the display. It is off until you set `ThemeEditor__Mcp=true`, and it needs `ThemeEditor__Password`:

```bash
claude mcp add --transport http lcd4linux-themes http://<host>:8080/mcp --header "Authorization: Bearer <password>"
```

The password then travels with every request, so keep this on your local network or behind a reverse proxy with HTTPS. Everyone who uses the endpoint shares the same unsaved themes. In Docker, saved themes are lost with the container unless you add `-v lcd4linux-themes:/usr/share/lcd4linux/themes`. Docker fills that volume from the image only once, so it won't get themes added by later versions.

### What it can and can't do

- It reads and writes only inside `themes/` and `fonts/`, plus the import folder if you set one. Paths and links that lead elsewhere are refused.
- Changes stay in memory until the theme is saved, and replacing an existing theme takes an explicit `overwrite`. Lines that weren't edited keep their exact bytes.
- It never runs the commands in a theme. Previews show a made-up level for every reading.
- It never applies a theme. Do that yourself with `lcd4linux-theme apply` or the web UI, after reading the commands listed when the theme was saved: lcd4linux runs whatever is in `exec()`, usually as root.

## Themes

35+ pre-built themes are included in the [`themes/`](themes/) directory, covering system monitors, NAS dashboards, landscape layouts, cyberpunk/terminal styles, and more — in portrait and landscape orientations with color variants for each style.

**[Browse the Theme Gallery →](themes/README.md)**

### Using themes after installation

Install the themes package, then use the `lcd4linux-theme` CLI:

```bash
sudo apt install lcd4linux-ax206-themes

# List all available themes
lcd4linux-theme list

# Apply a theme (backs up your current config automatically)
sudo lcd4linux-theme apply SimpleBlue

# Check what's currently active
lcd4linux-theme current
```

Applying a theme, here or in the web UI, keeps the settings that belong to your display:

- its `Port`
- its `Orientation`, when the theme has the same shape (portrait or landscape). A theme with the other shape brings its own.
- its `Backlight`, unless the theme works it out with an expression
- the port of its VNC mirror

### Using themes from source

Point lcd4linux directly at the config file from the repository root:

```bash
./lcd4linux -F -f themes/SimpleWhite/dpf_simplewhite.conf
```

Original theme designs from [turing-smart-screen-python](https://github.com/mathoudebine/turing-smart-screen-python), adapted for lcd4linux. Theme authors: [@takattila](https://github.com/takattila), [@mathoudebine](https://github.com/mathoudebine), [@napobear](https://github.com/napobear), [@amiltonjr](https://github.com/amiltonjr). Licensed under GPL-3.0.

