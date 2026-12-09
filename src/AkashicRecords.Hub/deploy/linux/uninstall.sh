#!/usr/bin/env bash
# Removes the Akashic hub service and its program folder.
# The DATA folder (/var/lib/akashic-hub) and the "akashic" user are kept: remove them by hand
# if you really want to lose the journal, the paired devices and the media.
#
#   sudo bash uninstall.sh
set -euo pipefail

APP=/opt/akashic-hub

if [ "$(id -u)" -ne 0 ]; then echo "A lancer avec sudo : sudo bash uninstall.sh" >&2; exit 1; fi

if systemctl list-unit-files akashic-hub.service >/dev/null 2>&1; then
    systemctl disable --now akashic-hub 2>/dev/null || true
fi
# The nightly backup runs /opt/akashic-hub/backup.sh, which goes away below: stop it too, or it would keep firing at a
# missing script. The copies already on the backup disk are not touched. After a reinstall: sudo bash setup-backup.sh.
for u in akashic-disk-index.timer akashic-disk-index.path akashic-disk-health.timer akashic-backup.timer akashic-backup-check.timer; do systemctl disable --now $u 2>/dev/null || true; done
rm -f /etc/systemd/system/akashic-hub.service /etc/systemd/system/akashic-disk-index.{service,timer,path} /etc/systemd/system/akashic-disk-health.{service,timer} \
      /etc/systemd/system/akashic-backup.{service,timer} /etc/systemd/system/akashic-backup-check.{service,timer}
systemctl daemon-reload

# Only remove a folder that really is a hub install.
if [ -f "$APP/AkashicRecords.Hub" ]; then
    cd /
    rm -rf "$APP"
    echo "Dossier $APP supprime."
fi
echo "Service supprime. Donnees conservees dans /var/lib/akashic-hub"
echo "Sauvegarde de nuit arretee (les copies sur le disque restent). Apres une reinstallation : sudo bash setup-backup.sh"
