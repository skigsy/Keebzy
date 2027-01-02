#!/bin/sh
# Run from the source checkout as the desktop user.
set -eu
umask 077
if [ "$(id -u)" = 0 ]; then
    echo "Run as the signed-in desktop user." >&2
    exit 1
fi
cd "$(dirname "$0")/.."
runtime="$HOME/.local/share/keebzy-runtime"
case "$(uname)" in
    Darwin) python=python3.12 ;;
    Linux) python=/usr/bin/python3 ;;
    *) echo "Expected macOS or Linux" >&2; exit 1 ;;
esac
if [ -L "$runtime" ] || { [ -e "$runtime" ] && [ ! -f "$runtime/.keebzy-runtime" ]; }; then
    echo "Existing runtime directory has no Keebzy marker" >&2
    exit 1
fi
mkdir -p "$runtime"
chmod 700 "$runtime"
touch "$runtime/.keebzy-runtime"
if [ "$(uname)" = Darwin ]; then
    "$python" -I -m venv "$runtime"
else
    "$python" -I -m venv --system-site-packages "$runtime"
fi
py="$runtime/bin/python3"
"$py" -I -m pip install --only-binary=:all: PySide6-Essentials==6.8.3 >&2
if [ "$(uname)" = Darwin ]; then
    "$py" -I -m pip install pyobjc-framework-ApplicationServices==11.1 pyobjc-framework-Quartz==11.1 >&2
    "$py" -I -c 'import Quartz, ApplicationServices, AppKit'
else
    "$py" -I -c 'import pyatspi, Xlib'
fi
"$py" -I -c 'from PySide6.QtWidgets import QApplication'
cargo build --release --locked --target-dir target
if [ "$#" -gt 0 ]; then
    exec target/release/keebzy "$@"
fi
exec target/release/keebzy install
