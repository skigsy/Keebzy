#!/bin/sh
# Build and install Keebzy from a trusted local checkout on macOS or Linux.
# Does not edit AI app configs or browser settings; run `keebzy install` afterwards.
set -eu

DIR="${KEEBZY_INSTALL_DIR:-$HOME/.local/bin}"
SRC="${1:-.}"

if [ ! -f "$SRC/Cargo.toml" ]; then
  echo "Run from a trusted Keebzy checkout or pass its path: sh install.sh /path/to/keebzy" >&2
  exit 2
fi
if ! command -v cargo >/dev/null 2>&1; then
  echo "Rust/Cargo is required on macOS and Linux until prebuilt Unix binaries are published." >&2
  exit 2
fi

(cd "$SRC" && cargo build --release --locked)
mkdir -p "$DIR"
cp "$SRC/target/release/keebzy" "$DIR/keebzy"
chmod 700 "$DIR/keebzy"
VER=$("$DIR/keebzy" --version)
echo "Installed $DIR/keebzy ($VER)"
case ":$PATH:" in
  *":$DIR:"*) ;;
  *) echo "Add to PATH if needed: export PATH=\"$DIR:\$PATH\"" ;;
esac
