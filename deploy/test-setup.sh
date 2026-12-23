#!/usr/bin/env bash
# Tries setup.sh for real on a throwaway Linux machine: installing, updating, and what happens when something is broken.
# The Server workflow on GitHub runs it. It replaces Caddy's settings, so it refuses to run anywhere else.
#   sudo CI=true bash deploy/test-setup.sh cozytitle-server.tar.gz
set -euo pipefail
[ "${CI:-}" = true ] && [ "$(id -u)" -eq 0 ] || { echo "Only for a throwaway test machine."; exit 1; }
cd "$(dirname "$0")/.."
ARCHIVE="$(realpath "$1")"
WORK="$(mktemp -d)"
FAILED=0

check() { if "${@:2}"; then echo "  PASS  $1"; else echo "  FAIL  $1"; FAILED=1; fi; }
page() { curl -s -m 5 "$1" || true; }
shows() { [ "$(page "$1")" = "$2" ]; }
setup() { COZYTITLE_SITE="${2:-http://title.test}" COZYTITLE_ARCHIVE="$1" bash deploy/setup.sh > "$WORK/log" 2>&1; }
refuses() { if setup "$@"; then return 1; else grep -q STOPPED "$WORK/log"; fi; }
other_works() { shows http://other.test/ "other site"; }
# Who Caddy logged since $since. Not everything, because it also logs where a reload came from, and that's this machine.
callers() { journalctl --sync; journalctl -u caddy --since "$since" --no-pager | grep remote_ip; }
title_works() { shows http://title.test/ "CozyTitle server"; }
megabytes() { echo $(($(systemctl show cozytitle -p "$1" --value) / 1048576)); }

echo "127.0.0.1 title.test second.test other.test" >> /etc/hosts
# /down goes to a program that isn't there, so Caddy logs an error with the caller's address. CozyTitle's site turns that off,
# and since Caddy handles all sites on a port together, also for this one. So the comparison comes before installing.
other='http://other.test {
	handle /down {
		reverse_proxy 127.0.0.1:1
	}
	handle {
		respond "other site"
	}
}
'
echo "$other" > /etc/caddy/Caddyfile
systemctl restart caddy

echo "Before installing"
check "stops when Caddy doesn't import other sites" refuses "$ARCHIVE"
printf '%s\nimport /etc/caddy/sites/*.caddy\n' "$other" > /etc/caddy/Caddyfile
mkdir -p /etc/caddy/sites
check "Caddy accepts the import while the folder is empty" caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
systemctl reload caddy
sleep 1
since="$(date '+%F %T')"
page http://other.test/down
sleep 1
check "a site without CozyTitle's setting logs who called" test -n "$(callers || true)"
check "stops when the address has no DNS record" refuses "$ARCHIVE" http://nothing.invalid
check "and installed nothing" test ! -e /opt/cozytitle

echo "Installing"
check "installs" setup "$ARCHIVE"
cat "$WORK/log"
check "answers through Caddy" title_works
check "the other site still works" other_works
check "runs as its own user" test "$(ps -o user= -p "$(systemctl show cozytitle -p MainPID --value)")" = cozytitle
check "nobody else can read the database" test "$(stat -c '%U %a' /var/lib/cozytitle/cozytitle.db)" = "cozytitle 600"
check "makes a backup" sh -c 'cozytitle backup && ls /var/lib/cozytitle/backups/*.db'
echo "  Memory without players: $(megabytes MemoryCurrent) MB"
python3 deploy/test-players.py 8 > "$WORK/players" &
players=$!
for _ in $(seq 1 30); do if grep -q connected "$WORK/players"; then break; fi; sleep 1; done
echo "  Memory with $(cat "$WORK/players"): $(megabytes MemoryCurrent) MB, highest $(megabytes MemoryPeak) MB of $(megabytes MemoryMax)"
check "the pretend players could all connect" wait "$players"
check "stays under 150 MB" test "$(megabytes MemoryPeak)" -lt 150
stored="$(cozytitle status)"
check "status counts them ($stored)" grep -q '^100 installs' <<< "$stored"

echo "When the server is down"
systemctl stop cozytitle
sleep 1
since="$(date '+%F %T')"
check "Caddy says so" test "$(curl -s -o /dev/null -w '%{http_code}' http://title.test/)" = 502
sleep 1
check "and doesn't log who called" test -z "$(callers || true)"
systemctl start cozytitle

echo "Updating"
mkdir "$WORK/next" "$WORK/broken"
tar -xzf "$ARCHIVE" -C "$WORK/next"
version="$(cat "$WORK/next/VERSION")"
echo 99.0.0 > "$WORK/next/VERSION"
tar -czf "$WORK/next.tar.gz" -C "$WORK/next" .
echo 99.0.1 > "$WORK/broken/VERSION"
echo "not a program" > "$WORK/broken/cozytitle-server.dll"
tar -czf "$WORK/broken.tar.gz" -C "$WORK/broken" .
check "updates" setup "$WORK/next.tar.gz"
check "keeps the version before it" test "$(cat /opt/cozytitle/app-prev/VERSION)" = "$version"
check "refuses a version that doesn't start" refuses "$WORK/broken.tar.gz"
check "and goes back to the one that worked" test "$(cozytitle version)" = 99.0.0
check "which answers" title_works
check "the data is still there" test "$(cozytitle status)" = "$stored"

echo "When Caddy's settings are broken"
echo 'this is { not valid' > /etc/caddy/sites/broken.caddy
check "refuses to change the address" refuses "$WORK/next.tar.gz" http://second.test
check "keeps the address it had" grep -q title.test /etc/caddy/sites/cozytitle.caddy
check "CozyTitle still works" title_works
check "the other site still works" other_works
rm /etc/caddy/sites/broken.caddy

if [ "$FAILED" -ne 0 ]; then echo; cat "$WORK/log"; journalctl -u cozytitle -u caddy -n 60 --no-pager; exit 1; fi
echo "All good."
