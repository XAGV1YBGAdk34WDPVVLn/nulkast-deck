#!/usr/bin/env bash
set -euo pipefail

PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
WIN_INSTALL_DIR="/mnt/c/Users/oz_co/AppData/Local/Programs/NulKast-Deck"
WIN_EXE_PATH='C:\Users\oz_co\AppData\Local\Programs\NulKast-Deck\NulKast-Deck.exe'
WIN_INSTALL_WIN='C:\Users\oz_co\AppData\Local\Programs\NulKast-Deck'
DOTNET_BIN="/home/user/.dotnet/dotnet"
NO_LAUNCH=0

for arg in "$@"; do
    case "$arg" in
        --no-launch) NO_LAUNCH=1 ;;
    esac
done

echo "=== NulKast-Deck WSL -> Windows Build & Install Pipeline ==="

echo "[1/5] Verifying Release build..."
"$DOTNET_BIN" build "$PROJECT_DIR/NulKastDeck.csproj" -c Release --nologo

echo "[2/5] Stopping any running NulKast-Deck / legacy SonicDeck instance..."
/mnt/c/WINDOWS/system32/taskkill.exe /F /IM NulKast-Deck.exe </dev/null >/dev/null 2>&1 || true
/mnt/c/WINDOWS/system32/taskkill.exe /F /IM SonicDeck.exe </dev/null >/dev/null 2>&1 || true

echo "[3/5] Publishing self-contained win-x64 build..."
"$DOTNET_BIN" publish "$PROJECT_DIR/NulKastDeck.csproj" \
    -c Release \
    -r win-x64 \
    --self-contained true \
    -o "$PROJECT_DIR/publish" \
    --nologo

echo "[4/5] Installing to $WIN_INSTALL_DIR..."
mkdir -p "$WIN_INSTALL_DIR"
cp -rf "$PROJECT_DIR/publish/"* "$WIN_INSTALL_DIR/"

echo "[5/5] Registering Windows App Paths (Win+R -> nulkast-deck) & Start Menu shortcut..."
powershell.exe -NoProfile -NonInteractive -InputFormat None -Command "
    foreach (\$alias in @('nulkast-deck.exe', 'NulKast-Deck.exe')) {
        \$regPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\' + \$alias
        New-Item -Path \$regPath -Force | Out-Null
        Set-ItemProperty -Path \$regPath -Name '(Default)' -Value '$WIN_EXE_PATH'
        Set-ItemProperty -Path \$regPath -Name 'Path' -Value '$WIN_INSTALL_WIN'
    }
    Remove-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\sonicdeck.exe' -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path \$env:APPDATA 'Microsoft\Windows\Start Menu\Programs\SonicDeck.lnk') -Force -ErrorAction SilentlyContinue
    \$sh = New-Object -ComObject WScript.Shell
    \$lnk = \$sh.CreateShortcut((Join-Path \$env:APPDATA 'Microsoft\Windows\Start Menu\Programs\NulKast-Deck.lnk'))
    \$lnk.TargetPath = '$WIN_EXE_PATH'
    \$lnk.WorkingDirectory = '$WIN_INSTALL_WIN'
    \$lnk.IconLocation = '$WIN_EXE_PATH,0'
    \$lnk.Description = 'NulKast-Deck - System Audio Controller, Parametric EQ & Real-Time Visualizer'
    \$lnk.Save()
" </dev/null

if [ "$NO_LAUNCH" -eq 0 ]; then
    echo "Launching NulKast-Deck..."
    powershell.exe -NoProfile -NonInteractive -InputFormat None -Command "Start-Process -FilePath '$WIN_EXE_PATH' -WorkingDirectory '$WIN_INSTALL_WIN'" </dev/null
fi

echo "Done! Launch via Start Menu ('NulKast-Deck') or Win+R -> nulkast-deck"
