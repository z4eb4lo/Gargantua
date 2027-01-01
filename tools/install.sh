#!/usr/bin/env bash
# Установка Гаргантюа: publish в /opt/gargantua и регистрация в рабочем столе.
# Использование: ./tools/install.sh [--autostart]
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

command -v dotnet >/dev/null 2>&1 || { echo "Нет dotnet: установите .NET 10 SDK"; exit 1; }
dotnet --info >/dev/null

echo "Сборка и публикация в /opt/gargantua…"
sudo dotnet publish "$ROOT/src/Gargantua.Linux" -c Release -r linux-x64 --self-contained false -o /opt/gargantua

DESKTOP="[Desktop Entry]
Type=Application
Name=Гаргантюа
Comment=Чёрная дыра для мусора, квазар для игр
Exec=/opt/gargantua/Gargantua --tray
Icon=drive-harddisk
Categories=Utility;System;
"

sudo mkdir -p /usr/share/applications
echo "$DESKTOP" | sudo tee /usr/share/applications/gargantua.desktop >/dev/null

mkdir -p "$HOME/.local/share/applications"
echo "$DESKTOP" > "$HOME/.local/share/applications/gargantua.desktop"

if [ "${1:-}" = "--autostart" ]; then
    mkdir -p "$HOME/.config/autostart"
    echo "$DESKTOP" > "$HOME/.config/autostart/gargantua.desktop"
fi

update-desktop-database "$HOME/.local/share/applications" 2>/dev/null || true
echo "Готово. Запуск: /opt/gargantua/Gargantua --tray"