#!/bin/sh
set -eu
test "$GITHUB_ACTIONS" = true
py="$HOME/.local/share/keebzy-runtime/bin/python3"
if [ "$(uname)" = Linux ]; then
    export XDG_SESSION_TYPE=x11 GTK_MODULES=gail:atk-bridge
    openbox &
    sleep 1
    WAYLAND_DISPLAY=wayland-0 "$py" -c "import sys; sys.path.insert(0, 'src'); import companion; assert not companion.x11(), 'Wayland must disable X11 desktop'"
fi
if [ "${1:-browser}" = desktop ]; then
    "$py" -B tests/e2e/desktop-unix.py
else
    node tests/e2e/browser-unix.mjs
fi
