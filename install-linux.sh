#!/usr/bin/env bash
set -euo pipefail

PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
INSTALL_DIR="$HOME/.local/share/nulkast-deck"
BIN_LINK="$HOME/.local/bin/nulkast-deck"
DESKTOP_FILE="$HOME/.local/share/applications/nulkast-deck.desktop"
ICON_DIR="$HOME/.local/share/icons/hicolor/256x256/apps"
DOTNET_BIN="${DOTNET_BIN:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}"
LAUNCH=0

for arg in "$@"; do
    case "$arg" in
        --launch) LAUNCH=1 ;;
    esac
done

echo "=== NulKast-Deck Linux Build & Install Pipeline ==="

echo "[1/4] Publishing self-contained linux-x64 build..."
"$DOTNET_BIN" publish "$PROJECT_DIR/NulKastDeck.csproj" \
    -c Release \
    -r linux-x64 \
    --self-contained true \
    -o "$PROJECT_DIR/publish-linux" \
    --nologo

echo "[2/4] Installing to $INSTALL_DIR..."
mkdir -p "$INSTALL_DIR" "$HOME/.local/bin" "$HOME/.local/share/applications" "$ICON_DIR"
cp -rf "$PROJECT_DIR/publish-linux/"* "$INSTALL_DIR/"
chmod +x "$INSTALL_DIR/NulKast-Deck"
ln -sf "$INSTALL_DIR/NulKast-Deck" "$BIN_LINK"

echo "[3/4] Generating application icon..."
"$INSTALL_DIR/NulKast-Deck" --generate-icon || true
if [ -f "$INSTALL_DIR/nulkast-deck.png" ]; then
    cp -f "$INSTALL_DIR/nulkast-deck.png" "$ICON_DIR/nulkast-deck.png"
fi

echo "[4/4] Installing Freedesktop launcher ($DESKTOP_FILE)..."
cat > "$DESKTOP_FILE" <<EOF
[Desktop Entry]
Type=Application
Name=NulKast-Deck
Comment=System Audio Controller, 10-Band Parametric EQ & 60 FPS Real-Time Visualizer
Exec=$INSTALL_DIR/NulKast-Deck
Icon=nulkast-deck
Terminal=false
Categories=AudioVideo;Audio;Mixer;
Keywords=audio;equalizer;visualizer;eq;spectrum;pipewire;pulseaudio;
EOF

if [ "$LAUNCH" -eq 1 ]; then
    echo "Launching NulKast-Deck..."
    nohup "$INSTALL_DIR/NulKast-Deck" >/dev/null 2>&1 &
fi

echo "Done! Run 'nulkast-deck' from terminal or launch 'NulKast-Deck' from your application menu."
