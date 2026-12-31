#!/bin/sh
# Run from the source checkout as the desktop user.
set -eu
umask 077
cd "$(dirname "$0")/.."
runtime="$HOME/.local/share/keebzy-runtime"
case "$(uname)" in
    Darwin) python=python3.12 ;;
    Linux) python=/usr/bin/python3 ;;
    *) echo "Expected macOS or Linux" >&2; exit 1 ;;
esac
if [ -e "$runtime" ] && [ ! -f "$runtime/.keebzy-runtime" ]; then
    echo "Existing runtime directory has no Keebzy marker" >&2
    exit 1
fi
mkdir -p "$runtime"
touch "$runtime/.keebzy-runtime"
"$python" -m venv --system-site-packages "$runtime"
py="$runtime/bin/python3"
"$py" -I -m pip install --only-binary=:all: PySide6-Essentials==6.8.3
if [ "$(uname)" = Darwin ]; then
    "$py" -I -m pip install pyobjc-framework-ApplicationServices==11.1 pyobjc-framework-Quartz==11.1
    "$py" -I -c 'import Quartz, ApplicationServices, AppKit'
else
    "$py" -I -c 'import pyatspi, Xlib'
fi
"$py" -I -c 'from PySide6.QtWidgets import QApplication'
cargo build --release --locked
if [ "$#" -gt 0 ]; then
    exec target/release/keebzy "$@"
fi
exec target/release/keebzy setup
