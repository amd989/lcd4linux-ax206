# openmediavault-lcd4linux: applies Services > LCD4Linux.
#
# This program is free software; you can redistribute it and/or modify
# it under the terms of the GNU General Public License as published by
# the Free Software Foundation; either version 2 of the License, or
# (at your option) any later version.

{% set config = salt['omv_conf.get']('conf.service.lcd4linux') %}
{% set displays = salt['omv_conf.get']('conf.service.lcd4linux.display') %}
{% set displays_dir = '/etc/lcd4linux/displays' %}

# A theme is applied only when the choice in openmediavault changes.
# .omv-theme records what it last applied, so a theme picked or edited in the
# web UI, or with lcd4linux-theme, is not put back on the next unrelated
# change. The RPC only accepts names of installed theme folders, and simple
# names and USB ports, which are all shell safe.
# The umask is set because the one these commands inherit may be 0, and only
# root may write to these files.
{% if config.theme %}

apply_lcd4linux_theme:
  cmd.run:
    - name: lcd4linux-theme apply '{{ config.theme }}' && echo '{{ config.theme }}' > /etc/lcd4linux/.omv-theme
    - umask: '022'
    - unless: test "$(cat /etc/lcd4linux/.omv-theme 2>/dev/null)" = '{{ config.theme }}'

{% endif %}

# Displays deleted in openmediavault. Those without .omv-theme were added with
# lcd4linux-theme and are left alone.
{% if salt['file.directory_exists'](displays_dir) %}
{% for marker in salt['file.find'](displays_dir, name='.omv-theme', type='f', maxdepth=2) | sort %}
{% set name = marker.split('/')[-2] %}
{% if name not in displays | map(attribute='name') | list %}

remove_lcd4linux_display_{{ name }}:
  cmd.run:
    - name: |
        if [ -f {{ (displays_dir ~ '/' ~ name ~ '/lcd4linux.conf') | quote }} ]; then
            lcd4linux-theme remove {{ name | quote }} || exit 1
        fi
        rm -f {{ marker | quote }}

{% endif %}
{% endfor %}
{% endif %}

{% if config.port %}

set_lcd4linux_port:
  cmd.run:
    - name: lcd4linux-theme port '{{ config.port }}'
    - unless: test "$(lcd4linux-theme port)" = '{{ config.port }}'

{% endif %}

{% for display in displays %}
{% set dir = displays_dir ~ '/' ~ display.name %}

add_lcd4linux_display_{{ display.name }}:
  cmd.run:
    - name: lcd4linux-theme add '{{ display.name }}' '{{ display.port }}' '{{ display.theme }}' && echo '{{ display.theme }}' > '{{ dir }}/.omv-theme'
    - umask: '022'
    - unless: test -f '{{ dir }}/lcd4linux.conf'

set_lcd4linux_display_port_{{ display.name }}:
  cmd.run:
    - name: lcd4linux-theme port --display '{{ display.name }}' '{{ display.port }}'
    - unless: test "$(lcd4linux-theme port --display '{{ display.name }}')" = '{{ display.port }}'

apply_lcd4linux_display_theme_{{ display.name }}:
  cmd.run:
    - name: lcd4linux-theme apply --display '{{ display.name }}' '{{ display.theme }}' && echo '{{ display.theme }}' > '{{ dir }}/.omv-theme'
    - umask: '022'
    - unless: test "$(cat '{{ dir }}/.omv-theme' 2>/dev/null)" = '{{ display.theme }}'

{% endfor %}

{% set services = [('lcd4linux-ax206', config.enable)] %}
{% for display in displays %}
{% set _ = services.append(('lcd4linux-ax206@' ~ display.name, display.enable)) %}
{% endfor %}
{% for service, enable in services %}
{% if enable | to_bool %}

start_{{ service }}:
  service.running:
    - name: {{ service }}
    - enable: True

{% else %}

# With no display attached lcd4linux exits and systemd keeps restarting it.
# Between attempts the unit is "activating", which service.dead takes as
# already stopped, so stop it outright first; that also cancels the restart.
halt_{{ service }}:
  cmd.run:
    - name: systemctl stop {{ service }}
    - onlyif: test "$(systemctl show --property=ActiveState --value {{ service }})" != inactive

stop_{{ service }}:
  service.dead:
    - name: {{ service }}
    - enable: False

{% endif %}
{% endfor %}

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
