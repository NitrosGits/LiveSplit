#!/usr/bin/env bash
# Builds a self-contained LiveSplit for the machine this runs on, with its app icon:
# LiveSplit.app on macOS, or a folder with an installer for the menu entry on Linux.
set -euo pipefail

root=$(cd "$(dirname "$0")/../.." && pwd)
out=$root/artifacts/package

case "$(uname -s)-$(uname -m)" in
    Darwin-arm64) rid=osx-arm64 ;;
    Darwin-x86_64) rid=osx-x64 ;;
    Linux-aarch64) rid=linux-arm64 ;;
    Linux-x86_64) rid=linux-x64 ;;
    *) echo "Unsupported system: $(uname -s) $(uname -m)" >&2; exit 1 ;;
esac

publish() {
    dotnet publish "$root/src/LiveSplit.Avalonia" -c Release -r "$rid" --self-contained -o "$1"
}

if [[ $rid == osx-* ]]; then
    app=$out/LiveSplit.app
    rm -rf "$app"
    publish "$app/Contents/MacOS"
    mkdir -p "$app/Contents/Resources"

    work=$(mktemp -d)
    iconset=$work/LiveSplit.iconset
    mkdir "$iconset"
    # The source image is not quite square, so pad it first.
    sips --padToHeightWidth 1000 1000 "$root/res/Icon.png" --out "$work/square.png" >/dev/null
    for size in 16 32 128 256 512; do
        sips -z $size $size "$work/square.png" --out "$iconset/icon_${size}x${size}.png" >/dev/null
        sips -z $((size * 2)) $((size * 2)) "$work/square.png" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
    done
    iconutil -c icns "$iconset" -o "$app/Contents/Resources/LiveSplit.icns"
    rm -rf "$work"

    cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0">
<dict>
    <key>CFBundleIdentifier</key><string>org.livesplit.LiveSplit</string>
    <key>CFBundleName</key><string>LiveSplit</string>
    <key>CFBundleExecutable</key><string>LiveSplit.Avalonia</string>
    <key>CFBundleIconFile</key><string>LiveSplit</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST
    codesign --force --deep --sign - "$app"
    echo "Built $app"
else
    dir=$out/LiveSplit-$rid
    rm -rf "$dir"
    publish "$dir"
    cp "$root/res/Icon.svg" "$dir/livesplit.svg"
    cat > "$dir/install-menu-entry.sh" <<'INSTALL'
#!/usr/bin/env bash
# Adds LiveSplit, with its icon, to this user's application menu.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
data=${XDG_DATA_HOME:-$HOME/.local/share}
mkdir -p "$data/applications" "$data/icons/hicolor/scalable/apps"
cp "$here/livesplit.svg" "$data/icons/hicolor/scalable/apps/livesplit.svg"
cat > "$data/applications/livesplit.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=LiveSplit
Exec="$here/LiveSplit.Avalonia" %f
Icon=livesplit
Categories=Game;Utility;
StartupWMClass=LiveSplit.Avalonia
DESKTOP
INSTALL
    chmod +x "$dir/install-menu-entry.sh"
    echo "Built $dir"
fi
