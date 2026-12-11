# openmediavault-lcd4linux: applies Services > LCD4Linux.
#
# This program is free software; you can redistribute it and/or modify
# it under the terms of the GNU General Public License as published by
# the Free Software Foundation; either version 2 of the License, or
# (at your option) any later version.

{% set config = salt['omv_conf.get']('conf.service.lcd4linux') %}

# The theme is applied only when the choice here changes. .omv-theme records
# what this page last applied, so a theme picked or edited in the web UI, or
# with lcd4linux-theme, is not put back on the next unrelated change. The
# RPC only accepts names of installed theme folders, which are shell safe.
{% if config.theme %}

apply_lcd4linux_theme:
  cmd.run:
    - name: lcd4linux-theme apply '{{ config.theme }}' && echo '{{ config.theme }}' > /etc/lcd4linux/.omv-theme
    - unless: test "$(cat /etc/lcd4linux/.omv-theme 2>/dev/null)" = '{{ config.theme }}'

{% endif %}

{% if config.enable | to_bool %}

start_lcd4linux_service:
  service.running:
    - name: lcd4linux-ax206
    - enable: True

{% else %}

# With no display attached lcd4linux exits and systemd keeps restarting it.
# Between attempts the unit is "activating", which service.dead takes as
# already stopped, so stop it outright first; that also cancels the restart.
halt_lcd4linux_service:
  cmd.run:
    - name: systemctl stop lcd4linux-ax206
    - onlyif: test "$(systemctl show --property=ActiveState --value lcd4linux-ax206)" != inactive

stop_lcd4linux_service:
  service.dead:
    - name: lcd4linux-ax206
    - enable: False

{% endif %}

{% if config.webenable | to_bool %}

configure_lcd4linux_web:
  file.managed:
    - name: /etc/default/lcd4linux-ax206-web
    - source:
      - salt://{{ tpldir }}/files/lcd4linux-ax206-web.j2
    - template: jinja
    - context:
        config: {{ config | json }}
    - user: root
    - group: root
    # Holds the web UI password.
    - mode: '0600'

start_lcd4linux_web_service:
  service.running:
    - name: lcd4linux-ax206-web
    - enable: True
    - watch:
      - file: configure_lcd4linux_web

{% else %}

halt_lcd4linux_web_service:
  cmd.run:
    - name: systemctl stop lcd4linux-ax206-web
    - onlyif: test "$(systemctl show --property=ActiveState --value lcd4linux-ax206-web)" != inactive

stop_lcd4linux_web_service:
  service.dead:
    - name: lcd4linux-ax206-web
    - enable: False

{% endif %}
