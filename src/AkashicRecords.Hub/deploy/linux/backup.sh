#!/usr/bin/env bash
# Nightly copy of the hub to the external disk (run by akashic-backup.timer, as root).
#
#   <disk>/akashic-sauvegarde/
#       base/hub-AAAA-MM-JJ.db, downloads-AAAA-MM-JJ.db   the databases: each day of the last week, each week of
#                                                         the last 5, each month of the last year (keep_history)
#       blobs/                                            every file of the catalogue (music, photos, books…)
#       effaces/AAAA-MM-JJ/blobs/                         catalogue files that left blobs/ that night, kept 6 months
#       fichiers/                                         the user's own folder (~lgroussard/fichiers)
#       cache/                                            the keyed cache stores, encrypted (see below)
#       reglages/                                         hub.local.json, mail-state.json (no password)
#       kit/                                              the restore kit: the hub itself, and what build-restore-kit.ps1 sent
#                                                         from the PC (Windows app, APK, signing key, source, guide)
#       DERNIERE-SAUVEGARDE.txt                           when and what, readable from any computer
#
# The databases are copied with SQLite's online backup (consistent while the hub runs). The catalogue's files follow the
# hub (moved to effaces/ once the hub removed them for good, 30 days after they stopped being used, and kept there
# 6 months more). The user's own files are only added or updated, never removed from the copy: a file deleted by
# mistake there is still on the disk.
# No disk plugged in: nothing happens, the next night tries again.
set -euo pipefail

MOUNT=/mnt/akashic-sauvegarde
DATA=/var/lib/akashic-hub
USER_FILES=/home/lgroussard/fichiers
KIT_SRC=/home/lgroussard/kit-reprise     # sent by build-restore-kit.ps1 on the PC
APP_DIR=/opt/akashic-hub
DEST="$MOUNT/akashic-sauvegarde"
EFFACES_DAYS=183   # deleted catalogue files kept aside this long (effaces/)

log() { echo "$(date '+%F %T') $*"; }
# History of the databases, like a calendar: every day of the last week, then the last copy of each week for 5 weeks,
# then the last copy of each month for a year (about 25 copies of ~11 MB). A mistake noticed late (a wrong import, a
# mass delete synced everywhere) can still be looked up in a copy from before it (GUIDE-REPRISE.md §6, restore.sh --date).
# keep_history <folder> <prefix> [today AAAA-MM-JJ]: removes the other <prefix>-AAAA-MM-JJ.db files.
keep_history() {
    local dir=$1 prefix=$2 today=${3:-$(date +%F)} now f d age week month
    now=$(date -u -d "$today" +%s)
    declare -A weeks=() months=()
    while IFS= read -r f; do
        [ -n "$f" ] || continue
        d=${f##*/$prefix-}; d=${d%.db}
        [[ $d =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}$ ]] || continue
        age=$(( (now - $(date -u -d "$d" +%s)) / 86400 ))
        week=$(date -d "$d" +%G-%V); month=${d:0:7}
        if [ "$age" -lt 7 ]; then :
        elif [ "$age" -lt 35 ] && [ -z "${weeks[$week]:-}" ]; then :
        elif [ "$age" -lt 366 ] && [ -z "${months[$month]:-}" ]; then :
        else rm -f "$f"; continue; fi
        weeks[$week]=1; months[$month]=1
    done < <(ls -1 "$dir/$prefix-"*.db 2>/dev/null | sort -r)
}

# What the apps' "Serveur" screen shows (ServerStatus.cs): the last run's outcome, written after every run.
STATUS="$DATA/backup-status.json"
start=$(date +%s)
status() { # state message [bytes files]
    local last_ok
    last_ok=$(grep -o '"last_ok_at": *"[^"]*"' "$STATUS" 2>/dev/null | sed 's/.*: *"\(.*\)"/\1/' || true)
    [ "$1" = ok ] && last_ok=$(date -u +%FT%TZ)
    local total=null free=null
    if mountpoint -q "$MOUNT"; then
        read -r total free < <(df -B1 --output=size,avail "$MOUNT" | tail -1) || true
    fi
    cat > "$STATUS.part" <<JSON
{"state": "$1", "at": "$(date -u +%FT%TZ)", "last_ok_at": "${last_ok}", "message": "$2", "bytes": ${3:-null}, "files": ${4:-null}, "disk_total": ${total:-null}, "disk_free": ${free:-null}, "seconds": $(( $(date +%s) - start ))}
JSON
    chmod 644 "$STATUS.part" && mv -f "$STATUS.part" "$STATUS"
}
trap 'status failed "la copie s est arretee sur une erreur (journalctl -u akashic-backup)"' ERR

if ! mountpoint -q "$MOUNT"; then
    mount "$MOUNT" 2>/dev/null || true
fi
if ! mountpoint -q "$MOUNT"; then
    log "disque de sauvegarde absent : rien a faire cette nuit"
    status absent "disque de sauvegarde non branche"
    exit 0
fi
if ! touch "$MOUNT/.akashic-test" 2>/dev/null; then
    log "disque monte en lecture seule (Windows ne l'a pas ejecte proprement ?) : sauvegarde impossible"
    status failed "disque en lecture seule (mal ejecte de Windows ?)"
    exit 1
fi
rm -f "$MOUNT/.akashic-test"

# The monthly check (backup-check.sh) reads the disk under the same lock: never both at once.
exec 9>/run/akashic-backup.lock
flock 9

mkdir -p "$DEST/base" "$DEST/blobs" "$DEST/fichiers"
day=$(date +%F)

for db in hub downloads; do
    if [ -f "$DATA/$db.db" ]; then
        sqlite3 "$DATA/$db.db" ".backup '$DEST/base/$db-$day.db.part'"
        mv -f "$DEST/base/$db-$day.db.part" "$DEST/base/$db-$day.db"
    fi
done
for db in hub downloads; do keep_history "$DEST/base" "$db"; done

# Content-addressed blobs never change once written. The copy follows the hub: a file the hub removed for good
# (BlobCleaner.cs, 30 days after nothing used it any more) leaves the copy too.
# Brake: if the hub holds less than half of what the copy holds, something went wrong on the hub (lost data, wrong
# folder): add only, remove nothing, and say so.
here=$(find "$DATA/blobs" -type f ! -path '*/tmp/*' | wc -l)
there=$(find "$DEST/blobs" -type f 2>/dev/null | wc -l)
if [ "$there" -gt 100 ] && [ $((here * 2)) -lt "$there" ]; then
    log "frein : le hub n'a que $here fichiers contre $there dans la copie, rien n'est retire de la copie"
    rsync -rt --size-only --exclude tmp/ "$DATA/blobs/" "$DEST/blobs/"
else
    # What leaves the copy is not lost at once: it goes to effaces/AAAA-MM-JJ/blobs/ and stays there EFFACES_DAYS days,
    # so a photo deleted by mistake can still be found months later (with an older database: restore.sh --date).
    rsync -rt --size-only --delete --backup --backup-dir="$DEST/effaces/$day/blobs" --exclude tmp/ "$DATA/blobs/" "$DEST/blobs/"
fi
# The deleted files kept aside: removed for good after EFFACES_DAYS days.
if [ -d "$DEST/effaces" ]; then
    for old in "$DEST/effaces"/*/; do
        old=${old%/}; d=${old##*/}
        [[ $d =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}$ ]] || continue
        if [ $(( ( $(date -u -d "$day" +%s) - $(date -u -d "$d" +%s) ) / 86400 )) -ge "$EFFACES_DAYS" ]; then rm -rf "$old"; fi
    done
fi
[ -d "$USER_FILES" ] && rsync -rt "$USER_FILES/" "$DEST/fichiers/"

# Keyed cache stores (ComputeCache.cs, DataDir/compute/models/.cache): already encrypted by the devices, the hub cannot
# read them and neither can the disk. The copy follows the hub exactly (a store or object removed there leaves here
# the next night), with the same brake as the blobs. Each store's index "i" is a live SQLite file: copied with the
# online backup, never with rsync.
CACHE="$DATA/compute/models/.cache"
if [ -d "$CACHE" ]; then
    mkdir -p "$DEST/cache"
    here=$(find "$CACHE" -type f ! -path '*/t/*' | wc -l)
    there=$(find "$DEST/cache" -type f | wc -l)
    del=--delete
    if [ "$there" -gt 20 ] && [ $((here * 2)) -lt "$there" ]; then
        log "frein : le cache n'a que $here fichiers contre $there dans la copie, rien n'est retire de la copie"
        del=
    fi
    rsync -rt $del --exclude '/*/i' --exclude '/*/i-wal' --exclude '/*/i-shm' --exclude '/*/t/' "$CACHE/" "$DEST/cache/"
    for store in "$CACHE"/*/; do
        store=${store%/}
        [ -f "$store/i" ] || continue
        id=${store##*/}
        mkdir -p "$DEST/cache/$id"
        sqlite3 "$store/i" ".backup '$DEST/cache/$id/i.part'"
        mv -f "$DEST/cache/$id/i.part" "$DEST/cache/$id/i"
    done
    # rsync keeps what it was told to skip: a store gone from the hub still has its "i" here. Remove it too.
    if [ -n "$del" ]; then
        for copy in "$DEST/cache"/*/; do
            copy=${copy%/}
            [ -d "$CACHE/${copy##*/}" ] || rm -rf "$copy"
        done
    fi
fi

# The hub's own settings needed to rebuild it (GUIDE-REPRISE.md §6). Not mail.json: it holds the mailbox password.
mkdir -p "$DEST/reglages"
for f in /opt/akashic-hub/hub.local.json "$DATA/mail-state.json"; do
    [ -f "$f" ] && cp -f "$f" "$DEST/reglages/"
done

# The restore kit (GUIDE-REPRISE.md §6): what it takes to start again when the server AND every device are lost, so the
# disk alone is enough (no PC, no GitHub, no build). The hub that runs here, always the version that matches the
# data (without hub.local.json: that one is in reglages/), and what the PC sent with build-restore-kit.ps1 (Windows
# app, APK, signing key, source code, guide), taken only when it arrived whole (SHA256SUMS is written last).
mkdir -p "$DEST/kit"
rsync -rt --delete --exclude hub.local.json --exclude '*.avant-restauration' "$APP_DIR/" "$DEST/kit/hub-linux-x64/"
if [ -f "$KIT_SRC/SHA256SUMS" ]; then
    rsync -rt --delete "$KIT_SRC/" "$DEST/kit/pc/"
fi
cat > "$DEST/kit/LISEZ-MOI.txt" <<'TXT'
KIT DE REPRISE AKASHIC : repartir de ce seul disque (serveur et appareils perdus)
Le detail : pc/GUIDE-REPRISE.md, partie 6. En bref :

1. Une machine sous Ubuntu Server 24.04, reliee au reseau, SSH active. Brancher ce disque dessus, puis :
     sudo mkdir -p /mnt/s && sudo mount -t ntfs3 -o ro LABEL=STOCKAGE /mnt/s
     cp -r /mnt/s/akashic-sauvegarde/kit/hub-linux-x64 ~/hub && cd ~/hub
     sudo bash install.sh                        (installe le serveur, vide)
     sudo bash restore.sh /mnt/s --dry-run       (ce qu'il ferait)
     sudo bash restore.sh /mnt/s                 (remet les donnees)
     sudo umount /mnt/s && sudo bash setup-backup.sh    (la sauvegarde de nuit, avec ce disque)
   Puis : sudo tailscale up (si Tailscale), sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub mail (boite des reservations),
   et un code par appareil : sudo -u akashic /opt/akashic-hub/AkashicRecords.Hub pair
2. PC Windows : decompresser pc/appli-pc-win-x64.zip n'importe ou, lancer AkashicRecords.App.exe,
   Reglages -> Synchronisation : adresse du serveur (http://<adresse>:5199) + code -> Appairer. Tout revient.
3. Telephone Android : copier pc/akashic-records.apk dessus, l'installer, Plus -> Reglages -> Synchronisation, pareil.
   Si Android refuse de l'ouvrir : sur un PC Windows, pc/installer-telephone-par-cable.cmd, telephone branche en USB.
4. Documents scelles : la phrase (sur papier). Elle n'est nulle part ailleurs.
5. Le code : git clone pc/akashic-records.bundle akashic-records ; pc/debug.keystore = la cle pour signer l'APK.

Contenu et dates du kit du PC : pc/CONTENU.txt. Verifier les fichiers : cd pc && sha256sum -c SHA256SUMS
TXT
kit_pc="jamais envoye (build-restore-kit.ps1 sur le PC)"
[ -f "$DEST/kit/pc/CONTENU.txt" ] && kit_pc=$(head -1 "$DEST/kit/pc/CONTENU.txt" | tr -d '\r')
blobs=$(find "$DEST/blobs" -type f | wc -l)
size=$(du -sh "$DEST" | cut -f1)
{
    echo "Derniere sauvegarde : $(date '+%A %d %B %Y a %H:%M')"
    echo "Duree : $(( $(date +%s) - start )) s"
    echo "Taille totale : $size"
    echo "Fichiers du catalogue : $blobs"
    echo "Bases gardees : $(ls -1 "$DEST/base" | tr '\n' ' ')"
    [ -d "$DEST/effaces" ] && echo "Fichiers effaces gardes a part : $(find "$DEST/effaces" -type f | wc -l) (dossier effaces, 6 mois)"
    echo "Kit de reprise : hub du serveur copie ; kit du PC : $kit_pc (voir kit/LISEZ-MOI.txt)"
} > "$DEST/DERNIERE-SAUVEGARDE.txt"
log "sauvegarde faite : $size, $blobs fichiers du catalogue"
status ok "" "$(du -sb "$DEST" | cut -f1)" "$blobs"
