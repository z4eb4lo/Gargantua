#!/usr/bin/env bash
# Удаление Гаргантюа. Настройки и журналы в ~/.config/Gargantua остаются.
set -euo pipefail

sudo rm -rf /opt/gargantua
sudo rm -f /usr/share/applications/gargantua.desktop
rm -f "$HOME/.local/share/applications/gargantua.desktop"
rm -f "$HOME/.config/autostart/gargantua.desktop"
update-desktop-database "$HOME/.local/share/applications" 2>/dev/null || true
echo "Удалено. Настройки в ~/.config/Gargantua не тронуты."