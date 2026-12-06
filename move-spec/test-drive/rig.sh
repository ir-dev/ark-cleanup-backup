#!/bin/sh
# The "Move to a drive" test drive. See README.md.
#   ./rig.sh up | down | status
#   ./rig.sh cut <proxy> [seconds]   drop every connection through a proxy (smb, smb1, ftp, ftp-data-N), back after N s
#   ./rig.sh slow <proxy> <KB/s>     limit a proxy's speed (both directions)
#   ./rig.sh clear                   remove every slowdown, re-enable every proxy
set -e
cd "$(dirname "$0")"
API=http://127.0.0.1:8474
case "$1" in
  up) docker compose up -d --build && sleep 2 && curl -fsS "$API/version" >/dev/null && echo "test drive up" ;;
  down) docker compose down ;;
  status) docker compose ps; curl -fsS "$API/proxies" | python3 -c 'import json,sys; [print(k, v["enabled"], [t["name"] for t in v["toxics"]]) for k, v in json.load(sys.stdin).items()]' ;;
  cut)
    p=${2:?proxy}; curl -fsS -X POST "$API/proxies/$p" -d '{"enabled":false}' >/dev/null
    if [ -n "$3" ]; then (sleep "$3"; curl -fsS -X POST "$API/proxies/$p" -d '{"enabled":true}' >/dev/null) & fi ;;
  slow)
    p=${2:?proxy}; r=${3:?KB/s}
    for s in upstream downstream; do
      curl -fsS -X POST "$API/proxies/$p/toxics" -d "{\"name\":\"slow_$s\",\"type\":\"bandwidth\",\"stream\":\"$s\",\"attributes\":{\"rate\":$r}}" >/dev/null
    done ;;
  clear) curl -fsS -X POST "$API/reset" >/dev/null ;;
  *) sed -n 2,8p "$0"; exit 2 ;;
esac
