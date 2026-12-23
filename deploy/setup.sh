#!/usr/bin/env bash
# CozyTitle server: install or update on a Debian or Ubuntu machine where Caddy already takes care of HTTPS.
#
#   curl -fsSL https://raw.githubusercontent.com/Nyx-Lotus/CozyTitle/main/deploy/setup.sh | sudo bash
#
# Caddy's own file (/etc/caddy/Caddyfile) must have this line, and this script never edits that file:
#   import /etc/caddy/sites/*.caddy
#
# What it makes:
#   /opt/cozytitle/app                      the server. The version before it stays in app-prev.
#   /opt/dotnet                             the .NET runtime, if it isn't there yet
#   /var/lib/cozytitle                      the database, and backups/ with one copy a day for 7 days
#   /etc/systemd/system/cozytitle.service   runs it as its own user, with a memory limit
#   /etc/caddy/sites/cozytitle.caddy        its web address
#   /usr/local/bin/cozytitle                commands: status, backup, release, update, logs, version
# Running it again only updates. The data stays.
set -euo pipefail

REPO="Nyx-Lotus/CozyTitle"
SITE="${COZYTITLE_SITE:-title.cozyatelier.moe}"
ARCHIVE="${COZYTITLE_ARCHIVE:-}" # a file to install instead of the newest release; test-setup.sh uses this
PORT=5210
APP=/opt/cozytitle
CADDY_FILE=/etc/caddy/Caddyfile
SITE_FILE=/etc/caddy/sites/cozytitle.caddy

note() { echo "- $1"; }
die() { echo; echo "STOPPED: $1"; exit 1; }
answers() { [ "$(curl -fsS -m 5 "$1" 2>/dev/null || true)" = "CozyTitle server" ]; }
wait_for() { for _ in $(seq 1 "$2"); do if answers "$1"; then return 0; fi; sleep 1; done; return 1; }

# Everything is in functions that the last line starts, so a download that stops halfway does nothing.
main() {
  check_machine
  WORK="$(mktemp -d)"
  trap 'rm -rf "$WORK"' EXIT
  install_runtime
  get_server
  write_service
  start_server
  publish_site
  report
}

# ───────────── before changing anything ─────────────
check_machine() {
  [ "$(id -u)" -eq 0 ] || die "Run it with sudo."
  [ "$(uname -m)" = "x86_64" ] || die "Only x86_64 machines are supported (this is $(uname -m))."
  local tool host address mine
  for tool in systemctl caddy curl tar sha256sum; do command -v "$tool" >/dev/null || die "This needs $tool, which isn't installed."; done
  systemctl is-active --quiet caddy || die "Caddy isn't running."
  grep -qE '^[[:space:]]*import[[:space:]]+/etc/caddy/sites/\*\.caddy[[:space:]]*$' "$CADDY_FILE" \
    || die "$CADDY_FILE has no line \"import /etc/caddy/sites/*.caddy\", so Caddy would never see CozyTitle's address."

  host="${SITE#*://}"
  address="$(getent ahostsv4 "$host" | awk 'NR==1{print $1}' || true)"
  [ -n "$address" ] || die "$host has no DNS record yet. Without one there's no HTTPS certificate."
  # Only Google Cloud answers this. Anywhere else the comparison is skipped.
  mine="$(curl -fs -m 3 -H 'Metadata-Flavor: Google' http://metadata.google.internal/computeMetadata/v1/instance/network-interfaces/0/access-configs/0/external-ip || true)"
  if [ -n "$mine" ] && [ "$mine" != "$address" ]; then die "$host points to $address, but this machine is $mine."; fi

  if ! systemctl is-active --quiet cozytitle && [ -n "$(ss -ltnH "sport = :$PORT")" ]; then die "Something else already uses port $PORT."; fi
  note "Address: $host -> $address"
  note "Memory before: $(free -m | awk '/^Mem:/{print $7" MB available of "$2" MB"}')"
}

# ───────────── the .NET runtime ─────────────
install_runtime() {
  if ! /opt/dotnet/dotnet --list-runtimes 2>/dev/null | grep -q '^Microsoft.AspNetCore.App 10\.'; then
    echo "Installing the ASP.NET Core 10 runtime..."
    curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$WORK/dotnet-install.sh"
    bash "$WORK/dotnet-install.sh" --runtime aspnetcore --channel 10.0 --install-dir /opt/dotnet >/dev/null
  fi
  note "Runtime: $(/opt/dotnet/dotnet --list-runtimes | grep AspNetCore | tail -1 | awk '{print $1" "$2}')"
}

# ───────────── the server's files ─────────────
get_server() {
  local tag file
  if [ -n "$ARCHIVE" ]; then
    cp "$ARCHIVE" "$WORK/server.tar.gz"
  else
    # Server versions have tags like server-v0.1.0. The newest one is the last in version order.
    tag="$(curl -fsSL "https://api.github.com/repos/$REPO/git/matching-refs/tags/server-v" | grep -oE 'refs/tags/server-v[0-9.]+' | sort -V | tail -1 || true)"
    tag="${tag#refs/tags/}"
    [ -n "$tag" ] || die "Couldn't find a server version on GitHub."
    file="cozytitle-$tag.tar.gz"
    curl -fsSL "https://github.com/$REPO/releases/download/$tag/$file" -o "$WORK/$file" || die "Couldn't download $file."
    curl -fsSL "https://github.com/$REPO/releases/download/$tag/$file.sha256" -o "$WORK/$file.sha256" || die "Couldn't download $file.sha256."
    (cd "$WORK" && sha256sum -c --quiet "$file.sha256") || die "The download is damaged (its checksum doesn't match). Nothing was changed."
    mv "$WORK/$file" "$WORK/server.tar.gz"
  fi
  mkdir "$WORK/app"
  tar -xzf "$WORK/server.tar.gz" -C "$WORK/app" --no-same-owner
  if [ ! -f "$WORK/app/cozytitle-server.dll" ] || [ ! -f "$WORK/app/VERSION" ]; then die "The download doesn't have the server in it. Nothing was changed."; fi
  VERSION="$(cat "$WORK/app/VERSION")"
}

# ───────────── its user, folders, command and service ─────────────
write_service() {
  id cozytitle >/dev/null 2>&1 || useradd --system --user-group --home-dir /var/lib/cozytitle --shell /usr/sbin/nologin cozytitle
  install -d -o cozytitle -g cozytitle -m 750 /var/lib/cozytitle
  install -d -m 755 "$APP"

  cat > /usr/local/bin/cozytitle <<'EOF'
#!/usr/bin/env bash
# Looks after the CozyTitle server. Its files are in /opt/cozytitle, its data in /var/lib/cozytitle.
case "${1:-help}" in
  update) curl -fsSL "https://raw.githubusercontent.com/Nyx-Lotus/CozyTitle/main/deploy/setup.sh" | sudo bash; exit ;;
  version) cat /opt/cozytitle/app/VERSION; exit ;;
  logs) exec sudo journalctl -u cozytitle -n 100 --no-pager ;;
  help) echo 'cozytitle status | backup | release "First Last" [world id] | update | logs | version'; exit ;;
esac
cd /
# As the server's own user, so it can't leave files behind that the server isn't allowed to change.
exec sudo -u cozytitle env COZYTITLE_DATA=/var/lib/cozytitle DOTNET_EnableDiagnostics=0 /opt/dotnet/dotnet /opt/cozytitle/app/cozytitle-server.dll "$@"
EOF
  chmod 755 /usr/local/bin/cozytitle

  cat > /etc/systemd/system/cozytitle.service <<EOF
[Unit]
Description=CozyTitle server
After=network-online.target
Wants=network-online.target

[Service]
User=cozytitle
Group=cozytitle
# .NET looks for settings files in the folder it starts in, and keeps watching it for changes. This server has none, so it
# starts in its own small folder and the watching is off.
WorkingDirectory=$APP/app
Environment=DOTNET_hostBuilder__reloadConfigOnChange=false
Environment=DOTNET_EnableDiagnostics=0
Environment=COZYTITLE_LISTEN=http://127.0.0.1:$PORT
Environment=COZYTITLE_DATA=/var/lib/cozytitle
# The most .NET may use for its own objects (96 MB, written in hex). It cleans up harder before reaching this.
Environment=DOTNET_GCHeapHardLimit=0x6000000
ExecStart=/opt/dotnet/dotnet $APP/app/cozytitle-server.dll
Restart=always
RestartSec=5
# If it ever goes over this, Linux stops it and systemd starts it again. Other services on the machine keep their memory.
MemoryMax=200M
UMask=0077
# It can read the system but only write to its own data folder.
ProtectSystem=strict
ProtectHome=true
PrivateTmp=true
PrivateDevices=true
NoNewPrivileges=true
RestrictAddressFamilies=AF_INET AF_INET6 AF_UNIX
ReadWritePaths=/var/lib/cozytitle

[Install]
WantedBy=multi-user.target
EOF
  systemctl daemon-reload
  systemctl enable cozytitle >/dev/null 2>&1
}

# ───────────── start it, or go back to the version that worked ─────────────
start_server() {
  local old=""
  if [ -f "$APP/app/VERSION" ]; then old="$(cat "$APP/app/VERSION")"; fi
  if [ "$old" = "$VERSION" ]; then
    systemctl restart cozytitle || true
    wait_for "http://127.0.0.1:$PORT/" 30 || die "The server doesn't answer. See: cozytitle logs"
    note "Server $VERSION is already the newest, and running"
    return
  fi

  rm -rf "$APP/app-new"
  mv "$WORK/app" "$APP/app-new"
  chown -R root:root "$APP/app-new"
  chmod -R u=rwX,go=rX "$APP/app-new"
  if [ -n "$old" ]; then rm -rf "$APP/app-prev"; mv "$APP/app" "$APP/app-prev"; fi
  mv "$APP/app-new" "$APP/app"
  systemctl restart cozytitle || true
  if ! wait_for "http://127.0.0.1:$PORT/" 30; then
    journalctl -u cozytitle -n 20 --no-pager || true
    if [ -z "$old" ]; then
      systemctl disable --now cozytitle >/dev/null 2>&1 || true
      rm -rf "$APP/app"
      die "The server didn't start; the lines above say why. It's switched off again."
    fi
    rm -rf "$APP/app"
    mv "$APP/app-prev" "$APP/app"
    systemctl restart cozytitle || true
    if wait_for "http://127.0.0.1:$PORT/" 30; then die "Version $VERSION didn't start; the lines above say why. Version $old is running again."; fi
    die "Version $VERSION didn't start, and going back to $old didn't work either. See: cozytitle logs"
  fi
  note "Server $VERSION is running${old:+ (before: $old)}"
}

# ───────────── its web address, in the Caddy that other sites use too ─────────────
publish_site() {
  # handle_errors: without it, Caddy writes callers' internet addresses in its log whenever the server is restarting.
  cat > "$WORK/site" <<EOF
$SITE {
	header -Server
	reverse_proxy 127.0.0.1:$PORT
	handle_errors {
		respond "The CozyTitle server isn't answering right now." {err.status_code}
	}
}
EOF
  if cmp -s "$WORK/site" "$SITE_FILE"; then note "Caddy: nothing to change"; return; fi
  rm -f "$SITE_FILE.previous"
  if [ -f "$SITE_FILE" ]; then cp "$SITE_FILE" "$SITE_FILE.previous"; fi
  install -m 644 "$WORK/site" "$SITE_FILE"
  # Caddy keeps its old settings until a reload, and also when a reload fails. It's never restarted here, because a restart
  # with a mistake in any file would take every site on this machine down.
  if ! caddy validate --config "$CADDY_FILE" --adapter caddyfile >"$WORK/caddy.log" 2>&1; then
    undo_site
    tail -5 "$WORK/caddy.log"
    die "Caddy doesn't accept its settings with CozyTitle added (see above), so CozyTitle was left out. The other sites weren't touched."
  fi
  if ! systemctl reload caddy; then
    undo_site
    die "Caddy didn't load the new settings, so CozyTitle was left out. It keeps running with the old ones."
  fi
  note "Caddy: $SITE added"
}

undo_site() { if [ -f "$SITE_FILE.previous" ]; then mv "$SITE_FILE.previous" "$SITE_FILE"; else rm -f "$SITE_FILE"; fi; }

report() {
  local url="$SITE"
  case "$url" in *://*) ;; *) url="https://$url" ;; esac
  echo "Waiting for $url (the first time, Caddy has to get a certificate)..."
  if wait_for "$url/" 90; then note "$url: working"
  else note "$url: NOT working yet. Look at: sudo journalctl -u caddy -n 30 --no-pager"; fi
  note "Memory: CozyTitle uses $(($(systemctl show cozytitle -p MemoryCurrent --value) / 1048576)) MB of its 200; $(free -m | awk '/^Mem:/{print $7" MB available of "$2" MB"}')"
  note "Services: cozytitle $(systemctl is-active cozytitle), caddy $(systemctl is-active caddy)"
}

main "$@"
