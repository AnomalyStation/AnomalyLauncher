#!/bin/sh
# Signs a draft release's launchers and publishes it. Needs the private key, so it runs on the maintainer's machine only.
#
#   ANOMALY_SIGNING_KEY=../official-private.pem tools/sign-release.sh v0.3.0
#
# Downloads the draft, verifies the SHA-256 sums, writes and verifies the signed launcher-build.json (checked against
# src/Launcher/official-public.pem), uploads it and publishes the release. Requires gh (with permission to edit releases) and openssl.
set -eu

repo=$(cd "$(dirname "$0")/.." && pwd)
github=${GITHUB_REPOSITORY:-AnomalyStation/AnomalyLauncher}
tag=${1:?usage: tools/sign-release.sh vX.Y.Z}
key=${ANOMALY_SIGNING_KEY:?set ANOMALY_SIGNING_KEY to the project private key (PEM)}
public=$repo/src/Launcher/official-public.pem
version=${tag#v}
[ "$(gh release view "$tag" --repo "$github" --json isDraft --jq .isDraft)" = true ] \
    || { echo "sign-release: $tag is not a draft release of $github (the release workflow makes one from the tag)" >&2; exit 1; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
gh release download "$tag" --repo "$github" --dir "$work"
(cd "$work" && sha256sum -c SHA256SUMS) || { echo "sign-release: the files do not match their sums" >&2; exit 1; }

manifest=$work/launcher-build.json
sep=
printf '{"version": "%s", "downloads": {' "$version" > "$manifest"
add() { # platform, release file, executable (BuildSignature.OfficialExecutable)
    file=$work/$2
    test -s "$file" || { echo "sign-release: the release has no $2" >&2; exit 1; }
    sha=$(sha256sum "$file" | cut -d' ' -f1)
    printf 'anomaly-launcher-v1\n%s\n%s\n%s' "$version" "$1" "$sha" > "$work/payload"
    openssl dgst -sha256 -sign "$key" -out "$work/signature" "$work/payload"
    openssl dgst -sha256 -verify "$public" -signature "$work/signature" "$work/payload" >/dev/null \
        || { echo "sign-release: $key is not the key of src/Launcher/official-public.pem: the launchers would refuse the update" >&2; exit 1; }
    printf '%s\n    "%s": {"url": "https://github.com/%s/releases/download/%s/%s", "sha256": "%s", "size": %s, "executable": "%s", "signature": "%s"}' \
        "$sep" "$1" "$github" "$tag" "$2" "$sha" "$(wc -c < "$file" | tr -d ' ')" "$3" "$(base64 < "$work/signature" | tr -d '\r\n')" >> "$manifest"
    sep=,
}
add win-x64 AnomalyLauncher.exe AnomalyLauncher.exe
add linux-x64 AnomalyLauncher-linux-x64 AnomalyLauncher
add osx-arm64 AnomalyLauncher-macos-arm64.zip "Anomaly Launcher.app"
add osx-x64 AnomalyLauncher-macos-x64.zip "Anomaly Launcher.app"
printf '\n}}\n' >> "$manifest"

latest=$(gh release view --repo "$github" --json tagName --jq .tagName 2>/dev/null || true)
if [ -n "$latest" ] && [ "$(printf '%s\n%s\n' "${latest#v}" "$version" | sort -V | tail -1)" = "${latest#v}" ]; then
    echo "sign-release: $version is not above the published $latest: launchers will not update to it" >&2
    exit 1
fi

gh release upload "$tag" "$manifest" --repo "$github"
gh release edit "$tag" --repo "$github" --draft=false --latest
echo "sign-release: $tag is published; launchers take it on their next start"
