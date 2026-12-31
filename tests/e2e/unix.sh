#!/bin/sh
set -eu
test "$GITHUB_ACTIONS" = true
py="$HOME/.local/share/keebzy-runtime/bin/python3"
if [ "$(uname)" = Linux ]; then
    export XDG_SESSION_TYPE=x11 GTK_MODULES=gail:atk-bridge
    openbox &
    sleep 1
    WAYLAND_DISPLAY=wayland-0 target/release/keebzy plan desktop --json | grep 'interactive-x11-session'
fi
if [ "${1:-browser}" = desktop ]; then
    "$py" -B tests/e2e/desktop-unix.py
else
    node tests/e2e/browser-unix.mjs
fi
