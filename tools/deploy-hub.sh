#!/bin/sh
# Builds the hub and installs or updates it on a Linux VPS over SSH:
#
#   tools/deploy-hub.sh root@203.0.113.5 hub.example.org --env ../anomaly-hub.env   # first install, with mail settings
#   tools/deploy-hub.sh root@203.0.113.5 hub.example.org                             # update; server settings are kept
#   tools/deploy-hub.sh root@203.0.113.5 hub.example.org --no-build                  # upload the previous build
#
# The SSH user must be root or able to sudo. DOMAIN must resolve to the VPS (A record); Caddy obtains the certificate.
# Existing hub data is kept (see tools/hosting/install-hub.sh). Launchers are not built here; see the release workflow.
set -eu

repo=$(cd "$(dirname "$0")/.." && pwd)
usage='usage: tools/deploy-hub.sh USER@HOST DOMAIN [--env FILE] [--no-build]'
host=${1:?$usage}
domain=${2:?$usage}
shift 2
env_file=
build=1
while [ $# -gt 0 ]; do
    case "$1" in
        --no-build) build=0 ;;
        --env) env_file=${2:?--env needs a file}; shift ;;
        *) echo "$usage" >&2; exit 2 ;;
    esac
    shift
done
# The domain is written into config files, so accept plain host names only.
echo "$domain" | grep -Eq '^[a-z0-9]([a-z0-9.-]*[a-z0-9])?\.[a-z]{2,}$' || { echo "deploy-hub: '$domain' is not a domain name (lower case, such as hub.example.org)" >&2; exit 2; }
[ -z "$env_file" ] || test -s "$env_file" || { echo "deploy-hub: $env_file is missing or empty" >&2; exit 1; }

stage=$repo/publish
pack=$stage/anomaly-hub.tar.gz
if [ "$build" = 1 ]; then
    rm -rf "$stage"
    echo "deploy-hub: building the hub (linux-x64)"
    dotnet publish "$repo/src/Hub" -c Release -r linux-x64 --self-contained -o "$stage/pack/app" -nologo -v q
    # Do not upload local development settings or data.
    rm -rf "$stage/pack/app/data" "$stage/pack/app/appsettings.Development.json"
    tar -czf "$pack" -C "$stage/pack" app
fi
test -s "$pack" || { echo "deploy-hub: $pack is missing (run without --no-build)" >&2; exit 1; }

remote_env=
if [ -n "$env_file" ]; then
    # Upload the env file to a private temporary file (mode 600).
    remote_env=$(ssh "$host" 'umask 077; f=$(mktemp); cat > "$f"; echo "$f"' < "$env_file")
fi
# Private temporary directory, so another user cannot replace the script that runs as root.
remote_dir=$(ssh "$host" 'mktemp -d')
scp "$pack" "$repo/tools/hosting/install-hub.sh" "$host:$remote_dir/"
ssh -t "$host" "if [ \"\$(id -u)\" = 0 ]; then run=sh; else run='sudo sh'; fi; \$run $remote_dir/install-hub.sh $remote_dir/anomaly-hub.tar.gz $domain $remote_env; status=\$?; rm -rf $remote_dir $remote_env; exit \$status"
echo "deploy-hub: done. The hub: https://$domain"
