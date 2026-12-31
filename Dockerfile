# syntax=docker/dockerfile:1

# lcd4linux for AX206 USB displays, plus a web page to preview and apply
# themes, edit the config and restart lcd4linux. For TrueNAS SCALE apps,
# Unraid, Portainer or plain Docker:
#
#   docker run -d --name lcd4linux --restart unless-stopped \
#     --device /dev/bus/usb \
#     -p 8080:8080 \
#     -e ThemeEditor__Password=choose-one \
#     -v lcd4linux-config:/etc/lcd4linux \
#     lcd4linux-ax206
#
# Without a password the page is read-only. lcd4linux runs as root inside the
# container: it needs the USB device. It refuses a config that belongs to
# another user or that others can write to, which matters if you mount a folder
# of the host at /etc/lcd4linux instead of a volume.
#
# Themes with a VNC mirror (NAS and OPNSense) also serve the picture on port
# 5900. Add -p 5900:5900 to reach it, on a trusted network only: the bundled
# themes set no password.

ARG UBUNTU_VERSION=24.04

# ---------------------------------------------------------------------------
# lcd4linux, with the DPF driver that drives AX206 displays and the VNC driver
# that some themes mirror them to.
FROM ubuntu:${UBUNTU_VERSION} AS lcd4linux
RUN apt-get update \
 && apt-get install -y --no-install-recommends \
      build-essential autoconf automake libtool libtool-bin pkg-config \
      libusb-1.0-0-dev libgd-dev libmosquitto-dev libvncserver-dev \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /src
COPY . .
# automake insists on a ChangeLog; an empty one is enough for a build.
RUN touch ChangeLog \
 && ./bootstrap \
 && ./configure --with-drivers=DPF,VNC \
 && make -j"$(nproc)" \
 && ./lcd4linux -l

# ---------------------------------------------------------------------------
# The web server. Built on the build machine for the target CPU, so an arm
# image doesn't run the SDK under emulation.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0-noble AS web
ARG TARGETARCH
ARG VERSION=0.0.0-docker
WORKDIR /src
COPY Directory.Build.props ./
COPY ThemeEditor.Core/ThemeEditor.Core.csproj ThemeEditor.Core/
COPY ThemeEditor.Mcp.Tools/ThemeEditor.Mcp.Tools.csproj ThemeEditor.Mcp.Tools/
COPY ThemeEditor.Mcp.Http/ThemeEditor.Mcp.Http.csproj ThemeEditor.Mcp.Http/
COPY ThemeEditor.Web/ThemeEditor.Web.csproj ThemeEditor.Web/
RUN dotnet restore ThemeEditor.Web/ThemeEditor.Web.csproj -a "$TARGETARCH"
COPY ThemeEditor.Core/ ThemeEditor.Core/
COPY ThemeEditor.Mcp.Tools/ ThemeEditor.Mcp.Tools/
COPY ThemeEditor.Mcp.Http/ ThemeEditor.Mcp.Http/
COPY ThemeEditor.Web/ ThemeEditor.Web/
RUN dotnet publish ThemeEditor.Web/ThemeEditor.Web.csproj \
      -c Release -a "$TARGETARCH" --no-self-contained --no-restore \
      -p:Version="$VERSION" -o /out

# ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble
# procps for the free/top/ps calls some themes make through exec().
RUN apt-get update \
 && apt-get install -y --no-install-recommends libusb-1.0-0 libgd3 libmosquitto1 libvncserver1 procps \
 && rm -rf /var/lib/apt/lists/*

COPY --from=lcd4linux /src/lcd4linux /usr/bin/lcd4linux
# Fails the build if a library lcd4linux links against is missing here, or if
# configure left the VNC driver out, which it only warns about.
RUN ! ldd /usr/bin/lcd4linux | grep 'not found' && lcd4linux -l | grep '^ *VNC '

COPY themes /usr/share/lcd4linux/themes
COPY fonts /usr/share/lcd4linux/fonts
COPY --from=web /out /app

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ThemeEditor__Daemon=Child \
    ThemeEditor__DataDir=/usr/share/lcd4linux \
    ThemeEditor__ConfigFile=/etc/lcd4linux/lcd4linux.conf \
    ThemeEditor__Lcd4LinuxPath=/usr/bin/lcd4linux

# The live config, its backups and the current-theme marker.
VOLUME /etc/lcd4linux
EXPOSE 8080
USER root
WORKDIR /app
ENTRYPOINT ["dotnet", "ThemeEditor.Web.dll"]
