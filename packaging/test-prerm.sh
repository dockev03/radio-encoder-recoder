#!/usr/bin/env bash
# Tests de debian/prerm, avec de faux pgrep et curl. Demande jq.
set -euo pipefail

prerm="$(cd "$(dirname "$0")" && pwd)/debian/prerm"
work="$(mktemp -d)"
sleep 60 &                   # joue le service : le prerm lit son environnement
service=$!
trap 'kill "$service"; rm -rf "$work"' EXIT

cat > "$work/pgrep" <<'FAKE'
#!/bin/sh
[ -n "$FAKE_PID" ] && echo "$FAKE_PID"
FAKE
cat > "$work/curl" <<'FAKE'
#!/bin/sh
for url; do :; done
case "$url" in
    */recording/status) answer="$FAKE_RECORDING" ;;
    *) answer="$FAKE_STATUS" ;;
esac
[ -n "$answer" ] || exit 7
echo "$answer"
FAKE
chmod +x "$work/pgrep" "$work/curl"

idle='{"stream":{"requested":false}}'
live='{"stream":{"requested":true}}'
failures=0

# check <nom> <code attendu> <action> <pid> <statut> <enregistrement>
check() {
    local code=0
    PATH="$work:$PATH" FAKE_PID="$4" FAKE_STATUS="$5" FAKE_RECORDING="$6" sh "$prerm" "$3" 2> /dev/null || code=$?
    if [ "$code" != "$2" ]; then
        echo "ÉCHEC : $1 (code $code, attendu $2)"
        failures=$((failures + 1))
    fi
}

check "service arrêté"           0 upgrade        ""         ""      ""
check "au repos"                 0 upgrade        "$service" "$idle" '{"status":"stopped"}'
check "enregistrement en erreur" 0 remove         "$service" "$idle" '{"status":"error"}'
check "diffusion demandée"       1 upgrade        "$service" "$live" '{"status":"stopped"}'
check "enregistrement"           1 remove         "$service" "$idle" '{"status":"recording"}'
check "en pause"                 1 upgrade        "$service" "$idle" '{"status":"paused"}'
check "finalisation"             1 upgrade        "$service" "$idle" '{"status":"finalizing"}'
check "service muet"             1 upgrade        "$service" ""      ""
check "réponse illisible"        1 upgrade        "$service" "oups"  ""
check "second essai de dpkg"     1 failed-upgrade "$service" "$live" '{"status":"stopped"}'
check "autre action"             0 abort-install  "$service" "$live" ""

[ "$failures" = 0 ] && echo "prerm : 11 cas réussis"
