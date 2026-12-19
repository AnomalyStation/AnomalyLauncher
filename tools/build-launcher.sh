#!/bin/sh
# Builds the launcher for one platform, as the release workflow does:
#
#   tools/build-launcher.sh win-x64 out       # out/AnomalyLauncher.exe
#   tools/build-launcher.sh linux-x64 out     # out/AnomalyLauncher-linux-x64.tar.gz and the bare executable used for updates
#   tools/build-launcher.sh osx-arm64 out     # out/AnomalyLauncher-macos-arm64.zip (osx-x64 for Intel); macOS only
#
# Environment: HUB_URL (without it a development build is made, which uses localhost and never self-updates),
# UPDATE_URL (location of the signed launcher-build.json) and DISCORD_URL.
set -eu

repo=$(cd "$(dirname "$0")/.." && pwd)
usage='usage: tools/build-launcher.sh win-x64|linux-x64|osx-arm64|osx-x64 OUT_DIR'
rid=${1:?$usage}
out=${2:?$usage}
mkdir -p "$out"
out=$(cd "$out" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$repo/src/Launcher/Anomaly.Launcher.csproj" | head -1)

publish() { # output folder, extra arguments
    dir=$1
    shift
    dotnet publish "$repo/src/Launcher" -c Release -r "$rid" --self-contained -p:DebugType=none -p:HubUrl="${HUB_URL:-}" \
        -p:UpdateUrl="${UPDATE_URL:-}" -p:DiscordUrl="${DISCORD_URL:-}" -o "$dir" -nologo -v q "$@"
}

case "$rid" in
    win-x64)
        publish "$work" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
        cp "$work/Anomaly.Launcher.exe" "$out/AnomalyLauncher.exe"
        ;;
    linux-x64)
        publish "$work/bin" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
        cp "$work/bin/Anomaly.Launcher" "$work/AnomalyLauncher"
        chmod 755 "$work/AnomalyLauncher"
        tar -czf "$out/AnomalyLauncher-linux-x64.tar.gz" --mode=755 --owner=0 --group=0 -C "$work" AnomalyLauncher
        cp "$work/AnomalyLauncher" "$out/AnomalyLauncher-linux-x64" # the updater downloads the bare executable and sets the execute bit
        ;;
    osx-arm64 | osx-x64)
        [ "$(uname -s)" = Darwin ] || { echo "build-launcher: the macOS launcher is built on macOS (codesign, ditto)" >&2; exit 1; }
        app="$work/Anomaly Launcher.app"
        publish "$app/Contents/MacOS"
        cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleName</key><string>Anomaly Launcher</string>
<key>CFBundleDisplayName</key><string>Anomaly Launcher</string>
<key>CFBundleIdentifier</key><string>io.github.anomalystation.launcher</string>
<key>CFBundleExecutable</key><string>Anomaly.Launcher</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleVersion</key><string>$version</string>
<key>CFBundleShortVersionString</key><string>$version</string>
<key>LSMinimumSystemVersion</key><string>12.0</string>
<key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST
        codesign --force --deep --sign - "$app" # ad hoc signature; Apple silicon only runs signed code
        ditto -c -k --keepParent "$app" "$out/AnomalyLauncher-macos-${rid#osx-}.zip"
        ;;
    *) echo "$usage" >&2; exit 2 ;;
esac
echo "build-launcher: $rid $version done in $out"
