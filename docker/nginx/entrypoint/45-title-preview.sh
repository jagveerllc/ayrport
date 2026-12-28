#!/bin/sh
# The shared 40-instance.sh needs an empty Angular root when it adds an
# operator's loading message. Insert the preview ahead of that message.
set -eu
shell=${1:-/tmp/instance-shell/index.html}
# shellcheck disable=SC2016 # nginx fills in $title_preview, not the shell.
sed -i 's|<app-root>|<app-root><!--# include virtual="/_title_preview/$title_preview" -->|' "$shell"
