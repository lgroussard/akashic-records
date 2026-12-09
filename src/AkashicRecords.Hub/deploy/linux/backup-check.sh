#!/usr/bin/env bash
# Monthly check of the backup disk (run by akashic-backup-check.timer, as root; GUIDE-REPRISE.md §6).
#
# The nightly copy (backup.sh) never reads back what it already wrote: a file gone bad on the disk, a database that
# no longer opens or a copy that silently stopped would only show on the day it is needed. This puts the latest
# backup back into a throw-away folder and compares it with the live hub:
#   1. the latest copy's age (more than 2 days: the nightly copy is not running);
#   2. the databases put back in the throw-away folder: SQLite's integrity check, then every row of the live hub that
#      had not changed since the copy must be in it, at the same revision;
#   3. a hub started on the restored databases (127.0.0.1, another port, nothing downloaded or computed) must answer
#      with the copy's head_seq: what a real restore would give;
#   4. every catalogue file (blobs/) read back in full: its name is the hash of its content; every live file older
#      than the copy must be there;
#   5. the sealed stores (cache/: every file read back, each index's integrity), the settings (reglages/), the user's
#      own files (fichiers/: every file read back, every live one older than the copy present);
#   6. the disk's health (SMART): the worn-out and unreadable places must not grow from one month to the next;
#   7. the restore kit (kit/): the hub ready to install, the same as the one running, and the PC's part read back
#      against its fingerprints (missing: said, so build-restore-kit.ps1 gets run).
# The backup disk is only ever read. The result goes to <data>/backup-check.json (the apps' Serveur screen, and a
# warning on the PC and phone when something is wrong) and the full report to <data>/backup-check.txt.
#
#   sudo systemctl start akashic-backup-check.service      # now (a few minutes for ~25 GB)
#   sudo cat /var/lib/akashic-hub/backup-check.txt         # the report
#
# Settings for a test away from the real server: AKASHIC_DATA, AKASHIC_APP, AKASHIC_MOUNT, AKASHIC_USER_FILES,
# AKASHIC_USER, AKASHIC_CHECK_OUT (where the result goes), AKASHIC_LOCK, AKASHIC_CHECK_PORT, AKASHIC_NO_HUB=1.
set -uo pipefail

DATA="${AKASHIC_DATA:-/var/lib/akashic-hub}"
APP="${AKASHIC_APP:-/opt/akashic-hub}"
MOUNT="${AKASHIC_MOUNT:-/mnt/akashic-sauvegarde}"
USER_FILES="${AKASHIC_USER_FILES:-/home/lgroussard/fichiers}"
SERVICE_USER="${AKASHIC_USER:-akashic}"
OUT="${AKASHIC_CHECK_OUT:-$DATA}"
LOCK="${AKASHIC_LOCK:-/run/akashic-backup.lock}"
PORT="${AKASHIC_CHECK_PORT:-5299}"
DEST="$MOUNT/akashic-sauvegarde"
STATUS="$OUT/backup-check.json"
REPORT="$OUT/backup-check.txt"
MAX_AGE_DAYS=2
export LC_COLLATE=C   # sort and comm must agree on the order

start=$(date +%s)
WORK=""
HUB_PID=""
problems=()
: > "$REPORT.part"

say() { echo "$*" | tee -a "$REPORT.part"; }
problem() { problems+=("$*"); say "  PROBLEME : $*"; }
json_str() { printf '%s' "$1" | sed 's/\\/\\\\/g; s/"/\\"/g' | tr -d '\n\r'; }
num() { [[ "${1:-}" =~ ^[0-9]+$ ]] && echo "$1" || echo null; }
cleanup() {
    [ -n "$HUB_PID" ] && { kill "$HUB_PID" 2>/dev/null; wait "$HUB_PID" 2>/dev/null; }
    [ -n "$WORK" ] && rm -rf "$WORK"
}
trap cleanup EXIT

# What the previous check saw of the disk's health, to compare.
prev() { grep -o "\"$1\": *[0-9]*" "$STATUS" 2>/dev/null | grep -o '[0-9]*$' || true; }
PREV_REALLOC=$(prev smart_reallocated)
PREV_PENDING=$(prev smart_pending)

# state message — written at the end of every run, whatever happened.
finish() {
    local state=$1 message=$2 list="" p
    for p in "${problems[@]+"${problems[@]}"}"; do list+="${list:+, }\"$(json_str "$p")\""; done
    cat > "$STATUS.part" <<JSON
{"state": "$state", "at": "$(date -u +%FT%TZ)", "message": "$(json_str "$message")", "problems": [$list], "backup_day": "${DAY:-}", "backup_head": $(num "${BAK_HEAD:-}"), "live_head": $(num "${LIVE_HEAD:-}"), "rows": $(num "${ROWS:-}"), "files": $(num "${BLOB_COUNT:-}"), "bad_files": $(num "${BAD_COUNT:-}"), "smart_health": "${SMART_HEALTH:-}", "smart_reallocated": $(num "${REALLOC:-}"), "smart_pending": $(num "${PENDING:-}"), "seconds": $(( $(date +%s) - start ))}
JSON
    chmod 644 "$STATUS.part" && mv -f "$STATUS.part" "$STATUS"
    say ""
    say "Resultat : $state${message:+ — $message} ($(( $(date +%s) - start )) s)"
    mv -f "$REPORT.part" "$REPORT"; chmod 644 "$REPORT"
}
trap 'finish failed "la verification s est arretee sur une erreur (journalctl -u akashic-backup-check)"; exit 1' ERR

say "Verification de la sauvegarde, $(date '+%A %d %B %Y a %H:%M')"

# Never while the nightly copy writes (backup.sh takes the same lock).
exec 9>"$LOCK"
flock -w 7200 9 || { finish failed "la copie de nuit ne s est pas terminee en 2 h"; exit 1; }

if ! mountpoint -q "$MOUNT"; then mount "$MOUNT" 2>/dev/null || true; fi
if ! mountpoint -q "$MOUNT" && [ "${AKASHIC_MOUNT:-}" = "" ]; then
    say "Disque de sauvegarde absent : rien a verifier ce mois-ci."
    finish absent "disque de sauvegarde non branche"
    exit 0
fi
if [ ! -d "$DEST/base" ]; then
    problem "pas de dossier akashic-sauvegarde/base sur le disque"
    finish problems "${problems[0]}"
    exit 0
fi

# ------------------------------------------------------------------ 1. the latest copy
latest() { { ls -1 "$DEST/base/$1-"*.db 2>/dev/null || true; } | sort | tail -1; }
BAK_DB=$(latest hub)
BAK_DL=$(latest downloads)
if [ -z "$BAK_DB" ]; then
    problem "aucune base hub-AAAA-MM-JJ.db sur le disque"
    finish problems "${problems[0]}"
    exit 0
fi
DAY=$(basename "$BAK_DB" .db); DAY=${DAY#hub-}
# The databases are copied first; the files right after. A file older than the database copy is in the backup.
BAK_TIME=$(stat -c %Y "$BAK_DB")
age_days=$(( ($(date +%s) - BAK_TIME) / 86400 ))
say ""
say "1. Derniere copie : $DAY ($age_days jour(s))"
[ "$age_days" -gt "$MAX_AGE_DAYS" ] && problem "la derniere copie date de $age_days jours ($DAY) : la copie de nuit ne tourne plus"

# ------------------------------------------------------------------ 2. the databases, put back in a throw-away folder
WORK=$(mktemp -d /var/tmp/akashic-verification.XXXXXX)
mkdir -p "$WORK/data"
say ""
say "2. Bases remises dans $WORK"
restore_db() { # backup file, target name
    if ! cat "$1" > "$WORK/data/$2" 2>/dev/null; then problem "$(basename "$1") ne se relit pas sur le disque"; return 1; fi
    local ok; ok=$(sqlite3 "$WORK/data/$2" "pragma integrity_check" 2>&1 | head -1)
    if [ "$ok" != ok ]; then problem "$(basename "$1") abimee (controle SQLite : $ok)"; return 1; fi
    say "  $(basename "$1") : relue, intacte"
}
DB_OK=0
restore_db "$BAK_DB" hub.db && DB_OK=1
[ -n "$BAK_DL" ] && { restore_db "$BAK_DL" downloads.db || true; }

if [ "$DB_OK" -eq 1 ]; then
    BAK_HEAD=$(sqlite3 "$WORK/data/hub.db" "select coalesce(max(seq),0) from sync_log")
    ROWS=$(sqlite3 "$WORK/data/hub.db" "select count(*) from entities")
    say "  head_seq de la copie : $BAK_HEAD, $ROWS lignes"
    if [ -f "$DATA/hub.db" ]; then
        # The live hub, frozen at this instant with SQLite's online backup (it keeps running).
        sqlite3 "$DATA/hub.db" ".backup '$WORK/live.db'"
        LIVE_HEAD=$(sqlite3 "$WORK/live.db" "select coalesce(max(seq),0) from sync_log")
        say "  head_seq du hub en service : $LIVE_HEAD"
        [ "$BAK_HEAD" -gt "$LIVE_HEAD" ] && problem "la copie est en avance sur le hub en service ($BAK_HEAD > $LIVE_HEAD) : le hub a perdu des donnees ?"
        say "  par sorte (en service / copie / manquantes dans la copie) :"
        missing=$(sqlite3 -separator ' ' "$WORK/live.db" "
            attach '$WORK/data/hub.db' as b;
            create temp table later as select distinct entity_type, entity_id from main.sync_log where seq > $BAK_HEAD;
            select l.entity_type, count(*),
                   (select count(*) from b.entities x where x.entity_type = l.entity_type),
                   sum(case when (x.rev is null or x.rev <> l.rev or x.deleted <> l.deleted)
                             and not exists (select 1 from later t where t.entity_type = l.entity_type and t.entity_id = l.entity_id)
                            then 1 else 0 end)
            from main.entities l left join b.entities x on x.entity_type = l.entity_type and x.entity_id = l.entity_id
            group by l.entity_type order by l.entity_type;")
        while read -r type live bak miss; do
            [ -z "$type" ] && continue
            say "    $type : $live / $bak / $miss"
            [ "$miss" -gt 0 ] && problem "$miss $type absent(e)s de la copie ou en retard"
        done <<< "$missing"
    else
        say "  (pas de hub en service dans $DATA : pas de comparaison)"
    fi
fi

# ------------------------------------------------------------------ 3. a hub started on what was put back
say ""
if [ "$DB_OK" -eq 1 ] && [ "${AKASHIC_NO_HUB:-}" != 1 ] && [ -x "$APP/AkashicRecords.Hub" ]; then
    say "3. Un hub d'essai sur la copie (127.0.0.1:$PORT)"
    rm -f "$WORK/live.db"
    run_as=()
    if [ "$(id -u)" -eq 0 ] && id "$SERVICE_USER" >/dev/null 2>&1; then
        chown -R "$SERVICE_USER:" "$WORK"
        run_as=(runuser -u "$SERVICE_USER" --)
    fi
    "${run_as[@]}" "$APP/AkashicRecords.Hub" --Hub:DataDir="$WORK/data" --Hub:Port="$PORT" --Hub:Listen=127.0.0.1 \
        --Hub:Downloads=false --Hub:Compute=false > "$WORK/hub.log" 2>&1 &
    HUB_PID=$!
    answer=""
    for _ in $(seq 60); do
        answer=$(curl -s --max-time 2 "http://127.0.0.1:$PORT/health" | grep -o '"head_seq": *[0-9]*' | grep -o '[0-9]*$' || true)
        [ -n "$answer" ] && break
        kill -0 "$HUB_PID" 2>/dev/null || break
        sleep 1
    done
    kill "$HUB_PID" 2>/dev/null || true; wait "$HUB_PID" 2>/dev/null || true; HUB_PID=""
    if [ -z "$answer" ]; then
        problem "un hub lance sur la copie ne repond pas ($(tail -1 "$WORK/hub.log" 2>/dev/null | cut -c1-120))"
    elif [ "$answer" != "$BAK_HEAD" ]; then
        problem "le hub d'essai donne head_seq $answer au lieu de $BAK_HEAD"
    else
        say "  il repond, head_seq $answer : OK"
    fi
else
    say "3. Hub d'essai : saute"
fi

# ------------------------------------------------------------------ 4. the catalogue's files
say ""
say "4. Fichiers du catalogue : relus un par un (quelques minutes)"
# Every live file older than the copy must be on the disk, at the same size.
if [ -d "$DATA/blobs" ]; then
    absent=$(comm -23 <(cd "$DATA/blobs" && find . -type f ! -path './tmp/*' ! -newermt "@$BAK_TIME" -printf '%P %s\n' | sort) \
                      <(cd "$DEST/blobs" && find . -type f -printf '%P %s\n' | sort) | cut -d' ' -f1)
    n=$(grep -c . <<< "$absent" || true)
    if [ "$n" -gt 0 ]; then
        problem "$n fichier(s) du hub manquent sur le disque (ou n'ont pas la bonne taille), ex. $(head -1 <<< "$absent")"
        head -20 <<< "$absent" | sed 's/^/    /' >> "$REPORT.part"
    fi
fi
# Every file on the disk read back in full; its name is the SHA-256 of its content.
sums="$WORK/sums"
(cd "$DEST/blobs" && find . -type f -print0 | xargs -0 -r sha256sum 2> "$WORK/unreadable" > "$sums") || true
BLOB_COUNT=$(cd "$DEST/blobs" && find . -type f | wc -l)
unreadable=$(grep -c . "$WORK/unreadable" || true)
damaged=$(awk '{ n = split($2, a, "/"); name = a[n]; if (name ~ /^[0-9a-f]{64}$/ && $1 != name) print $2 }' "$sums")
nd=$(grep -c . <<< "$damaged" || true)
BAD_COUNT=$(( unreadable + nd ))
say "  $BLOB_COUNT fichiers sur le disque, $unreadable illisible(s), $nd abime(s)"
if [ "$unreadable" -gt 0 ]; then
    problem "$unreadable fichier(s) du catalogue illisible(s) sur le disque (endroit abime)"
    head -20 "$WORK/unreadable" | sed 's/^/    /' >> "$REPORT.part"
fi
if [ "$nd" -gt 0 ]; then
    problem "$nd fichier(s) du catalogue abime(s) sur le disque (contenu change)"
    head -20 <<< "$damaged" | sed 's/^/    /' >> "$REPORT.part"
fi

# ------------------------------------------------------------------ 5. sealed stores, settings, the user's files
say ""
say "5. Coffres, reglages, fichiers personnels"
LIVE_CACHE="$DATA/compute/models/.cache"
if [ -d "$DEST/cache" ]; then
    bad=0
    while IFS= read -r -d '' f; do cat "$f" > /dev/null 2>&1 || bad=$((bad + 1)); done < <(find "$DEST/cache" -type f -print0)
    [ "$bad" -gt 0 ] && problem "$bad fichier(s) des coffres illisible(s) sur le disque"
    for idx in "$DEST"/cache/*/i; do
        [ -f "$idx" ] || continue
        cp "$idx" "$WORK/i.db" 2>/dev/null || continue
        ok=$(sqlite3 "$WORK/i.db" "pragma integrity_check" 2>&1 | head -1)
        [ "$ok" = ok ] || problem "l'index du coffre $(basename "$(dirname "$idx")") est abime"
    done
    there=$(find "$DEST/cache" -type f | wc -l)
    here=0
    [ -d "$LIVE_CACHE" ] && here=$(find "$LIVE_CACHE" -type f ! -path '*/t/*' ! -name 'i-wal' ! -name 'i-shm' ! -newermt "@$BAK_TIME" | wc -l)
    say "  coffres : $there fichiers sur le disque, $here dans le hub avant la copie"
    [ "$there" -lt "$here" ] && problem "les coffres du disque ont $there fichiers, le hub en avait $here avant la copie"
elif [ -d "$LIVE_CACHE" ] && [ -n "$(ls -A "$LIVE_CACHE" 2>/dev/null)" ]; then
    problem "pas de coffres (cache/) sur le disque alors que le hub en a"
fi
if [ -f "$APP/hub.local.json" ]; then
    if [ ! -f "$DEST/reglages/hub.local.json" ]; then problem "reglages/hub.local.json absent du disque"
    elif ! cmp -s "$APP/hub.local.json" "$DEST/reglages/hub.local.json"; then
        [ "$APP/hub.local.json" -nt "$BAK_DB" ] || problem "reglages/hub.local.json differe de celui en service"
    else say "  reglages : hub.local.json identique a celui en service"; fi
fi
[ -f "$DATA/mail-state.json" ] && [ ! -f "$DEST/reglages/mail-state.json" ] && problem "reglages/mail-state.json absent du disque"
if [ -d "$USER_FILES" ] && [ -d "$DEST/fichiers" ]; then
    absent=$(comm -23 <(cd "$USER_FILES" && find . -type f ! -newermt "@$BAK_TIME" -printf '%P\t%s\n' | sort) \
                      <(cd "$DEST/fichiers" && find . -type f -printf '%P\t%s\n' | sort) | cut -f1)
    n=$(grep -c . <<< "$absent" || true)
    [ "$n" -gt 0 ] && problem "$n fichier(s) personnel(s) manquent sur le disque, ex. $(head -1 <<< "$absent")"
    bad=0
    while IFS= read -r -d '' f; do cat "$f" > /dev/null 2>&1 || bad=$((bad + 1)); done < <(find "$DEST/fichiers" -type f -print0)
    [ "$bad" -gt 0 ] && problem "$bad fichier(s) personnel(s) illisible(s) sur le disque"
    say "  fichiers personnels : $(find "$DEST/fichiers" -type f | wc -l) sur le disque, relus"
fi

# ------------------------------------------------------------------ 6. the disk's health
say ""
dev=$(findmnt -no SOURCE "$MOUNT" 2>/dev/null || true)
disk=""
[ -n "$dev" ] && disk=$(lsblk -no PKNAME "$dev" 2>/dev/null | head -1)
if [ -n "$disk" ] && command -v smartctl >/dev/null && [ "$(id -u)" -eq 0 ]; then
    smart=$(smartctl -H -A -d sat "/dev/$disk" 2>/dev/null || true)
    SMART_HEALTH=$(grep -o 'overall-health self-assessment test result: [A-Z]*' <<< "$smart" | awk '{print $NF}')
    REALLOC=$(awk '$2 == "Reallocated_Sector_Ct" { print $10 }' <<< "$smart")
    PENDING=$(awk '$2 == "Current_Pending_Sector" { print $10 }' <<< "$smart")
    say "6. Sante du disque (/dev/$disk) : ${SMART_HEALTH:-?}, $REALLOC endroits remplaces, $PENDING illisibles en attente (le mois dernier : ${PREV_REALLOC:-?} et ${PREV_PENDING:-?})"
    [ -n "$SMART_HEALTH" ] && [ "$SMART_HEALTH" != PASSED ] && problem "le disque de sauvegarde se declare en panne (SMART $SMART_HEALTH) : le remplacer"
    if [[ "$REALLOC" =~ ^[0-9]+$ && "$PREV_REALLOC" =~ ^[0-9]+$ && "$REALLOC" -gt "$PREV_REALLOC" ]] ||
       [[ "$PENDING" =~ ^[0-9]+$ && "$PREV_PENDING" =~ ^[0-9]+$ && "$PENDING" -gt "$PREV_PENDING" ]]; then
        problem "le disque de sauvegarde s'use : $REALLOC endroits remplaces et $PENDING illisibles (${PREV_REALLOC} et ${PREV_PENDING} le mois dernier)"
    fi
else
    say "6. Sante du disque : non lue (smartctl, ou root, absent)"
fi

# ------------------------------------------------------------------ 7. the restore kit
# What makes the disk enough on its own (GUIDE-REPRISE.md §6): the hub ready to install, and the PC's part (Windows
# app, APK, signing key, source code), each file read back against its fingerprint.
say ""
say "7. Kit de reprise"
if [ ! -f "$DEST/kit/hub-linux-x64/AkashicRecords.Hub" ] || [ ! -f "$DEST/kit/hub-linux-x64/install.sh" ] || [ ! -f "$DEST/kit/hub-linux-x64/restore.sh" ]; then
    problem "kit de reprise : le hub (kit/hub-linux-x64) manque sur le disque"
elif [ -f "$APP/AkashicRecords.Hub" ] && ! cmp -s "$APP/AkashicRecords.Hub" "$DEST/kit/hub-linux-x64/AkashicRecords.Hub"; then
    [ "$APP/AkashicRecords.Hub" -nt "$BAK_DB" ] || problem "kit de reprise : le hub du disque differe de celui en service"
else
    say "  hub : present, identique a celui en service"
fi
if [ -f "$DEST/kit/pc/SHA256SUMS" ]; then
    if (cd "$DEST/kit/pc" && sha256sum -c --quiet SHA256SUMS > "$WORK/kit-sums" 2>&1); then
        say "  kit du PC : $(head -1 "$DEST/kit/pc/CONTENU.txt" 2>/dev/null | tr -d '\r'), relu et intact"
    else
        problem "kit de reprise : des fichiers du kit du PC sont abimes ou illisibles"
        head -10 "$WORK/kit-sums" | sed 's/^/    /' >> "$REPORT.part"
    fi
else
    problem "kit de reprise : le kit du PC (appli Windows, APK, cle, code) n'a jamais ete envoye : build-restore-kit.cmd sur le PC"
fi

if [ "${#problems[@]}" -eq 0 ]; then
    finish ok "copie du $DAY : bases, $BLOB_COUNT fichiers et coffres relus et complets"
else
    msg="${problems[0]}"
    [ "${#problems[@]}" -gt 1 ] && msg+=" (et $(( ${#problems[@]} - 1 )) autre(s))"
    finish problems "$msg"
fi
exit 0
