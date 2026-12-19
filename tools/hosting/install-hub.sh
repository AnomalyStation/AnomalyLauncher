#!/bin/sh
# Installs or updates the hub on Debian 12 / Ubuntu 24.04 or later, as root. tools/deploy-hub.sh uploads and runs it:
#
#   sudo sh install-hub.sh anomaly-hub.tar.gz hub.example.org [hub.env]
#
# Installs into /opt/anomaly-hub and runs the hub as the systemd service anomaly-hub (user anomaly-hub, restarted on exit).
# The hub listens on localhost; Caddy (installed if missing) terminates HTTPS for DOMAIN and proxies to it. /download/AnomalyLauncher*
# redirects to the latest GitHub release. An update replaces app/ and keeps download/client/, data/ and hub.env (unless a new
# hub.env is given). Opens ports 80 and 443 if ufw is active.
set -eu

usage='usage: install-hub.sh anomaly-hub.tar.gz DOMAIN [hub.env]'
pack=${1:?$usage}
domain=${2:?$usage}
new_env=${3:-}
dir=/opt/anomaly-hub
# Launcher releases location; forks should point this at their own repository.
launchers=https://github.com/AnomalyStation/AnomalyLauncher/releases/latest/download
echo "$domain" | grep -Eq '^[a-z0-9]([a-z0-9.-]*[a-z0-9])?\.[a-z]{2,}$' || { echo "install-hub: '$domain' is not a domain name" >&2; exit 2; }

had_caddy=1
if ! command -v caddy >/dev/null; then
    had_caddy=0
    # A new machine may hold apt locks (unattended-upgrades, cloud-init); retry for about 3 minutes.
    tries=0
    until apt-get -o DPkg::Lock::Timeout=10 update -q && apt-get -o DPkg::Lock::Timeout=10 install -y -q caddy; do
        tries=$((tries + 1))
        [ "$tries" -lt 12 ] || { echo "install-hub: apt could not install Caddy; install it (caddyserver.com/docs/install) and run this again" >&2; exit 1; }
        sleep 5
    done
fi
id anomaly-hub >/dev/null 2>&1 || useradd --system --home-dir "$dir" --shell /usr/sbin/nologin anomaly-hub

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
tar -xzf "$pack" -C "$tmp"
test -f "$tmp/app/Anomaly.Hub" || { echo "install-hub: $pack holds no app/Anomaly.Hub" >&2; exit 1; }

systemctl stop anomaly-hub 2>/dev/null || true
mkdir -p "$dir/data"
rm -rf "$dir/app"
# download/client/ holds uploaded game clients and is kept.
mkdir -p "$dir/download"
find "$dir/download" -mindepth 1 -maxdepth 1 ! -name client -exec rm -rf {} +
cp -R "$tmp/app" "$dir/"
# The program files are owned by root and read-only for the service; the data directory belongs to the service user.
chown -R root:root "$dir/app" "$dir/download"
chmod -R u=rwX,go=rX "$dir/app" "$dir/download"
chmod 755 "$dir" "$dir/app/Anomaly.Hub"
chown -R anomaly-hub:anomaly-hub "$dir/data"
chmod 700 "$dir/data"

# hub.env contains a password: root-only. Strip carriage returns from Windows-edited files.
if [ -n "$new_env" ]; then
    (umask 077; tr -d '\r' < "$new_env" > "$dir/hub.env")
elif [ ! -f "$dir/hub.env" ]; then
    (umask 077; cat > "$dir/hub.env" <<'ENV'
# The hub's mail settings (tools/hosting/hub.env.example explains them). Without Smtp__Host the hub does not start.
Smtp__Host=
Smtp__Port=587
Smtp__User=
Smtp__Password=
Smtp__From=
ENV
    )
fi
chown root:root "$dir/hub.env"
chmod 600 "$dir/hub.env"

cat > /etc/systemd/system/anomaly-hub.service <<UNIT
[Unit]
Description=Anomaly Station hub (accounts, server list, news)
Wants=network-online.target
After=network-online.target

[Service]
User=anomaly-hub
WorkingDirectory=$dir/app
ExecStart=$dir/app/Anomaly.Hub
EnvironmentFile=$dir/hub.env
Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
Environment=Urls=http://127.0.0.1:5080
Environment=DataDir=$dir/data
Environment=PublicUrl=https://$domain
Restart=always
RestartSec=5
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=full
ProtectHome=true

[Install]
WantedBy=multi-user.target
UNIT

# "anomaly-hub servers ...": runs the hub's command line as the service user (a banner is read from stdin).
cat > /usr/local/bin/anomaly-hub <<WRAPPER
#!/bin/sh
[ "\${1:-}" = servers ] || { echo "usage: anomaly-hub servers add HOST[:PORT] | remove HOST[:PORT] | list | banner HOST[:PORT] < PICTURE | banner HOST[:PORT] --remove" >&2; exit 2; }
[ "\$(id -u)" = 0 ] || { echo "anomaly-hub: run it as root (sudo anomaly-hub ...)" >&2; exit 1; }
cd $dir/app && exec runuser -u anomaly-hub -- env DataDir=$dir/data DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 ./Anomaly.Hub "\$@"
WRAPPER
chmod 755 /usr/local/bin/anomaly-hub

# Caddy: the site config lives in its own file, imported from the main Caddyfile.
mkdir -p /etc/caddy/sites
cat > /etc/caddy/sites/anomaly-hub.caddy <<SITE
$domain {
	encode gzip
	header Strict-Transport-Security "max-age=31536000"
	@launcher path /download/AnomalyLauncher*
	redir @launcher $launchers/{http.request.uri.path.file} 302
	handle_path /download/* {
		root * $dir/download
		file_server
	}
	handle {
		reverse_proxy 127.0.0.1:5080
	}
}
SITE
[ "$had_caddy" = 1 ] || : > /etc/caddy/Caddyfile # drop the package's default welcome page
grep -q '^import /etc/caddy/sites/\*\.caddy' /etc/caddy/Caddyfile 2>/dev/null || echo 'import /etc/caddy/sites/*.caddy' >> /etc/caddy/Caddyfile
caddy validate --config /etc/caddy/Caddyfile >/dev/null 2>&1 || { caddy validate --config /etc/caddy/Caddyfile || true; echo "install-hub: Caddy does not take its config (above)" >&2; exit 1; }

systemctl daemon-reload
systemctl enable anomaly-hub caddy
systemctl restart anomaly-hub
systemctl reload caddy 2>/dev/null || systemctl restart caddy
if command -v ufw >/dev/null && ufw status | grep -q 'Status: active'; then ufw allow 80/tcp; ufw allow 443/tcp; fi

# The hub should answer locally within a few seconds.
ok=0
for try in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15; do
    if command -v curl >/dev/null; then
        if curl -fs -o /dev/null http://127.0.0.1:5080/news; then ok=1; break; fi
    elif [ "$try" -ge 6 ] && systemctl is-active --quiet anomaly-hub; then ok=1; break
    fi
    sleep 1
done
if [ "$ok" != 1 ]; then
    journalctl -u anomaly-hub -n 12 --no-pager >&2 || true
    echo "install-hub: the hub is installed but does not run. Most often $dir/hub.env has no mail settings yet: fill it in (sudo nano $dir/hub.env), then: sudo systemctl restart anomaly-hub" >&2
    exit 1
fi
echo "install-hub: OK, the hub runs from $dir behind https://$domain (its log: journalctl -u anomaly-hub -f; the server list: sudo anomaly-hub servers list; the news: $dir/data/news.json)"
